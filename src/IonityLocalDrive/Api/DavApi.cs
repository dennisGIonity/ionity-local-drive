using System.Text;
using System.Xml;
using IonityLocalDrive.Services;
using IonityLocalDrive.Services.Storage;

namespace IonityLocalDrive.Api;

/// <summary>
/// Minimal class-1 WebDAV endpoint at /dav so the drive can be mounted natively:
///   Windows : Map Network Drive → https://ionity.wifi-drive/dav
///   Linux   : davfs2 / GNOME "Other Locations" → davs://ionity.wifi-drive/dav
///   Android : CX / Solid Explorer / Material Files → WebDAV
/// Supports OPTIONS, PROPFIND (depth 0/1), GET, HEAD, PUT, MKCOL, DELETE, MOVE, COPY.
/// </summary>
public static class DavApi
{
    public static void MapDav(this WebApplication app)
    {
        app.Map("/dav/{**davPath}", HandleAsync);
        app.Map("/dav", HandleAsync);
    }

    private static async Task HandleAsync(HttpContext ctx)
    {
        var share = ctx.RequestServices.GetRequiredService<ShareService>();
        var ct = ctx.RequestAborted;
        string rel;
        try { rel = share.Resolve(ctx.Request.RouteValues["davPath"] as string ?? ""); }
        catch (UnauthorizedAccessException) { ctx.Response.StatusCode = 403; return; }

        try
        {
            switch (ctx.Request.Method.ToUpperInvariant())
            {
                case "OPTIONS":
                    ctx.Response.Headers["DAV"] = "1";
                    ctx.Response.Headers["MS-Author-Via"] = "DAV";
                    ctx.Response.Headers.Allow = "OPTIONS, PROPFIND, GET, HEAD, PUT, MKCOL, DELETE, MOVE, COPY";
                    ctx.Response.StatusCode = 200;
                    return;

                case "PROPFIND":
                    await PropFindAsync(ctx, share, rel);
                    return;

                case "GET":
                case "HEAD":
                {
                    var item = await share.StatAsync(rel, ct);
                    if (item == null) { ctx.Response.StatusCode = 404; return; }
                    if (item.IsDir) { await PropFindAsync(ctx, share, rel); return; }
                    await FileServing.ServeAsync(ctx, share, rel, inline: true);
                    return;
                }

                case "PUT":
                {
                    var dir = StoragePath.Parent(rel);
                    var name = StoragePath.Name(rel);
                    if (string.IsNullOrEmpty(name)) { ctx.Response.StatusCode = 400; return; }
                    var existed = await share.StatAsync(rel, ct) != null;
                    await share.SaveUploadAsync(dir, name, ctx.Request.Body, ct, overwrite: true);
                    ctx.Response.StatusCode = existed ? 204 : 201;
                    return;
                }

                case "MKCOL":
                    if (await share.StatAsync(rel, ct) != null) { ctx.Response.StatusCode = 405; return; }
                    await share.CreateFolderAsync(rel, ct);
                    ctx.Response.StatusCode = 201;
                    return;

                case "DELETE":
                    if (await share.StatAsync(rel, ct) == null) { ctx.Response.StatusCode = 404; return; }
                    await share.DeleteAsync(rel, ct);
                    ctx.Response.StatusCode = 204;
                    return;

                case "MOVE":
                case "COPY":
                {
                    var destRel = ParseDestination(ctx);
                    if (destRel == null) { ctx.Response.StatusCode = 400; return; }
                    try
                    {
                        destRel = share.Resolve(destRel);
                        var destDir = StoragePath.Parent(destRel);
                        var moved = await share.CopyOrMoveAsync(rel, destDir, move: ctx.Request.Method == "MOVE", ct);
                        // WebDAV expects the exact destination name
                        if (StoragePath.Name(moved) != StoragePath.Name(destRel))
                            await share.RenameAsync(moved, StoragePath.Name(destRel), ct);
                        ctx.Response.StatusCode = 201;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { ctx.Response.StatusCode = 409; }
                    return;
                }

                default:
                    ctx.Response.StatusCode = 405;
                    return;
            }
        }
        catch (UnauthorizedAccessException) { if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 403; }
        catch (FileNotFoundException) { if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 404; }
        catch (DirectoryNotFoundException) { if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 404; }
        catch (IOException) { if (!ctx.Response.HasStarted) ctx.Response.StatusCode = 409; }
    }

    private static string? ParseDestination(HttpContext ctx)
    {
        var dest = ctx.Request.Headers["Destination"].ToString();
        if (string.IsNullOrEmpty(dest)) return null;
        try
        {
            var path = Uri.TryCreate(dest, UriKind.Absolute, out var u) ? u.AbsolutePath : dest;
            path = Uri.UnescapeDataString(path);
            var idx = path.IndexOf("/dav", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            return path[(idx + 4)..].TrimStart('/');
        }
        catch { return null; }
    }

    private static async Task PropFindAsync(HttpContext ctx, ShareService share, string rel)
    {
        var item = await share.StatAsync(rel, ctx.RequestAborted);
        if (item == null) { ctx.Response.StatusCode = 404; return; }
        var depth = ctx.Request.Headers["Depth"].ToString();
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\">");

        AppendEntry(sb, item);
        if (depth != "0" && item.IsDir)
        {
            foreach (var child in await share.Store.ListAsync(rel, ctx.RequestAborted))
                AppendEntry(sb, child);
        }
        sb.Append("</D:multistatus>");

        ctx.Response.StatusCode = 207;
        ctx.Response.ContentType = "application/xml; charset=utf-8";
        await ctx.Response.WriteAsync(sb.ToString(), ctx.RequestAborted);
    }

    private static void AppendEntry(StringBuilder sb, StorageItem item)
    {
        var name = item.Path.Length == 0 ? "IonityDrive" : item.Name;
        var href = "/dav/" + string.Join('/', item.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        if (item.IsDir && !href.EndsWith('/')) href += "/";

        sb.Append("<D:response><D:href>").Append(XmlEscape(href)).Append("</D:href><D:propstat><D:prop>");
        sb.Append("<D:displayname>").Append(XmlEscape(name)).Append("</D:displayname>");
        if (item.IsDir)
        {
            sb.Append("<D:resourcetype><D:collection/></D:resourcetype>");
        }
        else
        {
            sb.Append("<D:resourcetype/>");
            if (item.Size >= 0) sb.Append("<D:getcontentlength>").Append(item.Size).Append("</D:getcontentlength>");
            sb.Append("<D:getcontenttype>").Append(XmlEscape(FileServing.MimeFor(item.Name))).Append("</D:getcontenttype>");
        }
        sb.Append("<D:getlastmodified>").Append(item.Modified.UtcDateTime.ToString("R")).Append("</D:getlastmodified>");
        sb.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    private static string XmlEscape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c switch { '<' => "&lt;", '>' => "&gt;", '&' => "&amp;", '"' => "&quot;", '\'' => "&apos;", _ => c.ToString() });
        return sb.ToString();
    }
}
