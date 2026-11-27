using System.Runtime.CompilerServices;

namespace IonityLocalDrive.Services.Storage;

/// <summary>Classic mode: files live in a folder on this machine (StorageRoot).</summary>
public sealed class LocalStorageBackend : IStorageBackend
{
    private readonly string _root;
    private static readonly StringComparison PathCmp =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public LocalStorageBackend(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public string Mode => "Local";
    public string DisplayRoot => _root;
    public string? LocalRoot => _root;

    public string? ToLocalPath(string path) => Full(path);

    public string Full(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, path));
        if (!full.Equals(_root, PathCmp) &&
            !full.StartsWith(_root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, PathCmp))
            throw new UnauthorizedAccessException("Path escapes the share root.");
        return full;
    }

    private string Rel(string full)
    {
        var rel = Path.GetRelativePath(_root, full).Replace('\\', '/');
        return rel == "." ? "" : rel;
    }

    private StorageItem? ItemFor(string full)
    {
        if (File.Exists(full))
        {
            var fi = new FileInfo(full);
            return new StorageItem(fi.Name, Rel(full), false, fi.Length, fi.LastWriteTimeUtc);
        }
        if (Directory.Exists(full))
        {
            var di = new DirectoryInfo(full);
            return new StorageItem(di.Name, Rel(full), true, -1, di.LastWriteTimeUtc);
        }
        return null;
    }

    public Task<StorageItem?> StatAsync(string path, CancellationToken ct = default) =>
        Task.FromResult(ItemFor(Full(path)));

    public Task<IReadOnlyList<StorageItem>> ListAsync(string path, CancellationToken ct = default)
    {
        var dir = Full(path);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(path);
        var list = new List<StorageItem>();
        foreach (var e in Directory.EnumerateFileSystemEntries(dir))
        {
            if (e.EndsWith(".ionity-part", StringComparison.OrdinalIgnoreCase)) continue;
            try { if (ItemFor(e) is { } it) list.Add(it); } catch { }
        }
        return Task.FromResult<IReadOnlyList<StorageItem>>(list);
    }

    public async IAsyncEnumerable<StorageItem> WalkAsync(string path, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var dir = Full(path);
        if (!Directory.Exists(dir)) yield break;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var e in Directory.EnumerateFileSystemEntries(dir, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (e.EndsWith(".ionity-part", StringComparison.OrdinalIgnoreCase)) continue;
            StorageItem? it = null;
            try { it = ItemFor(e); } catch { }
            if (it != null) yield return it;
        }
        await Task.CompletedTask;
    }

    public Task<Stream> OpenReadAsync(string path, long from = 0, long? to = null, CancellationToken ct = default)
    {
        var full = Full(path);
        if (!File.Exists(full)) throw new FileNotFoundException(path);
        var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, useAsync: true);
        if (from > 0) fs.Seek(from, SeekOrigin.Begin);
        Stream result = to.HasValue ? new BoundedStream(fs, to.Value - from + 1) : fs;
        return Task.FromResult(result);
    }

    public async Task WriteAsync(string path, Stream content, DateTimeOffset? modified = null, CancellationToken ct = default)
    {
        var full = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".ionity-part";
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
                await content.CopyToAsync(fs, ct);
            if (modified.HasValue) File.SetLastWriteTimeUtc(tmp, modified.Value.UtcDateTime);
            File.Move(tmp, full, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public Task CreateFolderAsync(string path, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Full(path));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, CancellationToken ct = default)
    {
        var full = Full(path);
        if (File.Exists(full)) File.Delete(full);
        else if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        return Task.CompletedTask;
    }

    public Task MoveAsync(string source, string destination, CancellationToken ct = default)
    {
        var src = Full(source); var dst = Full(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        if (File.Exists(src)) File.Move(src, dst);
        else if (Directory.Exists(src)) Directory.Move(src, dst);
        else throw new FileNotFoundException(source);
        return Task.CompletedTask;
    }

    public Task CopyAsync(string source, string destination, CancellationToken ct = default)
    {
        var src = Full(source); var dst = Full(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        if (File.Exists(src)) File.Copy(src, dst);
        else if (Directory.Exists(src)) CopyDirectory(src, dst);
        else throw new FileNotFoundException(source);
        return Task.CompletedTask;
    }

    private static void CopyDirectory(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(src))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
        foreach (var d in Directory.EnumerateDirectories(src))
            CopyDirectory(d, Path.Combine(dest, Path.GetFileName(d)));
    }

    public Task<(long? Total, long? Free)> CapacityAsync(CancellationToken ct = default)
    {
        try
        {
            var di = new DriveInfo(Path.GetPathRoot(_root)!);
            return Task.FromResult<(long?, long?)>((di.TotalSize, di.AvailableFreeSpace));
        }
        catch { return Task.FromResult<(long?, long?)>((null, null)); }
    }

    public Task<IReadOnlyCollection<string>?> FullTextSearchAsync(string text, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyCollection<string>?>(null);
}
