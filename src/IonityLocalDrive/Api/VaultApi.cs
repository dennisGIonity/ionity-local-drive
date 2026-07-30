using IonityLocalDrive.Services;
using System.Security.Cryptography;

namespace IonityLocalDrive.Api;

public static class VaultApi
{
    public static void MapVaultApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/vault");

        g.MapGet("/status", (VaultService vault) =>
            Results.Ok(new { configured = vault.Configured, unlocked = vault.Unlocked }));

        g.MapPost("/configure", (PassphraseBody body, VaultService vault) =>
        {
            try { vault.Configure(body.Passphrase); return Results.Ok(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });

        g.MapPost("/unlock", (PassphraseBody body, VaultService vault) =>
            vault.Unlock(body.Passphrase)
                ? Results.Ok()
                : Results.Json(new { error = "Incorrect vault passphrase." }, statusCode: 401));

        g.MapPost("/lock", (VaultService vault) => { vault.Lock(); return Results.Ok(); });

        g.MapGet("/list", (VaultService vault) =>
        {
            try { return Results.Ok(new { entries = vault.List() }); }
            catch (UnauthorizedAccessException ex) { return Results.Json(new { error = ex.Message }, statusCode: 423); }
        });

        g.MapPost("/upload", async (HttpRequest request, VaultService vault, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data expected" });
            try
            {
                var form = await request.ReadFormAsync(ct);
                foreach (var file in form.Files)
                {
                    await using var stream = file.OpenReadStream();
                    await vault.SaveAsync(file.FileName, stream, ct);
                }
                return Results.Ok();
            }
            catch (UnauthorizedAccessException ex) { return Results.Json(new { error = ex.Message }, statusCode: 423); }
        }).DisableAntiforgery();

        g.MapGet("/download", async (string name, VaultService vault, HttpContext context, CancellationToken ct) =>
        {
            try
            {
                var temp = await vault.DecryptToTempAsync(name, ct);
                context.Response.OnCompleted(() =>
                {
                    try { File.Delete(temp); } catch { }
                    return Task.CompletedTask;
                });
                return Results.File(temp, "application/octet-stream", ShareService.SanitizeName(name));
            }
            catch (UnauthorizedAccessException ex) { return Results.Json(new { error = ex.Message }, statusCode: 423); }
            catch (FileNotFoundException) { return Results.NotFound(); }
            catch (CryptographicException) { return Results.BadRequest(new { error = "Encrypted file authentication failed." }); }
        });

        g.MapDelete("/{name}", (string name, VaultService vault) =>
        {
            try { vault.Delete(name); return Results.Ok(); }
            catch (UnauthorizedAccessException ex) { return Results.Json(new { error = ex.Message }, statusCode: 423); }
        });
    }

    public sealed record PassphraseBody(string Passphrase);
}
