using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IonityLocalDrive.Services;

public sealed record VaultEntry(string Name, long EncryptedBytes, DateTimeOffset Modified);

public sealed class VaultService
{
    private static readonly byte[] Magic = "IONV1"u8.ToArray();
    private const int ChunkSize = 4 * 1024 * 1024;
    private const int Iterations = 600_000;
    private readonly AppConfig _cfg;
    private readonly ShareService _share;
    private readonly object _gate = new();
    private byte[]? _key;
    private DateTimeOffset _unlockedUntil;

    private string Root => string.IsNullOrWhiteSpace(_cfg.VaultRoot)
        ? Path.Combine(_cfg.DataDir, "vault")
        : _cfg.VaultRoot;
    private string MetadataPath => Path.Combine(Root, "vault.json");

    public VaultService(AppConfig cfg, ShareService share)
    {
        _cfg = cfg;
        _share = share;
        Directory.CreateDirectory(Root);
    }

    public string Location => Root;

    public bool Configured => File.Exists(MetadataPath);
    public bool Unlocked
    {
        get
        {
            lock (_gate)
            {
                if (_key is not null && _unlockedUntil > DateTimeOffset.UtcNow) return true;
                ClearKey();
                return false;
            }
        }
    }

    public void Configure(string passphrase)
    {
        ValidatePassphrase(passphrase);
        if (Configured) throw new InvalidOperationException("Vault is already configured.");
        var salt = RandomNumberGenerator.GetBytes(24);
        var key = Derive(passphrase, salt);
        var verifier = HMACSHA256.HashData(key, "Ionity Vault verifier"u8.ToArray());
        File.WriteAllText(MetadataPath, JsonSerializer.Serialize(new VaultMetadata(
            Convert.ToBase64String(salt), Convert.ToBase64String(verifier))));
        SetKey(key);
    }

