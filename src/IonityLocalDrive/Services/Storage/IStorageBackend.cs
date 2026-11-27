namespace IonityLocalDrive.Services.Storage;

/// <summary>One file or folder as seen by a storage backend. <see cref="Path"/> is always a
/// normalized forward-slash path relative to the storage root ("" = root).</summary>
public sealed record StorageItem(
    string Name,
    string Path,
    bool IsDir,
    long Size,
    DateTimeOffset Modified,
    string? Hash = null,
    string? Id = null);

/// <summary>
/// Where the drive's files actually live. Two implementations:
///  - <see cref="LocalStorageBackend"/>  : a folder on this machine (classic mode)
///  - <see cref="GoogleDriveBackend"/>   : a Google Drive folder, read and written directly
///    through the Drive API — no local copy, no sync engine. What is in the Drive folder
///    is exactly what every device sees.
/// All paths are relative and must already be normalized with <see cref="StoragePath.Normalize"/>.
/// </summary>
public interface IStorageBackend
{
    /// <summary>"Local" or "GoogleDrive".</summary>
    string Mode { get; }

    /// <summary>Human-readable location (folder path or Drive URL).</summary>
    string DisplayRoot { get; }

    /// <summary>Physical root folder when files are on this machine; null for cloud backends.</summary>
    string? LocalRoot { get; }

    /// <summary>Physical path of an item on this machine; null for cloud backends.</summary>
    string? ToLocalPath(string path) => null;

    Task<StorageItem?> StatAsync(string path, CancellationToken ct = default);

    /// <summary>Direct children of a folder. Throws <see cref="DirectoryNotFoundException"/>.</summary>
    Task<IReadOnlyList<StorageItem>> ListAsync(string path, CancellationToken ct = default);

    /// <summary>Every descendant (files and folders) below a folder.</summary>
    IAsyncEnumerable<StorageItem> WalkAsync(string path, CancellationToken ct = default);

    /// <summary>Open a file for reading, optionally a byte range [from, to] (inclusive).</summary>
    Task<Stream> OpenReadAsync(string path, long from = 0, long? to = null, CancellationToken ct = default);

    /// <summary>Create or overwrite a file, creating parent folders as needed.</summary>
    Task WriteAsync(string path, Stream content, DateTimeOffset? modified = null, CancellationToken ct = default);

    /// <summary>Create a folder (and its parents). No-op when it already exists.</summary>
    Task CreateFolderAsync(string path, CancellationToken ct = default);

    Task DeleteAsync(string path, CancellationToken ct = default);

    /// <summary>Move/rename to an exact destination path that must not exist yet.</summary>
    Task MoveAsync(string source, string destination, CancellationToken ct = default);

    /// <summary>Copy a file or folder tree to an exact destination path that must not exist yet.</summary>
    Task CopyAsync(string source, string destination, CancellationToken ct = default);

    /// <summary>Total and free bytes, when known.</summary>
    Task<(long? Total, long? Free)> CapacityAsync(CancellationToken ct = default);

    /// <summary>Server-side full-text search. Returns matching item ids, or null when the
    /// backend has no index (the caller then scans file contents itself).</summary>
    Task<IReadOnlyCollection<string>?> FullTextSearchAsync(string text, CancellationToken ct = default);
}

public static class StoragePath
{
    /// <summary>Normalize a client-supplied path: forward slashes, no leading/trailing slash,
    /// no empty, "." or ".." segments. Anything trying to climb out of the root is rejected.</summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var clean = new List<string>(parts.Length);
        foreach (var raw in parts)
        {
            var p = raw.Trim();
            if (p.Length == 0 || p == ".") continue;
            if (p == "..") throw new UnauthorizedAccessException("Path escapes the share root.");
            if (p.Contains(':')) throw new UnauthorizedAccessException("Absolute paths are not allowed.");
            clean.Add(p);
        }
        return string.Join('/', clean);
    }

    public static string Combine(string a, string b)
    {
        a = a.Trim('/'); b = b.Trim('/');
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        return a + "/" + b;
    }

    public static string Parent(string path)
    {
        var i = path.LastIndexOf('/');
        return i < 0 ? "" : path[..i];
    }

    public static string Name(string path)
    {
        var i = path.LastIndexOf('/');
        return i < 0 ? path : path[(i + 1)..];
    }

    /// <summary>True when <paramref name="path"/> equals or lies under <paramref name="folder"/>.</summary>
    public static bool IsWithin(string path, string folder) =>
        folder.Length == 0 || path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Read-only view over part of another stream; optionally disposes an owner
/// (e.g. the HTTP response that produced the stream) when closed.</summary>
public sealed class BoundedStream : Stream
{
    private readonly Stream _inner;
    private readonly IDisposable? _owner;
    private long _remaining;

    public BoundedStream(Stream inner, long? length, IDisposable? owner = null)
    {
        _inner = inner; _owner = owner; _remaining = length ?? long.MaxValue;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_remaining <= 0) return 0;
        var n = _inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
        _remaining -= n;
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (_remaining <= 0) return 0;
        var n = await _inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], ct);
        _remaining -= n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _inner.Dispose(); _owner?.Dispose(); }
        base.Dispose(disposing);
    }
}
