using IonityLocalDrive.Services;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace IonityLocalDrive.Api;

/// <summary>Streams a stored file to the client with HTTP range support (video seeking, resumable
/// downloads) for both local files and the Google Drive backend.</summary>
public static class FileServing
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static string MimeFor(string name) =>
        ContentTypes.TryGetContentType(name, out var ct) ? ct : "application/octet-stream";

    public static async Task ServeAsync(HttpContext ctx, ShareService share, string path, bool inline, bool headOnly = false)
    {
        var ct = ctx.RequestAborted;
        var item = await share.StatAsync(path, ct);
        if (item == null || item.IsDir) { ctx.Response.StatusCode = 404; return; }
        var mime = MimeFor(item.Name);

        if (share.LocalPath(path) is { } local)
        {
            await Results.File(local, mime, inline ? null : item.Name, enableRangeProcessing: true).ExecuteAsync(ctx);
            return;
        }

        var res = ctx.Response;
        res.ContentType = mime;
        res.Headers.AcceptRanges = "bytes";
        res.Headers.LastModified = item.Modified.ToString("R");
        if (!inline)
        {
            var cd = new ContentDispositionHeaderValue("attachment");
            cd.SetHttpFileName(item.Name);
            res.Headers.ContentDisposition = cd.ToString();
        }

        var size = item.Size;
        long from = 0; long? to = null;
        if (size > 0 && TryParseRange(ctx.Request.Headers.Range.ToString(), size, out var a, out var b))
        {
            from = a; to = b;
            res.StatusCode = 206;
            res.Headers.ContentRange = $"bytes {a}-{b}/{size}";
            res.ContentLength = b - a + 1;
        }
        else if (size > 0) res.ContentLength = size;

        if (headOnly || HttpMethods.IsHead(ctx.Request.Method)) return;
        await using var stream = await share.OpenReadAsync(path, from, to, ct);
        await stream.CopyToAsync(res.Body, 1 << 16, ct);
    }

    private static bool TryParseRange(string header, long size, out long from, out long to)
    {
        from = 0; to = size - 1;
        if (!RangeHeaderValue.TryParse(header, out var range) || range.Unit != "bytes" || range.Ranges.Count != 1)
            return false;
        var r = range.Ranges.First();
        if (r.From is null && r.To is null) return false;
        if (r.From is null) { from = Math.Max(0, size - r.To!.Value); to = size - 1; }
        else { from = r.From.Value; to = Math.Min(r.To ?? size - 1, size - 1); }
        return from <= to && from < size;
    }
}
