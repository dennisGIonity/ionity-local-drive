using IonityLocalDrive.Services;

namespace IonityLocalDrive.Api;

/// <summary>
/// SSH-style Wi-Fi pairing endpoints — connect with a scannable, cycling code
/// instead of certificates.
///
///   GET    /api/pair/status       is this device paired? is pairing required?
///   GET    /api/pair/challenge    single-use nonce for the HMAC proof
///   POST   /api/pair/complete     { nonce, proof, name } → device token cookie
///   GET    /api/pair/code         current code + seconds left (paired/local only)
///   GET    /api/pair/devices      authorized device list   (paired only)
///   DELETE /api/pair/devices/{id} revoke a device          (paired only)
/// </summary>
public static class PairApi
{
    public static void MapPairApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/pair");

        g.MapGet("/status", (HttpContext ctx, PairingService pairing, AppConfig cfg) =>
        {
            var local = System.Net.IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress ?? System.Net.IPAddress.None);
            return Results.Json(new
            {
                required = cfg.RequirePairing,
                paired = !cfg.RequirePairing || local || pairing.IsAuthorized(ctx)
            });
        });

        g.MapGet("/challenge", (PairingService pairing) =>
            Results.Json(new { nonce = pairing.IssueNonce() }));

        g.MapPost("/complete", async (HttpContext ctx, PairingService pairing, IntrusionGuardService guard) =>
        {
            var body = await ctx.Request.ReadFromJsonAsync<PairRequest>();
            if (body is null || string.IsNullOrWhiteSpace(body.Nonce) || string.IsNullOrWhiteSpace(body.Proof))
                return Results.BadRequest(new { error = "nonce and proof are required." });
            try
            {
                var device = pairing.CompletePairing(
                    body.Nonce, body.Proof, body.Name ?? "Device",
                    ctx.Connection.RemoteIpAddress?.ToString());
                guard.RegisterSuccess(ctx.Connection.RemoteIpAddress);
                ctx.Response.Cookies.Append(PairingService.CookieName, device.PlainToken!, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    MaxAge = TimeSpan.FromDays(365),
                    Path = "/"
                });
                return Results.Json(new { ok = true, id = device.Id, name = device.Name, token = device.PlainToken });
            }
            catch (UnauthorizedAccessException e)
            {
                await IntrusionGuardService.TimingNoise();
                guard.RegisterMiss(ctx.Connection.RemoteIpAddress, "pairing code miss");
                return Results.Json(new { error = e.Message }, statusCode: 401);
            }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 429); }
        });

        // Host-screen data: only already-paired devices (or the host itself) may read the code.
        g.MapGet("/code", (HttpContext ctx, PairingService pairing, AppConfig cfg) =>
        {
            var local = System.Net.IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress ?? System.Net.IPAddress.None);
            if (cfg.RequirePairing && !local && !pairing.IsAuthorized(ctx))
                return Results.Json(new { error = "Pair this device first." }, statusCode: 401);
            var (code, secondsLeft) = pairing.CurrentCode();
            return Results.Json(new { code, secondsLeft });
        });

        g.MapGet("/devices", (HttpContext ctx, PairingService pairing, AppConfig cfg) =>
        {
            if (cfg.RequirePairing && !pairing.IsAuthorized(ctx))
                return Results.Json(new { error = "Pair this device first." }, statusCode: 401);
            return Results.Json(pairing.ListDevices());
        });

        g.MapDelete("/devices/{id}", (string id, HttpContext ctx, PairingService pairing, AppConfig cfg) =>
        {
            if (cfg.RequirePairing && !pairing.IsAuthorized(ctx))
                return Results.Json(new { error = "Pair this device first." }, statusCode: 401);
            return pairing.Revoke(id)
                ? Results.Json(new { ok = true })
                : Results.NotFound(new { error = "Unknown device." });
        });
    }

    private sealed record PairRequest(string? Nonce, string? Proof, string? Name);
}
