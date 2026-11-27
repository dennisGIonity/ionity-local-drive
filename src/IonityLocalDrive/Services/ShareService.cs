using System.IO.Compression;
using IonityLocalDrive.Services.Storage;

namespace IonityLocalDrive.Services;

public record FileEntry(string Name, string Path, bool IsDir, long Size, DateTimeOffset Modified, string? Kind);

/// <summary>
/// All file access goes through this service, which sits on top of the active storage backend
/// (the Google Drive folder by default, or a local folder). Every client-supplied path is
/// normalized and may not climb out of the root. Local writes are atomic and mirrored to the
/// replica root when configured; Drive deletes go to the Google Drive bin.
/// </summary>
public sealed class ShareService
{
    private readonly IStorageBackend _store;
    private readonly EventBus _bus;
    private readonly ReplicaService _replica;
    private (DateTimeOffset At, (long, long, long) Value)? _stats;

    public ShareService(IStorageBackend store, EventBus bus, ReplicaService replica)
    { _store = store; _bus = bus; _replica = replica; }

    public IStorageBackend Store => _store;
    public bool IsCloud => _store.LocalRoot == null;
    /// <summary>Human-readable root (local folder or Drive URL).</summary>
    public string Root => _store.DisplayRoot;

    /// <summary>Validate and normalize a client-supplied relative path.</summary>
    public string Resolve(string? relative) => StoragePath.Normalize(relative);

    /// <summary>Physical path for local storage (null in cloud mode).</summary>
    public string? LocalPath(string relative) => _store.ToLocalPath(Resolve(relative));

