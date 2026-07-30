using IonityLocalDrive.Services;
using Microsoft.AspNetCore.Mvc;

namespace IonityLocalDrive.Api;

public static class PasteApi
{
    public static void MapPasteApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/paste");

        g.MapGet("/", (PasteZoneService paste) => Results.Ok(new { items = paste.All() }));

        g.MapPost("/text", ([FromBody] TextBody body, PasteZoneService paste, HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(body.Text)) return Results.BadRequest(new { error = "Empty text" });
            var device = string.IsNullOrWhiteSpace(body.Device) ? DeviceOf(ctx) : body.Device!;
            return Results.Ok(paste.AddText(body.Text, device));
        });

        g.MapPost("/file", async (HttpRequest req, PasteZoneService paste, HttpContext ctx, string? device, CancellationToken ct) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data expected" });
            var form = await req.ReadFormAsync(ct);
            var dev = string.IsNullOrWhiteSpace(device) ? DeviceOf(ctx) : device!;
            var items = new List<PasteItem>();
            foreach (var file in form.Files)
            {
                await using var stream = file.OpenReadStream();
                items.Add(await paste.AddFileAsync(file.FileName, stream, dev, ct));
            }
            return Results.Ok(new { items });
        }).DisableAntiforgery();

        g.MapDelete("/{id}", (string id, PasteZoneService paste) =>
            paste.Remove(id) ? Results.Ok() : Results.NotFound());
    }

    private static string DeviceOf(HttpContext ctx)
    {
        var ua = ctx.Request.Headers.UserAgent.ToString();
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        string kind = ua.Contains("Android") ? "Android" :
                      ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS" :
                      ua.Contains("Windows") ? "Windows" :
                      ua.Contains("Mac") ? "Mac" :
                      ua.Contains("Linux") ? "Linux" : "Device";
        return $"{kind} ({ip})";
    }

    public record TextBody(string Text, string? Device);
}
