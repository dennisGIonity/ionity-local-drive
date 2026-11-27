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

        g.MapGet("/manifest", async (ShareService share, string? path, bool? hash, CancellationToken ct) =>
        {
            Services.Storage.StorageItem? root;
            try { root = await share.StatAsync(path, ct); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            if (root is not { IsDir: true }) return Results.NotFound(new { error = "Folder not found" });
            var basePath = root.Path;

            var entries = new List<object>();
            await foreach (var f in share.WalkAsync(basePath, ct))
            {
                if (f.IsDir) continue;
                string? h = f.Hash; // Google Drive supplies an MD5 for free
                if (hash == true && h == null && !share.IsCloud && f.Size <= 256L * 1024 * 1024)
                {
                    try { await using var fs = await share.OpenReadAsync(f.Path, ct: ct); h = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)); }
                    catch { }
                }
                entries.Add(new
                {
                    path = f.Path,
                    size = f.Size,
                    mtime = f.Modified.ToUnixTimeMilliseconds(),
                    hash = hash == true ? h : null
                });
                if (entries.Count >= 100_000) break;
            }
            return Results.Ok(new { root = path ?? "", generatedAt = DateTimeOffset.UtcNow, files = entries });
        });
    }
}