    public async Task<List<FileEntry>> ListAsync(string? relative, CancellationToken ct = default)
    {
        var items = await _store.ListAsync(Resolve(relative), ct);
        return items
            .OrderByDescending(i => i.IsDir)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToEntry)
            .ToList();
    }

    public static FileEntry ToEntry(StorageItem i) =>
        new(i.Name, i.Path, i.IsDir, i.IsDir ? -1 : i.Size, i.Modified, i.IsDir ? "folder" : KindOf(i.Name));

    public Task<StorageItem?> StatAsync(string? relative, CancellationToken ct = default) =>
        _store.StatAsync(Resolve(relative), ct);

    public Task<Stream> OpenReadAsync(string relative, long from = 0, long? to = null, CancellationToken ct = default) =>
        _store.OpenReadAsync(Resolve(relative), from, to, ct);

    public IAsyncEnumerable<StorageItem> WalkAsync(string? relative, CancellationToken ct = default) =>
        _store.WalkAsync(Resolve(relative), ct);

    public static string KindOf(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" or ".ico" or ".avif" => "image",
            ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" => "video",
            ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".aac" => "audio",
            ".pdf" => "pdf",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".xz" => "archive",
            ".txt" or ".md" or ".log" or ".json" or ".xml" or ".yml" or ".yaml" or ".csv" or ".ini" or ".cfg" or ".conf" => "text",
            ".doc" or ".docx" or ".odt" or ".rtf" => "doc",
            ".xls" or ".xlsx" or ".ods" => "sheet",
            ".ppt" or ".pptx" or ".odp" => "slides",
            ".cs" or ".js" or ".ts" or ".py" or ".go" or ".rs" or ".java" or ".c" or ".cpp" or ".h" or ".html" or ".css" or ".sh" or ".ps1" or ".sql" => "code",
            ".exe" or ".msi" or ".apk" or ".deb" or ".rpm" or ".appimage" => "app",
            _ => "file"
        };
    }

    public async Task CreateFolderAsync(string relative, CancellationToken ct = default)
    {
        var path = Resolve(relative);
        if (path.Length == 0) return;
        path = StoragePath.Combine(StoragePath.Parent(path), SanitizeName(StoragePath.Name(path)));
        await _store.CreateFolderAsync(path, ct);
        _replica.MirrorCreateFolder(path);
        Changed(StoragePath.Parent(path));
    }

    public async Task<string> SaveUploadAsync(string? dirRelative, string fileName, Stream content, CancellationToken ct,
        bool overwrite = false, DateTimeOffset? modified = null)
    {
        // Folder uploads send relative paths ("Photos/2024/img.jpg") — sanitize each segment.
        var segments = fileName.Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s != "." && s != "..")
            .Select(SanitizeName)
            .Where(s => s.Length > 0)
            .ToArray();
        if (segments.Length == 0) throw new ArgumentException("Empty file name.");
        var dir = Resolve(dirRelative);
        foreach (var seg in segments[..^1]) dir = StoragePath.Combine(dir, seg);
        var desired = StoragePath.Combine(dir, segments[^1]);
        var target = overwrite ? desired : await UniquePathAsync(desired, ct);
        await _store.WriteAsync(target, content, modified, ct);
        _replica.MirrorFile(target);
        Changed(StoragePath.Parent(target));
        if (StoragePath.Parent(target) != Resolve(dirRelative)) Changed(Resolve(dirRelative));
        return target;
    }

    public async Task RenameAsync(string relative, string newName, CancellationToken ct = default)
    {
        var path = Resolve(relative);
        if (path.Length == 0) throw new UnauthorizedAccessException("Cannot rename the root.");
        newName = SanitizeName(newName);
        var target = StoragePath.Combine(StoragePath.Parent(path), newName);
        if (target == path) return;
        if (await _store.StatAsync(path, ct) == null) throw new FileNotFoundException(relative);
        if (!target.Equals(path, StringComparison.OrdinalIgnoreCase) && await _store.StatAsync(target, ct) != null)
            throw new IOException($"'{newName}' already exists.");
        await _store.MoveAsync(path, target, ct);
        _replica.MirrorRename(path, target);
        Changed(StoragePath.Parent(path));
    }

    public async Task DeleteAsync(string relative, CancellationToken ct = default)
    {
        var path = Resolve(relative);
        if (path.Length == 0) throw new UnauthorizedAccessException("Cannot delete the root.");
        await _store.DeleteAsync(path, ct);
        _replica.MirrorDelete(path);
        Changed(StoragePath.Parent(path));
    }

    public async Task<string> CopyOrMoveAsync(string srcRelative, string destDirRelative, bool move, CancellationToken ct = default)
    {
        var src = Resolve(srcRelative);
        if (src.Length == 0) throw new UnauthorizedAccessException("Cannot copy or move the root.");
        var destDir = Resolve(destDirRelative);
        var item = await _store.StatAsync(src, ct) ?? throw new FileNotFoundException(srcRelative);
        if (item.IsDir && StoragePath.IsWithin(destDir, src))
            throw new InvalidOperationException("Cannot copy a folder into itself.");
        await _store.CreateFolderAsync(destDir, ct);
        var target = await UniquePathAsync(StoragePath.Combine(destDir, StoragePath.Name(src)), ct);

        if (move) await _store.MoveAsync(src, target, ct);
        else await _store.CopyAsync(src, target, ct);

        if (move) _replica.MirrorRename(src, target);
        else _replica.MirrorPath(target);
        Changed(destDir);
        if (move) Changed(StoragePath.Parent(src));
        return target;
    }

    public async Task WriteTextAsync(string relative, string content, CancellationToken ct)
    {
        var path = Resolve(relative);
        if (path.Length == 0) throw new UnauthorizedAccessException("Invalid file name.");
        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
        await _store.WriteAsync(path, ms, null, ct);
        _replica.MirrorFile(path);
        Changed(StoragePath.Parent(path));
    }

    /// <summary>Reads a (small) text file. Returns null when it does not exist.</summary>
    public async Task<string?> ReadTextAsync(string relative, long maxBytes, CancellationToken ct = default)
    {
        var item = await StatAsync(relative, ct);
        if (item == null || item.IsDir) return null;
        if (item.Size > maxBytes) throw new InvalidDataException("File too large for preview");
        await using var s = await OpenReadAsync(relative, ct: ct);
        using var reader = new StreamReader(s);
        var buffer = new char[Math.Min(maxBytes, 1 << 20)];
        var sb = new System.Text.StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buffer, ct)) > 0)
        {
            sb.Append(buffer, 0, n);
            if (sb.Length > maxBytes) throw new InvalidDataException("File too large for preview");
        }
        return sb.ToString();
    }

    public async Task ZipToAsync(string relative, Stream output, CancellationToken ct)
    {
        var path = Resolve(relative);
        var item = await _store.StatAsync(path, ct) ?? throw new FileNotFoundException(relative);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        if (!item.IsDir)
        {
            await AddEntryAsync(zip, path, item.Name, ct);
            return;
        }
        var baseName = path.Length == 0 ? "IonityDrive" : item.Name;
        await foreach (var f in _store.WalkAsync(path, ct))
        {
            var entryName = baseName + "/" + (path.Length == 0 ? f.Path : f.Path[(path.Length + 1)..]);
            if (f.IsDir) { zip.CreateEntry(entryName + "/"); continue; }
            await AddEntryAsync(zip, f.Path, entryName, ct);
        }
    }

    private async Task AddEntryAsync(ZipArchive zip, string path, string entryName, CancellationToken ct)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
        await using var src = await _store.OpenReadAsync(path, ct: ct);
        await using var dst = entry.Open();
        await src.CopyToAsync(dst, ct);
    }

    public async Task<(long files, long folders, long bytes)> StatsAsync(CancellationToken ct = default)
    {
        // Walking a cloud folder costs API calls — reuse the last count for a minute.
        if (_stats is { } s && DateTimeOffset.UtcNow - s.At < TimeSpan.FromSeconds(IsCloud ? 60 : 5)) return s.Value;
        long files = 0, folders = 0, bytes = 0;
        try
        {
            await foreach (var i in _store.WalkAsync("", ct))
            {
                if (i.IsDir) folders++;
                else { files++; bytes += Math.Max(i.Size, 0); }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        var value = (files, folders, bytes);
        _stats = (DateTimeOffset.UtcNow, value);
        return value;
    }

    public static string SanitizeName(string name)
    {
        name = Path.GetFileName(name.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        foreach (var c in "<>:\"|?*") name = name.Replace(c, '_'); // keep names valid on every OS
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") name = "unnamed";
        return name;
    }

    public async Task<string> UniquePathAsync(string path, CancellationToken ct = default)
    {
        if (await _store.StatAsync(path, ct) == null) return path;
        var dir = StoragePath.Parent(path);
        var name = StoragePath.Name(path);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 1; ; i++)
        {
            var candidate = StoragePath.Combine(dir, $"{stem} ({i}){ext}");
            if (await _store.StatAsync(candidate, ct) == null) return candidate;
        }
    }

    /// <summary>Called after the storage location is switched.</summary>
    public void ResetStats() => _stats = null;

    public void Changed(string dirRelative) =>
        _bus.Publish("fs-changed", new { dir = dirRelative.Replace('\\', '/') });
}
