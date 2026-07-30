using IonityLocalDrive.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace IonityLocalDrive.Api;

public static class FileApi
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static void MapFileApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/fs");

        g.MapGet("/list", (ShareService share, string? path) =>
        {
            try { return Results.Ok(new { path = path ?? "", entries = share.List(path).ToList() }); }
            catch (DirectoryNotFoundException) { return Results.NotFound(new { error = "Folder not found" }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/download", (ShareService share, string path, bool? inline) =>
        {
            string full;
            try { full = share.Resolve(path); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            if (!File.Exists(full)) return Results.NotFound();
            ContentTypes.TryGetContentType(full, out var ct);
            ct ??= "application/octet-stream";
            return Results.File(full, ct, inline == true ? null : Path.GetFileName(full), enableRangeProcessing: true);
        });

        g.MapGet("/zip", (ShareService share, HttpContext ctx, string path) =>
        {
            string full;
            try { full = share.Resolve(path); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            if (!File.Exists(full) && !Directory.Exists(full)) return Results.NotFound();
            // ZipArchive writes synchronously — allow it for this streaming response
            var syncIo = ctx.Features.Get<IHttpBodyControlFeature>();
            if (syncIo != null) syncIo.AllowSynchronousIO = true;
            var name = (Path.GetFileName(full.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : "IonityDrive") + ".zip";
            return Results.Stream(stream => { share.ZipTo(path, stream); return Task.CompletedTask; },
                "application/zip", name);
        });

        g.MapPost("/upload", async (ShareService share, HttpRequest req, string? path, bool? overwrite, CancellationToken ct) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data expected" });
            var form = await req.ReadFormAsync(ct);
            var saved = new List<string>();
            foreach (var file in form.Files)
            {
                await using var stream = file.OpenReadStream();
                saved.Add(await share.SaveUploadAsync(path, file.FileName, stream, ct, overwrite == true));
            }
            return Results.Ok(new { saved });
        }).DisableAntiforgery();

        g.MapPost("/mkdir", ([FromBody] PathBody body, ShareService share) =>
            Guard(() => { share.CreateFolder(body.Path); return Results.Ok(); }));

        g.MapPost("/rename", ([FromBody] RenameBody body, ShareService share) =>
            Guard(() => { share.Rename(body.Path, body.NewName); return Results.Ok(); }));

        g.MapPost("/delete", ([FromBody] PathsBody body, ShareService share) =>
            Guard(() =>
            {
                foreach (var p in body.Paths) share.Delete(p);
                return Results.Ok();
            }));

        g.MapPost("/copy", ([FromBody] TransferBody body, ShareService share) =>
            Guard(() => Results.Ok(new { results = body.Paths.Select(p => share.CopyOrMove(p, body.Dest, move: false)).ToList() })));

        g.MapPost("/move", ([FromBody] TransferBody body, ShareService share) =>
            Guard(() => Results.Ok(new { results = body.Paths.Select(p => share.CopyOrMove(p, body.Dest, move: true)).ToList() })));

        g.MapPost("/write-text", async ([FromBody] WriteBody body, ShareService share, CancellationToken ct) =>
        {
            try { await share.WriteTextAsync(body.Path, body.Content, ct); return Results.Ok(); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/text", (ShareService share, string path) =>
        {
            try
            {
                var full = share.Resolve(path);
                if (!File.Exists(full)) return Results.NotFound();
                if (new FileInfo(full).Length > 8 * 1024 * 1024) return Results.BadRequest(new { error = "File too large for preview" });
                return Results.Text(File.ReadAllText(full));
            }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        g.MapGet("/search", (SearchService search, string q, string? path, bool? content) =>
        {
            try { return Results.Ok(new { hits = search.Search(q, path, content ?? true) }); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        });
    }

    private static IResult Guard(Func<IResult> action)
    {
        try { return action(); }
        catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (FileNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
        catch (DirectoryNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
    }

    public record PathBody(string Path);
    public record PathsBody(List<string> Paths);
    public record RenameBody(string Path, string NewName);
    public record TransferBody(List<string> Paths, string Dest);
    public record WriteBody(string Path, string Content);
}
