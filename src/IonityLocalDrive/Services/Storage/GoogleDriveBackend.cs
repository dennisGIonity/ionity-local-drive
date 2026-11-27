using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.StaticFiles;

namespace IonityLocalDrive.Services.Storage;

/// <summary>
/// Cloud mode: the drive IS a Google Drive folder. Every list, read, upload, rename, move and
/// delete goes straight to the Drive API — nothing is mirrored or synced to this machine.
/// Files you add or remove in Google Drive yourself show up on every device (see
/// <see cref="DriveWatchService"/>), and anything uploaded through the app lands in the folder.
///
/// Paths are mapped to Drive ids by walking folder listings, which are cached briefly
/// (GoogleDrive.CacheSeconds) to keep the app snappy without going stale.
/// Google Docs/Sheets/Slides/Drawings appear as .docx/.xlsx/.pptx/.png and are exported on download.
/// Shortcuts are followed to their target.
/// </summary>
public sealed class GoogleDriveBackend : IStorageBackend
{
    // IONITY_GOOGLE_API_BASE lets the test suite point the backend at a local Drive emulator.
    private static readonly string ApiBase =
        (Environment.GetEnvironmentVariable("IONITY_GOOGLE_API_BASE") ?? "https://www.googleapis.com").TrimEnd('/');
    private static readonly string Api = ApiBase + "/drive/v3/";
    private static readonly string UploadApi = ApiBase + "/upload/drive/v3/";
    private const string FolderMime = "application/vnd.google-apps.folder";
    private const string ShortcutMime = "application/vnd.google-apps.shortcut";
    private const string FileFields =
        "id,name,mimeType,size,modifiedTime,md5Checksum,parents,shortcutDetails(targetId,targetMimeType)";
    private const int ChunkSize = 8 * 1024 * 1024; // multiple of 256 KiB, as resumable uploads require
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary>Google-native types → (extension shown, export MIME type).</summary>
    private static readonly Dictionary<string, (string Ext, string Mime)> Exports = new()
    {
        ["application/vnd.google-apps.document"] = (".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
        ["application/vnd.google-apps.spreadsheet"] = (".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        ["application/vnd.google-apps.presentation"] = (".pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation"),
        ["application/vnd.google-apps.drawing"] = (".png", "image/png"),
    };

    private sealed record Node(
        string Id, string? ShortcutId, string RawName, string Name, bool IsDir, long Size,
        DateTimeOffset Modified, string Mime, string? Md5, string? ExportMime)
    {
        /// <summary>The Drive object to rename/move/delete (the shortcut itself, not its target).</summary>
        public string HandleId => ShortcutId ?? Id;
    }

    private readonly AppConfig _cfg;
    private readonly GoogleAuth _auth;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _concurrency = new(8, 8);
    private readonly ConcurrentDictionary<string, (Node Node, DateTimeOffset Exp)> _byPath = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (List<Node> Kids, DateTimeOffset Exp)> _children = new();
    private Node? _root;
    private string? _changesToken;

    public GoogleDriveBackend(AppConfig cfg, GoogleAuth auth, HttpClient http)
    {
        _cfg = cfg; _auth = auth; _http = http;
        _http.Timeout = Timeout.InfiniteTimeSpan; // large uploads/downloads; per-call cancellation instead
    }

    public string Mode => "GoogleDrive";
    public string FolderId => _cfg.GoogleDrive.FolderId;
    public string DisplayRoot => "https://drive.google.com/drive/folders/" + FolderId;
    public string? LocalRoot => null;
    public string RootName => _root?.RawName ?? "Google Drive";
    private TimeSpan Ttl => TimeSpan.FromSeconds(Math.Max(2, _cfg.GoogleDrive.CacheSeconds));

    // ------------------------------------------------------------------ HTTP plumbing

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, bool okOn308 = false)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var req = make();
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _auth.GetAccessTokenAsync(ct));
            HttpResponseMessage resp;
            await _concurrency.WaitAsync(ct);
            try { resp = await _http.SendAsync(req, completion, ct); }
            catch (HttpRequestException) when (attempt < 4)
            {
                await Task.Delay(Backoff(attempt), ct);
                continue;
            }
            finally { _concurrency.Release(); }

