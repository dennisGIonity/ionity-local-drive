using IonityLocalDrive.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace IonityLocalDrive.Api;

public static class FileApi
{
    public static void MapFileApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/fs");

        g.MapGet("/list", async (ShareService share, string? path, CancellationToken ct) =>
            await Guard(async () => Results.Ok(new { path = path ?? "", entries = await share.ListAsync(path, ct) })));

        g.MapGet("/download", async (ShareService share, HttpContext ctx, string path, bool? inline) =>
        {
            try { share.Resolve(path); }
            catch (UnauthorizedAccessException e) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = e.Message }); return; }
            await FileServing.ServeAsync(ctx, share, path, inline == true);
        });

        g.MapGet("/zip", async (ShareService share, HttpContext ctx, string path) =>
        {
            Services.Storage.StorageItem? item;
            try { item = await share.StatAsync(path, ctx.RequestAborted); }
            catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
            if (item == null) return Results.NotFound();
            // ZipArchive writes synchronously — allow it for this streaming response
            var syncIo = ctx.Features.Get<IHttpBodyControlFeature>();
            if (syncIo != null) syncIo.AllowSynchronousIO = true;
            var name = (item.Path.Length > 0 ? item.Name : "IonityDrive") + ".zip";
            return Results.Stream(stream => share.ZipToAsync(path, stream, ctx.RequestAborted), "application/zip", name);
        });

        g.MapPost("/upload", async (ShareService share, HttpRequest req, string? path, bool? overwrite, long? mtime, CancellationToken ct) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data expected" });
            var form = await req.ReadFormAsync(ct);
            DateTimeOffset? modified = mtime is > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(mtime.Value) : null;
            return await Guard(async () =>
            {
                var saved = new List<string>();
                foreach (var file in form.Files)
                {
                    await using var stream = file.OpenReadStream();
                    saved.Add(await share.SaveUploadAsync(path, file.FileName, stream, ct, overwrite == true, modified));
                }
                return Results.Ok(new { saved });
            });
        }).DisableAntiforgery();

        g.MapPost("/mkdir", async ([FromBody] PathBody body, ShareService share, CancellationToken ct) =>
            await Guard(async () => { await share.CreateFolderAsync(body.Path, ct); return Results.Ok(); }));

        g.MapPost("/rename", async ([FromBody] RenameBody body, ShareService share, CancellationToken ct) =>
            await Guard(async () => { await share.RenameAsync(body.Path, body.NewName, ct); return Results.Ok(); }));

        g.MapPost("/delete", async ([FromBody] PathsBody body, ShareService share, CancellationToken ct) =>
            await Guard(async () =>
            {
                foreach (var p in body.Paths) await share.DeleteAsync(p, ct);
                return Results.Ok();
            }));

        g.MapPost("/copy", async ([FromBody] TransferBody body, ShareService share, CancellationToken ct) =>
            await Guard(async () =>
            {
                var results = new List<string>();
                foreach (var p in body.Paths) results.Add(await share.CopyOrMoveAsync(p, body.Dest, move: false, ct));
                return Results.Ok(new { results });
            }));

        g.MapPost("/move", async ([FromBody] TransferBody body, ShareService share, CancellationToken ct) =>
            await Guard(async () =>
            {
                var results = new List<string>();
                foreach (var p in body.Paths) results.Add(await share.CopyOrMoveAsync(p, body.Dest, move: true, ct));
                return Results.Ok(new { results });
            }));

        g.MapPost("/write-text", async ([FromBody] WriteBody body, ShareService share, CancellationToken ct) =>
            await Guard(async () => { await share.WriteTextAsync(body.Path, body.Content, ct); return Results.Ok(); }));

        g.MapGet("/text", async (ShareService share, string path, CancellationToken ct) =>
            await Guard(async () =>
            {
                var text = await share.ReadTextAsync(path, 8 * 1024 * 1024, ct);
                return text == null ? Results.NotFound() : Results.Text(text);
            }));

        g.MapGet("/search", async (SearchService search, string q, string? path, bool? content, CancellationToken ct) =>
            await Guard(async () => Results.Ok(new { hits = await search.SearchAsync(q, path, content ?? true, ct: ct) })));
    }

    public static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (UnauthorizedAccessException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (FileNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
        catch (DirectoryNotFoundException e) { return Results.NotFound(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (InvalidDataException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (IOException e) { return Results.BadRequest(new { error = e.Message }); }
    }

    public record PathBody(string Path);
    public record PathsBody(List<string> Paths);
    public record RenameBody(string Path, string NewName);
    public record TransferBody(List<string> Paths, string Dest);
    public record WriteBody(string Path, string Content);
}
