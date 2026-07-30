using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IonityLocalDrive.Services;

/// <summary>
/// SSH-style Wi-Fi pairing — no certificates needed.
///
/// The host shows a 6-digit code (and QR) that cycles every 60 seconds, derived
/// TOTP-style from a persistent device secret (the "host key"). A client proves it
/// saw the code without ever sending it: it requests a single-use nonce and returns
/// HMAC-SHA256(code, nonce). Paired devices receive a long random token recorded in
/// an authorized-devices list (like ~/.ssh/authorized_keys) and can be revoked any time.
/// Only token hashes are stored at rest.
/// </summary>
public sealed class PairingService
{
    public const string CookieName = "ionity_device";
    private const int CodeWindowSeconds = 60;
    /// <summary>Fixed setup code shown until the very first device pairs; cycling codes take over afterwards.</summary>
    public const string FirstConnectionCode = "116631";

    private readonly AppConfig _cfg;
    private readonly byte[] _hostSecret;
    private readonly string _devicesPath;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _nonces = new();
    private readonly ConcurrentDictionary<string, AttemptWindow> _attempts = new();
    private readonly ConcurrentDictionary<string, AuthorizedDevice> _devices;
    private readonly object _saveLock = new();

    public PairingService(AppConfig cfg)
    {
        _cfg = cfg;
        _devicesPath = Path.Combine(cfg.DataDir, "authorized_devices.json");
        _hostSecret = LoadOrCreateHostSecret(Path.Combine(cfg.DataDir, "host_secret.key"));
        _devices = new ConcurrentDictionary<string, AuthorizedDevice>(LoadDevices());
    }

    // ---------------------------------------------------------------- code

    /// <summary>True until the very first device has paired — the fixed setup code applies.</summary>
    public bool IsFirstConnection => _devices.IsEmpty;

    /// <summary>Current 6-digit pairing code and seconds until it cycles.</summary>
    public (string Code, int SecondsLeft) CurrentCode()
    {
        if (IsFirstConnection) return (FirstConnectionCode, CodeWindowSeconds);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return (CodeFor(now / CodeWindowSeconds),
                CodeWindowSeconds - (int)(now % CodeWindowSeconds));
    }

    private string CodeFor(long window)
    {
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, window);
        var mac = HMACSHA256.HashData(_hostSecret, counter);
        var offset = mac[^1] & 0x0F;
        var value = ((mac[offset] & 0x7F) << 24) | (mac[offset + 1] << 16) | (mac[offset + 2] << 8) | mac[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    // ------------------------------------------------------------- pairing

    public string IssueNonce()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var stale in _nonces.Where(n => n.Value <= now).Select(n => n.Key))
            _nonces.TryRemove(stale, out _);

        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _nonces[nonce] = now.AddMinutes(2);
        return nonce;
    }

    /// <summary>Verifies proof = HMAC-SHA256(code, nonce) and authorizes the device.</summary>
    public AuthorizedDevice CompletePairing(string nonce, string proofHex, string deviceName, string? remoteIp)
    {
        var key = remoteIp ?? "unknown";
        var now = DateTimeOffset.UtcNow;
        var window = _attempts.AddOrUpdate(key,
            _ => new AttemptWindow(now, 0),
            (_, w) => now - w.Start > TimeSpan.FromMinutes(10) ? new AttemptWindow(now, 0) : w);
        if (window.Failures >= 8)
            throw new InvalidOperationException("Too many pairing attempts. Wait 10 minutes.");

        if (!_nonces.TryRemove(nonce, out var expires) || expires <= now)
            throw new UnauthorizedAccessException("Pairing challenge expired — try again.");

        var timeWindow = now.ToUnixTimeSeconds() / CodeWindowSeconds;
        var candidates = IsFirstConnection
            ? new[] { FirstConnectionCode }                       // fixed setup code until the first device pairs
            : new[] { CodeFor(timeWindow), CodeFor(timeWindow - 1) }; // allow just-cycled code
        var valid = false;
        foreach (var candidate in candidates)
        {
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(nonce));
            byte[] actual;
            try { actual = Convert.FromHexString(proofHex); } catch { break; }
            if (CryptographicOperations.FixedTimeEquals(expected, actual)) { valid = true; break; }
        }
        if (!valid)
        {
            _attempts[key] = window with { Failures = window.Failures + 1 };
            throw new UnauthorizedAccessException("Wrong code. Read the current code from the host screen.");
        }

        _attempts.TryRemove(key, out _);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');
        var device = new AuthorizedDevice(
            Id: Guid.NewGuid().ToString("N")[..12],
            Name: string.IsNullOrWhiteSpace(deviceName) ? "Device" : deviceName.Trim()[..Math.Min(48, deviceName.Trim().Length)],
            TokenHash: Hash(token),
            Paired: now,
            LastSeen: now,
            LastIp: remoteIp ?? "")
        { PlainToken = token };
        _devices[device.Id] = device;
        SaveDevices();
        return device;
    }

    // ---------------------------------------------------------------- auth

    public bool IsAuthorized(HttpContext ctx)
    {
        var token = ctx.Request.Cookies[CookieName];
        if (string.IsNullOrEmpty(token))
        {
            var header = ctx.Request.Headers.Authorization.ToString();
            if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                token = header[7..].Trim();
        }
        if (string.IsNullOrEmpty(token))
            token = ctx.Request.Query["dt"].ToString(); // EventSource cannot set headers
        if (string.IsNullOrEmpty(token)) return false;

        var hash = Hash(token);
        var device = _devices.Values.FirstOrDefault(d => d.TokenHash == hash);
        if (device is null) return false;

        if (DateTimeOffset.UtcNow - device.LastSeen > TimeSpan.FromMinutes(5))
        {
            _devices[device.Id] = device with
            {
                LastSeen = DateTimeOffset.UtcNow,
                LastIp = ctx.Connection.RemoteIpAddress?.ToString() ?? device.LastIp
            };
            SaveDevices();
        }
        return true;
    }

    public IEnumerable<object> ListDevices() => _devices.Values
        .OrderByDescending(d => d.LastSeen)
        .Select(d => new { d.Id, d.Name, paired = d.Paired, lastSeen = d.LastSeen, lastIp = d.LastIp });

    public bool Revoke(string id)
    {
        var removed = _devices.TryRemove(id, out _);
        if (removed) SaveDevices();
        return removed;
    }

    // ------------------------------------------------------------- storage

    private static byte[] LoadOrCreateHostSecret(string path)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length == 32) return existing;
        }
        var secret = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(path, secret);
        try { File.SetAttributes(path, FileAttributes.Hidden); } catch { }
        return secret;
    }

    private Dictionary<string, AuthorizedDevice> LoadDevices()
    {
        try
        {
            if (File.Exists(_devicesPath))
                return JsonSerializer.Deserialize<List<AuthorizedDevice>>(File.ReadAllText(_devicesPath))!
                    .ToDictionary(d => d.Id);
        }
        catch { /* corrupt list — start fresh */ }
        return new Dictionary<string, AuthorizedDevice>();
    }

    private void SaveDevices()
    {
        lock (_saveLock)
        {
            var tmp = _devicesPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_devices.Values.ToList()));
            File.Move(tmp, _devicesPath, overwrite: true);
        }
    }

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public sealed record AuthorizedDevice(
        string Id, string Name, string TokenHash,
        DateTimeOffset Paired, DateTimeOffset LastSeen, string LastIp)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string? PlainToken { get; init; }
    }

    private sealed record AttemptWindow(DateTimeOffset Start, int Failures);
}