            if (resp.IsSuccessStatusCode || (okOn308 && (int)resp.StatusCode == 308)) return resp;
            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                resp.Dispose(); _auth.Invalidate(); continue;
            }
            var retryable = resp.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError ||
                            (resp.StatusCode == HttpStatusCode.Forbidden && await IsRateLimitAsync(resp, ct));
            if (retryable && attempt < 4)
            {
                resp.Dispose();
                await Task.Delay(Backoff(attempt), ct);
                continue;
            }
            await ThrowForAsync(resp, ct);
        }
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromMilliseconds(400 * Math.Pow(2, attempt) + Random.Shared.Next(0, 250));

    private static async Task<bool> IsRateLimitAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            await resp.Content.LoadIntoBufferAsync(ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            return body.Contains("RateLimitExceeded", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static async Task ThrowForAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        string message;
        try
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            message = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>() ?? body;
        }
        catch { message = resp.ReasonPhrase ?? "error"; }
        var status = resp.StatusCode;
        resp.Dispose();
        throw status switch
        {
            HttpStatusCode.NotFound => new FileNotFoundException("Google Drive: " + message),
            HttpStatusCode.Forbidden => new IOException("Google Drive refused the request: " + message),
            HttpStatusCode.Unauthorized => new InvalidOperationException("Google Drive sign-in expired: " + message + " — run IonityLocalDrive --google-login"),
            _ => new IOException($"Google Drive error {(int)status}: {message}")
        };
    }

    private async Task<JsonNode> JsonAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        using var resp = await SendAsync(make, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        return JsonNode.Parse(body.Length == 0 ? "{}" : body)!;
    }

    private static HttpRequestMessage Req(HttpMethod method, string url, JsonNode? body = null)
    {
        var r = new HttpRequestMessage(method, url);
        if (body != null) r.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return r;
    }

    private static string Q(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

    // ------------------------------------------------------------------ path ↔ id mapping

    private Node ToNode(JsonNode f)
    {
        var id = f["id"]!.GetValue<string>();
        var raw = f["name"]?.GetValue<string>() ?? id;
        var mime = f["mimeType"]?.GetValue<string>() ?? "application/octet-stream";
        string? shortcut = null;
        if (mime == ShortcutMime && f["shortcutDetails"] is { } sd)
        {
            shortcut = id;
            id = sd["targetId"]?.GetValue<string>() ?? id;
            mime = sd["targetMimeType"]?.GetValue<string>() ?? mime;
        }
        var isDir = mime == FolderMime;
        long size = long.TryParse(f["size"]?.GetValue<string>(), out var s) ? s : -1;
        var mod = DateTimeOffset.TryParse(f["modifiedTime"]?.GetValue<string>(), out var m) ? m : DateTimeOffset.UnixEpoch;
        string name = raw;
        string? export = null;
        if (Exports.TryGetValue(mime, out var ex))
        {
            export = ex.Mime;
            if (!raw.EndsWith(ex.Ext, StringComparison.OrdinalIgnoreCase)) name = raw + ex.Ext;
        }
        name = name.Replace('/', '∕'); // a "/" in a Drive name would break paths
        return new Node(id, shortcut, raw, name, isDir, size, mod, mime, f["md5Checksum"]?.GetValue<string>(), export);
    }

    private static bool Supported(Node n) =>
        n.IsDir || n.ExportMime != null || !n.Mime.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal);

    private async Task<Node> RootAsync(CancellationToken ct)
    {
        if (_root != null) return _root;
        var f = await JsonAsync(() => Req(HttpMethod.Get,
            $"{Api}files/{FolderId}?supportsAllDrives=true&fields={Uri.EscapeDataString(FileFields)}"), ct);
        var node = ToNode(f);
        if (!node.IsDir) throw new InvalidOperationException($"Google Drive id {FolderId} is not a folder.");
        return _root = node;
    }

    private async Task<List<Node>> ChildrenAsync(Node folder, CancellationToken ct)
    {
        if (_children.TryGetValue(folder.Id, out var c) && c.Exp > DateTimeOffset.UtcNow) return c.Kids;
        var all = new List<Node>();
        string? page = null;
        do
        {
            var url = $"{Api}files?q={Uri.EscapeDataString($"'{folder.Id}' in parents and trashed = false")}" +
                      $"&fields={Uri.EscapeDataString($"nextPageToken,files({FileFields})")}" +
                      "&pageSize=1000&supportsAllDrives=true&includeItemsFromAllDrives=true&corpora=allDrives" +
                      (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : "");
            var j = await JsonAsync(() => Req(HttpMethod.Get, url), ct);
            foreach (var f in j["files"]?.AsArray() ?? [])
                if (f != null) all.Add(ToNode(f));
            page = j["nextPageToken"]?.GetValue<string>();
        } while (page != null);

        // Drive allows duplicate names in one folder; a path must map to one item. Prefer folders, then newest.
        var kids = all.Where(Supported)
            .GroupBy(n => n.Name, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(n => n.IsDir).ThenByDescending(n => n.Modified).First())
            .ToList();
        _children[folder.Id] = (kids, DateTimeOffset.UtcNow + Ttl);
        return kids;
    }

    private async Task<Node?> ResolveAsync(string path, CancellationToken ct)
    {
        if (path.Length == 0) return await RootAsync(ct);
        if (_byPath.TryGetValue(path, out var hit) && hit.Exp > DateTimeOffset.UtcNow) return hit.Node;
        var parent = await ResolveAsync(StoragePath.Parent(path), ct);
        if (parent is not { IsDir: true }) return null;
        var name = StoragePath.Name(path);
        var kids = await ChildrenAsync(parent, ct);
        var node = kids.FirstOrDefault(k => k.Name.Equals(name, StringComparison.Ordinal))
                   ?? kids.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (node != null) _byPath[path] = (node, DateTimeOffset.UtcNow + Ttl);
        return node;
    }

    private async Task<Node> RequireAsync(string path, CancellationToken ct) =>
        await ResolveAsync(path, ct) ?? throw new FileNotFoundException(path);

    /// <summary>Forget cached listings of these folders (by Drive id) and every cached path
    /// at or below the given paths, so the next read goes back to Google Drive.</summary>
    private void Invalidate(IEnumerable<string?> folderIds, params string[] paths)
    {
        var ids = new HashSet<string>(folderIds.Where(i => i != null)!);
        foreach (var p in paths)
        {
            if (p.Length == 0) { if (_root != null) ids.Add(_root.Id); continue; }
            if (_byPath.TryGetValue(p, out var e)) ids.Add(e.Node.Id);
        }
        foreach (var id in ids) _children.TryRemove(id, out _);
        foreach (var p in paths.Where(p => p.Length > 0))
            foreach (var key in _byPath.Keys)
                if (StoragePath.IsWithin(key, p)) _byPath.TryRemove(key, out _);
    }

    public void ClearCache()
    {
        _children.Clear();
        _byPath.Clear();
    }

    private StorageItem ToItem(Node n, string path) =>
        new(n.Name, path, n.IsDir, n.IsDir ? -1 : Math.Max(n.Size, 0), n.Modified, n.Md5, n.Id);

    // ------------------------------------------------------------------ IStorageBackend

    public async Task<StorageItem?> StatAsync(string path, CancellationToken ct = default)
    {
        var n = await ResolveAsync(path, ct);
        return n == null ? null : ToItem(n, path);
    }

    public async Task<IReadOnlyList<StorageItem>> ListAsync(string path, CancellationToken ct = default)
    {
        var folder = await ResolveAsync(path, ct);
        if (folder is not { IsDir: true }) throw new DirectoryNotFoundException(path);
        var kids = await ChildrenAsync(folder, ct);
        var exp = DateTimeOffset.UtcNow + Ttl;
        var list = new List<StorageItem>(kids.Count);
        foreach (var k in kids)
        {
            var p = StoragePath.Combine(path, k.Name);
            _byPath[p] = (k, exp);
            list.Add(ToItem(k, p));
        }
        return list;
    }

    public async IAsyncEnumerable<StorageItem> WalkAsync(string path, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var start = await ResolveAsync(path, ct);
        if (start is not { IsDir: true }) yield break;
        var visited = new HashSet<string> { start.Id };
        var level = new List<(string Path, Node Node)> { (path, start) };
        while (level.Count > 0)
        {
            var listings = await Task.WhenAll(level.Select(async l => (l.Path, Kids: await ChildrenAsync(l.Node, ct))));
            var next = new List<(string, Node)>();
            foreach (var (parentPath, kids) in listings)
            {
                foreach (var k in kids)
                {
                    var p = StoragePath.Combine(parentPath, k.Name);
                    yield return ToItem(k, p);
                    if (k.IsDir && visited.Add(k.Id)) next.Add((p, k)); // shortcuts can form loops
                }
            }
            level = next;
        }
    }

    public async Task<Stream> OpenReadAsync(string path, long from = 0, long? to = null, CancellationToken ct = default)
    {
        var n = await RequireAsync(path, ct);
        if (n.IsDir) throw new FileNotFoundException(path);
        if (n.ExportMime != null)
        {
            var exportResp = await SendAsync(() => Req(HttpMethod.Get,
                $"{Api}files/{n.Id}/export?mimeType={Uri.EscapeDataString(n.ExportMime)}"), ct,
                HttpCompletionOption.ResponseHeadersRead);
            return new BoundedStream(await exportResp.Content.ReadAsStreamAsync(ct), null, exportResp);
        }
        var resp = await SendAsync(() =>
        {
            var r = Req(HttpMethod.Get, $"{Api}files/{n.Id}?alt=media&supportsAllDrives=true&acknowledgeAbuse=false");
            if (from > 0 || to.HasValue) r.Headers.Range = new RangeHeaderValue(from, to);
            return r;
        }, ct, HttpCompletionOption.ResponseHeadersRead);
        return new BoundedStream(await resp.Content.ReadAsStreamAsync(ct), null, resp);
    }

    public async Task WriteAsync(string path, Stream content, DateTimeOffset? modified = null, CancellationToken ct = default)
    {
        if (path.Length == 0) throw new UnauthorizedAccessException("Cannot overwrite the root.");
        var parentPath = StoragePath.Parent(path);
        var parent = await EnsureFolderAsync(parentPath, ct);
        var existing = await ResolveAsync(path, ct);
        if (existing is { IsDir: true }) throw new IOException("A folder with that name already exists.");

        var name = StoragePath.Name(path);
        var meta = new JsonObject { ["name"] = name };
        if (modified.HasValue) meta["modifiedTime"] = modified.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        ContentTypes.TryGetContentType(name, out var mime);
        mime ??= "application/octet-stream";

        string url; HttpMethod method;
        if (existing != null && existing.ExportMime == null && existing.ShortcutId == null)
        {
            url = $"{UploadApi}files/{existing.Id}?uploadType=resumable&supportsAllDrives=true";
            method = HttpMethod.Patch;
        }
        else
        {
            meta["parents"] = new JsonArray(parent.Id);
            url = $"{UploadApi}files?uploadType=resumable&supportsAllDrives=true";
            method = HttpMethod.Post;
        }

        Uri session;
        using (var start = await SendAsync(() =>
               {
                   var r = Req(method, url, meta);
                   r.Headers.Add("X-Upload-Content-Type", mime);
                   return r;
               }, ct))
            session = start.Headers.Location ?? throw new IOException("Google Drive did not return an upload session.");

        var a = new byte[ChunkSize];
        var b = new byte[ChunkSize];
        var na = await ReadFullAsync(content, a, ct);
        long offset = 0;
        while (true)
        {
            var nb = na == ChunkSize ? await ReadFullAsync(content, b, ct) : 0;
            var last = nb == 0;
            var chunk = a; var len = na; var off = offset;
            using var resp = await SendAsync(() =>
            {
                var r = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent(chunk, 0, len) };
                r.Content.Headers.ContentRange = len == 0
                    ? new ContentRangeHeaderValue(off)
                    : last
                        ? new ContentRangeHeaderValue(off, off + len - 1, off + len)
                        : new ContentRangeHeaderValue(off, off + len - 1);
                return r;
            }, ct, okOn308: true);

            if ((int)resp.StatusCode == 308)
            {
                if (last) throw new IOException("Google Drive upload did not complete.");
                var range = resp.Headers.TryGetValues("Range", out var rv) ? rv.FirstOrDefault() : null;
                var committed = range != null && long.TryParse(range[(range.IndexOf('-') + 1)..], out var end) ? end + 1 : -1;
                if (committed != offset + len) throw new IOException("Google Drive upload lost data; please retry.");
            }
            offset += len;
            if (last) break;
            (a, b) = (b, a);
            na = nb;
        }
        Invalidate([parent.Id], path);
    }

    private static async Task<int> ReadFullAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(total), ct);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    public async Task CreateFolderAsync(string path, CancellationToken ct = default) => await EnsureFolderAsync(path, ct);

    private async Task<Node> EnsureFolderAsync(string path, CancellationToken ct)
    {
        var existing = await ResolveAsync(path, ct);
        if (existing != null)
        {
            if (!existing.IsDir) throw new IOException($"'{path}' is a file, not a folder.");
            return existing;
        }
        var parentPath = StoragePath.Parent(path);
        var parent = await EnsureFolderAsync(parentPath, ct);
        var meta = new JsonObject
        {
            ["name"] = StoragePath.Name(path),
            ["mimeType"] = FolderMime,
            ["parents"] = new JsonArray(parent.Id)
        };
        var f = await JsonAsync(() => Req(HttpMethod.Post,
            $"{Api}files?supportsAllDrives=true&fields={Uri.EscapeDataString(FileFields)}", meta), ct);
        var node = ToNode(f);
        Invalidate([parent.Id]);
        _byPath[path] = (node, DateTimeOffset.UtcNow + Ttl);
        return node;
    }

    public async Task DeleteAsync(string path, CancellationToken ct = default)
    {
        if (path.Length == 0) throw new UnauthorizedAccessException("Cannot delete the root.");
        var n = await RequireAsync(path, ct);
        var parent = await ResolveAsync(StoragePath.Parent(path), ct);
        // Deleted items go to the Google Drive bin (recoverable for 30 days), never permanently.
        using var _ = await SendAsync(() => Req(HttpMethod.Patch,
            $"{Api}files/{n.HandleId}?supportsAllDrives=true&fields=id", new JsonObject { ["trashed"] = true }), ct);
        Invalidate([parent?.Id, n.Id], path);
    }

    public async Task MoveAsync(string source, string destination, CancellationToken ct = default)
    {
        if (source.Length == 0) throw new UnauthorizedAccessException("Cannot move the root.");
        var n = await RequireAsync(source, ct);
        if (await ResolveAsync(destination, ct) != null) throw new IOException($"'{destination}' already exists.");
        var srcParentPath = StoragePath.Parent(source);
        var dstParentPath = StoragePath.Parent(destination);
        var srcParent = await RequireAsync(srcParentPath, ct);
        var dstParent = await EnsureFolderAsync(dstParentPath, ct);

        var name = StoragePath.Name(destination);
        if (n.ExportMime != null && Exports.TryGetValue(n.Mime, out var ex) &&
            name.EndsWith(ex.Ext, StringComparison.OrdinalIgnoreCase) && !n.RawName.EndsWith(ex.Ext, StringComparison.OrdinalIgnoreCase))
            name = name[..^ex.Ext.Length]; // keep Google Docs names free of the export extension

        var url = $"{Api}files/{n.HandleId}?supportsAllDrives=true&fields=id";
        if (srcParent.Id != dstParent.Id) url += $"&addParents={dstParent.Id}&removeParents={srcParent.Id}";
        using var _ = await SendAsync(() => Req(HttpMethod.Patch, url, new JsonObject { ["name"] = name }), ct);
        Invalidate([srcParent.Id, dstParent.Id, n.Id], source, destination);
    }

    public async Task CopyAsync(string source, string destination, CancellationToken ct = default)
    {
        var n = await RequireAsync(source, ct);
        if (await ResolveAsync(destination, ct) != null) throw new IOException($"'{destination}' already exists.");
        if (n.IsDir)
        {
            await EnsureFolderAsync(destination, ct);
            foreach (var kid in await ChildrenAsync(n, ct))
                await CopyAsync(StoragePath.Combine(source, kid.Name), StoragePath.Combine(destination, kid.Name), ct);
            return;
        }
        var dstParentPath = StoragePath.Parent(destination);
        var dstParent = await EnsureFolderAsync(dstParentPath, ct);
        var name = StoragePath.Name(destination);
        if (n.ExportMime != null && Exports.TryGetValue(n.Mime, out var ex) &&
            name.EndsWith(ex.Ext, StringComparison.OrdinalIgnoreCase) && !n.RawName.EndsWith(ex.Ext, StringComparison.OrdinalIgnoreCase))
            name = name[..^ex.Ext.Length];
        using var _ = await SendAsync(() => Req(HttpMethod.Post,
            $"{Api}files/{n.Id}/copy?supportsAllDrives=true&fields=id",
            new JsonObject { ["name"] = name, ["parents"] = new JsonArray(dstParent.Id) }), ct);
        Invalidate([dstParent.Id], destination);
    }

    public async Task<(long? Total, long? Free)> CapacityAsync(CancellationToken ct = default)
    {
        try
        {
            var j = await JsonAsync(() => Req(HttpMethod.Get, $"{Api}about?fields=storageQuota"), ct);
            var q = j["storageQuota"];
            long? limit = long.TryParse(q?["limit"]?.GetValue<string>(), out var l) ? l : null;
            long? usage = long.TryParse(q?["usage"]?.GetValue<string>(), out var u) ? u : null;
            return (limit, limit.HasValue && usage.HasValue ? limit - usage : null);
        }
        catch { return (null, null); }
    }

    public async Task<IReadOnlyCollection<string>?> FullTextSearchAsync(string text, CancellationToken ct = default)
    {
        var ids = new HashSet<string>();
        string? page = null;
        var pages = 0;
        do
        {
            var url = $"{Api}files?q={Uri.EscapeDataString($"fullText contains '{Q(text)}' and trashed = false")}" +
                      $"&fields={Uri.EscapeDataString("nextPageToken,files(id)")}" +
                      "&pageSize=1000&supportsAllDrives=true&includeItemsFromAllDrives=true&corpora=allDrives" +
                      (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : "");
            var j = await JsonAsync(() => Req(HttpMethod.Get, url), ct);
            foreach (var f in j["files"]?.AsArray() ?? [])
                if (f?["id"]?.GetValue<string>() is { } id) ids.Add(id);
            page = j["nextPageToken"]?.GetValue<string>();
        } while (page != null && ++pages < 5);
        return ids;
    }

    // ------------------------------------------------------------------ startup + change feed

    /// <summary>Checks sign-in and folder access; returns the folder name and whether it is writable.</summary>
    public async Task<(string Name, bool CanAdd)> VerifyAsync(CancellationToken ct)
    {
        var f = await JsonAsync(() => Req(HttpMethod.Get,
            $"{Api}files/{FolderId}?supportsAllDrives=true&fields={Uri.EscapeDataString("id,name,mimeType,capabilities(canAddChildren)")}"), ct);
        if (f["mimeType"]?.GetValue<string>() != FolderMime)
            throw new InvalidOperationException($"Google Drive id {FolderId} is not a folder.");
        _root = null;
        await RootAsync(ct);
        return (f["name"]?.GetValue<string>() ?? FolderId, f["capabilities"]?["canAddChildren"]?.GetValue<bool>() ?? false);
    }

    /// <summary>
    /// Reads the Drive change feed. Returns the folder paths (relative to the root) whose contents
    /// changed outside the app since the last call, so devices can refresh. Empty when nothing
    /// relevant changed. The first call only records the starting point.
    /// </summary>
    public async Task<HashSet<string>> PollChangesAsync(CancellationToken ct)
    {
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        if (_changesToken == null)
        {
            var s = await JsonAsync(() => Req(HttpMethod.Get, $"{Api}changes/startPageToken?supportsAllDrives=true"), ct);
            _changesToken = s["startPageToken"]?.GetValue<string>();
            return dirs;
        }

        // Folder id → path for every folder we currently know about.
        var known = new Dictionary<string, string>();
        if (_root != null) known[_root.Id] = "";
        foreach (var (p, e) in _byPath)
            if (e.Node.IsDir) known[e.Node.Id] = p;
        var knownItems = new HashSet<string>(_byPath.Values.Select(v => v.Node.Id));

        var relevant = false;
        string? page = _changesToken;
        while (page != null)
        {
            var url = $"{Api}changes?pageToken={Uri.EscapeDataString(page)}&pageSize=1000" +
                      "&supportsAllDrives=true&includeItemsFromAllDrives=true&includeRemoved=true" +
                      $"&fields={Uri.EscapeDataString("nextPageToken,newStartPageToken,changes(fileId,removed,file(parents,trashed))")}";
            var j = await JsonAsync(() => Req(HttpMethod.Get, url), ct);
            foreach (var c in j["changes"]?.AsArray() ?? [])
            {
                if (c == null) continue;
                var fileId = c["fileId"]?.GetValue<string>();
                var parents = c["file"]?["parents"]?.AsArray().Select(x => x?.GetValue<string>()).ToList() ?? [];
                var hit = false;
                foreach (var pid in parents)
                    if (pid != null && known.TryGetValue(pid, out var dir)) { dirs.Add(dir); hit = true; }
                if (fileId != null && knownItems.Contains(fileId))
                {
                    hit = true;
                    foreach (var (p, e) in _byPath)
                        if (e.Node.Id == fileId) dirs.Add(StoragePath.Parent(p));
                }
                relevant |= hit;
            }
            if (j["newStartPageToken"]?.GetValue<string>() is { } next) { _changesToken = next; page = null; }
            else page = j["nextPageToken"]?.GetValue<string>();
        }
        if (relevant) ClearCache();
        return dirs;
    }
}
