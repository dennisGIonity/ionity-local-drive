using System.Text;
using System.Xml;
using IonityLocalDrive.Services;
using Microsoft.AspNetCore.StaticFiles;

namespace IonityLocalDrive.Api;

/// <summary>
/// Minimal class-1 WebDAV endpoint at /dav so the drive can be mounted natively:
///   Windows : Map Network Drive → https://ionity.local.home/dav
///   Linux   : davfs2 / GNOME "Other Locations" → davs://ionity.local.home/dav
///   Android : CX / Solid Explorer / Material Files → WebDAV
/// Supports OPTIONS, PROPFIND (depth 0/1), GET, HEAD, PUT, MKCOL, DELETE, MOVE, COPY.
/// </summary>
public static class DavApi
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static void MapDav(this WebApplication app)
    {
        app.Map("/dav/{**davPath}", HandleAsync);
        app.Map("/dav", HandleAsync);
    }

    private static async Task HandleAsync(HttpContext ctx)
    {
        var share = ctx.RequestServices.GetRequiredService<ShareService>();
        var rel = (ctx.Request.RouteValues["davPath"] as string ?? "").Replace('\\', '/');

        string full;
        try { full = share.Resolve(rel); }
        catch (UnauthorizedAccessException) { ctx.Response.StatusCode = 403; return; }

        switch (ctx.Request.Method.ToUpperInvariant())
        {
            case "OPTIONS":
                ctx.Response.Headers["DAV"] = "1";
                ctx.Response.Headers["MS-Author-Via"] = "DAV";
                ctx.Response.Headers.Allow = "OPTIONS, PROPFIND, GET, HEAD, PUT, MKCOL, DELETE, MOVE, COPY";
                ctx.Response.StatusCode = 200;
                return;

            case "PROPFIND":
                await PropFindAsync(ctx, share, rel, full);
                return;

            case "GET":
            case "HEAD":
                if (Directory.Exists(full)) { await PropFindAsync(ctx, share, rel, full); return; }
                if (!File.Exists(full)) { ctx.Response.StatusCode = 404; return; }
                ContentTypes.TryGetContentType(full, out var mime);
                ctx.Response.ContentType = mime ?? "application/octet-stream";
                ctx.Response.ContentLength = new FileInfo(full).Length;
                if (ctx.Request.Method == "GET")
                    await ctx.Response.SendFileAsync(full);
                return;

            case "PUT":
            {
                var dir = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
                var name = Path.GetFileName(rel);
                if (string.IsNullOrEmpty(name)) { ctx.Response.StatusCode = 400; return; }
                var existed = File.Exists(full);
                await share.SaveUploadAsync(dir, name, ctx.Request.Body, ctx.RequestAborted, overwrite: true);
                ctx.Response.StatusCode = existed ? 204 : 201;
                return;
            }

            case "MKCOL":
                if (Directory.Exists(full) || File.Exists(full)) { ctx.Response.StatusCode = 405; return; }
                share.CreateFolder(rel);
                ctx.Response.StatusCode = 201;
                return;

            case "DELETE":
                if (!Directory.Exists(full) && !File.Exists(full)) { ctx.Response.StatusCode = 404; return; }
                try { share.Delete(rel); ctx.Response.StatusCode = 204; }
                catch (UnauthorizedAccessException) { ctx.Response.StatusCode = 403; }
                return;

            case "MOVE":
            case "COPY":
            {
                var destRel = ParseDestination(ctx);
                if (destRel == null) { ctx.Response.StatusCode = 400; return; }
                try
                {
                    var destDir = Path.GetDirectoryName(destRel)?.Replace('\\', '/') ?? "";
                    var moved = share.CopyOrMove(rel, destDir, move: ctx.Request.Method == "MOVE");
                    // WebDAV expects the exact destination name
                    if (Path.GetFileName(moved) != Path.GetFileName(destRel))
                        share.Rename(moved, Path.GetFileName(destRel));
                    ctx.Response.StatusCode = 201;
                }
                catch (Exception) { ctx.Response.StatusCode = 409; }
                return;
            }

            default:
                ctx.Response.StatusCode = 405;
                return;
        }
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

    private static async Task PropFindAsync(HttpContext ctx, ShareService share, string rel, string full)
    {
        if (!Directory.Exists(full) && !File.Exists(full)) { ctx.Response.StatusCode = 404; return; }
        var depth = ctx.Request.Headers["Depth"].ToString();
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\">");

        AppendEntry(sb, rel, full);
        if (depth != "0" && Directory.Exists(full))
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(full))
                AppendEntry(sb, share.ToRelative(child), child);
        }
        sb.Append("</D:multistatus>");

        ctx.Response.StatusCode = 207;
        ctx.Response.ContentType = "application/xml; charset=utf-8";
        await ctx.Response.WriteAsync(sb.ToString(), ctx.RequestAborted);
    }

    private static void AppendEntry(StringBuilder sb, string rel, string full)
    {
        var isDir = Directory.Exists(full);
        var name = Path.GetFileName(full.TrimEnd('/', '\\'));
        if (string.IsNullOrEmpty(name)) name = "IonityDrive";
        var href = "/dav/" + string.Join('/', rel.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        if (isDir && !href.EndsWith('/')) href += "/";

        sb.Append("<D:response><D:href>").Append(XmlEscape(href)).Append("</D:href><D:propstat><D:prop>");
        sb.Append("<D:displayname>").Append(XmlEscape(name)).Append("</D:displayname>");
        if (isDir)
        {
            sb.Append("<D:resourcetype><D:collection/></D:resourcetype>");
            sb.Append("<D:getlastmodified>").Append(new DirectoryInfo(full).LastWriteTimeUtc.ToString("R")).Append("</D:getlastmodified>");
        }
        else
        {
            var fi = new FileInfo(full);
            ContentTypes.TryGetContentType(full, out var mime);
            sb.Append("<D:resourcetype/>");
            sb.Append("<D:getcontentlength>").Append(fi.Length).Append("</D:getcontentlength>");
            sb.Append("<D:getcontenttype>").Append(XmlEscape(mime ?? "application/octet-stream")).Append("</D:getcontenttype>");
            sb.Append("<D:getlastmodified>").Append(fi.LastWriteTimeUtc.ToString("R")).Append("</D:getlastmodified>");
        }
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
