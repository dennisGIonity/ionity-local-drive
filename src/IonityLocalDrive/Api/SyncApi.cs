using System.Security.Cryptography;
using IonityLocalDrive.Services;

namespace IonityLocalDrive.Api;

/// <summary>
/// Delta-sync support: a recursive manifest (path, size, mtime, optional hash) lets any client
/// (the web app's Folder Sync, scripts, other Ionity nodes) upload/download only what changed.
/// </summary>
public static class SyncApi
{
    public static void MapSyncApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/sync");

        g.MapGet("/manifest", (ShareService share, string? path, bool? hash) =>
        {
            string root;
            try { root = share.Resolve(path); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            if (!Directory.Exists(root)) return Results.NotFound(new { error = "Folder not found" });

            var entries = new List<object>();
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var f in Directory.EnumerateFiles(root, "*", opts))
            {
                FileInfo fi;
                try { fi = new FileInfo(f); } catch { continue; }
                string? h = null;
                if (hash == true && fi.Length <= 256L * 1024 * 1024)
                {
                    try { using var fs = File.OpenRead(f); h = Convert.ToHexString(SHA256.HashData(fs)); }
                    catch { }
                }
                entries.Add(new
                {
                    path = share.ToRelative(f),
                    size = fi.Length,
                    mtime = ((DateTimeOffset)fi.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                    hash = h
                });
                if (entries.Count >= 100_000) break;
            }
            return Results.Ok(new { root = path ?? "", generatedAt = DateTimeOffset.UtcNow, files = entries });
        });
    }
}