    public bool Unlock(string passphrase)
    {
        if (!Configured) throw new InvalidOperationException("Vault is not configured.");
        var metadata = JsonSerializer.Deserialize<VaultMetadata>(File.ReadAllText(MetadataPath))
            ?? throw new InvalidDataException("Vault metadata is invalid.");
        var key = Derive(passphrase, Convert.FromBase64String(metadata.Salt));
        var actual = HMACSHA256.HashData(key, "Ionity Vault verifier"u8.ToArray());
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(metadata.Verifier)))
        {
            CryptographicOperations.ZeroMemory(key);
            return false;
        }
        SetKey(key);
        return true;
    }

    public void Lock()
    {
        lock (_gate) ClearKey();
    }

    public List<VaultEntry> List()
    {
        RequireKey();
        return Directory.EnumerateFiles(Root, "*.ionv")
            .Select(path =>
            {
                var info = new FileInfo(path);
                return new VaultEntry(
                    DecodeName(Path.GetFileNameWithoutExtension(path)),
                    info.Length,
                    info.LastWriteTimeUtc);
            })
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task SaveAsync(string name, Stream input, CancellationToken ct)
    {
        var key = RequireKey();
        name = ShareService.SanitizeName(name);
        var encodedName = Convert.ToBase64String(Encoding.UTF8.GetBytes(name))
            .Replace('/', '_').Replace('+', '-').TrimEnd('=');
        var target = Path.Combine(Root, encodedName + ".ionv");
        var temp = target + ".part";
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, ChunkSize, true))
            {
                await output.WriteAsync(Magic, ct);
                await output.WriteAsync(BitConverter.GetBytes(ChunkSize), ct);
                using var aes = new AesGcm(key, 16);
                var plain = new byte[ChunkSize];
                while (true)
                {
                    var read = await ReadChunkAsync(input, plain, ct);
                    if (read == 0) break;
                    var nonce = RandomNumberGenerator.GetBytes(12);
                    var cipher = new byte[read];
                    var tag = new byte[16];
                    aes.Encrypt(nonce, plain.AsSpan(0, read), cipher, tag);
                    await output.WriteAsync(nonce, ct);
                    await output.WriteAsync(BitConverter.GetBytes(read), ct);
                    await output.WriteAsync(cipher, ct);
                    await output.WriteAsync(tag, ct);
                }
                CryptographicOperations.ZeroMemory(plain);
            }
            File.Move(temp, target, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public async Task<string> DecryptToTempAsync(string name, CancellationToken ct)
    {
        var key = RequireKey();
        var source = Resolve(name);
        if (!File.Exists(source)) throw new FileNotFoundException(name);
        var temp = Path.Combine(_cfg.DataDir, "vault-download-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, true);
            var magic = new byte[Magic.Length];
            await input.ReadExactlyAsync(magic, ct);
            if (!magic.SequenceEqual(Magic)) throw new InvalidDataException("Not an Ionity Vault file.");
            var intBuffer = new byte[4];
            await input.ReadExactlyAsync(intBuffer, ct);
            var chunkSize = BitConverter.ToInt32(intBuffer);
            if (chunkSize is < 4096 or > 16 * 1024 * 1024) throw new InvalidDataException("Invalid vault chunk size.");

            await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, chunkSize, true);
            using var aes = new AesGcm(key, 16);
            while (input.Position < input.Length)
            {
                var nonce = new byte[12];
                await input.ReadExactlyAsync(nonce, ct);
                await input.ReadExactlyAsync(intBuffer, ct);
                var length = BitConverter.ToInt32(intBuffer);
                if (length is < 0 || length > chunkSize) throw new InvalidDataException("Invalid encrypted chunk.");
                var cipher = new byte[length];
                var tag = new byte[16];
                await input.ReadExactlyAsync(cipher, ct);
                await input.ReadExactlyAsync(tag, ct);
                var plain = new byte[length];
                aes.Decrypt(nonce, cipher, tag, plain);
                await output.WriteAsync(plain, ct);
                CryptographicOperations.ZeroMemory(plain);
            }
            return temp;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public void Delete(string name)
    {
        RequireKey(clearAfterCopy: true);
        var path = Resolve(name);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Move the whole encrypted vault store (metadata + all .ionv blobs) to a new folder.
    /// Only ciphertext is moved, so this works whether the vault is locked or unlocked.</summary>
    public void ChangeLocation(string newDir)
    {
        if (string.IsNullOrWhiteSpace(newDir) || !Path.IsPathFullyQualified(newDir))
            throw new ArgumentException("Provide a full folder path for the vault, e.g. D:\\IonitySecure.");
        var target = Path.GetFullPath(newDir);
        var current = Path.GetFullPath(Root);
        if (string.Equals(target, current, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return;

        // Refuse to nest the vault inside the shared drive (would expose ciphertext via the file browser/WebDAV).
        var storage = _share.LocalPath("") is { } local ? Path.GetFullPath(local) : null;
        if (storage != null && target.StartsWith(storage, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Choose a folder OUTSIDE the shared drive so encrypted files stay private.");

        lock (_gate)
        {
            Directory.CreateDirectory(target);
            foreach (var src in Directory.EnumerateFiles(current, "*.ionv").Concat(new[] { MetadataPath }.Where(File.Exists)))
            {
                var dest = Path.Combine(target, Path.GetFileName(src));
                File.Move(src, dest, overwrite: true);
            }
            _cfg.VaultRoot = target;
            _cfg.Save();
        }
    }

    /// <summary>Encrypt an existing shared-drive file into the vault, optionally deleting the plaintext original (a true move).</summary>
    public async Task ImportFromDriveAsync(string relativePath, bool deleteOriginal, CancellationToken ct)
    {
        if (!Unlocked) throw new UnauthorizedAccessException("Vault is locked.");
        var item = await _share.StatAsync(relativePath, ct);
        if (item is null || item.IsDir) throw new FileNotFoundException(relativePath);
        await using (var input = await _share.OpenReadAsync(item.Path, ct: ct))
            await SaveAsync(item.Name, input, ct);
        if (deleteOriginal)
        {
            try { await _share.DeleteAsync(item.Path, ct); } catch { /* keep the encrypted copy even if the original is locked */ }
        }
    }

    /// <summary>Decrypt a vault entry back out into a folder of the shared drive (a move out of the vault).</summary>
    public async Task ExportToDriveAsync(string name, string destRelativeDir, bool removeFromVault, CancellationToken ct)
    {
        if (!Unlocked) throw new UnauthorizedAccessException("Vault is locked.");
        var temp = await DecryptToTempAsync(name, ct);
        try
        {
            await using var input = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, true);
            await _share.SaveUploadAsync(destRelativeDir, ShareService.SanitizeName(name), input, ct, overwrite: true);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        if (removeFromVault) Delete(name);
    }

    private string Resolve(string name)
    {
        name = ShareService.SanitizeName(name);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(name))
            .Replace('/', '_').Replace('+', '-').TrimEnd('=');
        return Path.Combine(Root, encoded + ".ionv");
    }

    private static string DecodeName(string encoded)
    {
        encoded = encoded.Replace('_', '/').Replace('-', '+');
        encoded = encoded.PadRight(encoded.Length + ((4 - encoded.Length % 4) % 4), '=');
        return Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
    }

    private byte[] RequireKey(bool clearAfterCopy = false)
    {
        lock (_gate)
        {
            if (!Unlocked) throw new UnauthorizedAccessException("Vault is locked.");
            _unlockedUntil = DateTimeOffset.UtcNow.AddMinutes(30);
            return clearAfterCopy ? Array.Empty<byte>() : _key!.ToArray();
        }
    }

    private void SetKey(byte[] key)
    {
        lock (_gate)
        {
            ClearKey();
            _key = key;
            _unlockedUntil = DateTimeOffset.UtcNow.AddMinutes(30);
        }
    }

    private void ClearKey()
    {
        if (_key is not null) CryptographicOperations.ZeroMemory(_key);
        _key = null;
        _unlockedUntil = default;
    }

    private static byte[] Derive(string passphrase, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA256, 32);

    private static void ValidatePassphrase(string passphrase)
    {
        if (passphrase.Length < 10)
            throw new ArgumentException("Vault passphrase must be at least 10 characters.");
    }

    private static async Task<int> ReadChunkAsync(Stream input, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await input.ReadAsync(buffer.AsMemory(total), ct);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private sealed record VaultMetadata(string Salt, string Verifier);
}
