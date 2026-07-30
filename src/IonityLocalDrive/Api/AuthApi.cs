using System.Net;
using IonityLocalDrive.Services;

namespace IonityLocalDrive.Api;

public static class AuthApi
{
    public static void MapAuthApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/auth");

        g.MapGet("/status", (SecurityService security, HttpContext context) =>
            Results.Ok(new
            {
                pinRequired = security.PinRequired,
                authenticated = security.IsAuthenticated(context),
                isHost = IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None)
            }));

        g.MapPost("/login", async (PinBody body, SecurityService security, IntrusionGuardService guard, HttpContext context) =>
        {
            try
            {
                var token = security.Login(body.Pin, context.Connection.RemoteIpAddress);
                guard.RegisterSuccess(context.Connection.RemoteIpAddress);
                context.Response.Cookies.Append(SecurityService.CookieName, token, CookieOptions(context));
                return Results.Ok();
            }
            catch (UnauthorizedAccessException ex)
            {
                await IntrusionGuardService.TimingNoise();
                guard.RegisterMiss(context.Connection.RemoteIpAddress, "PIN miss");
                return Results.Json(new { error = ex.Message }, statusCode: 401);
            }
            catch (InvalidOperationException ex) { return Results.Json(new { error = ex.Message }, statusCode: 429); }
        });

        g.MapPost("/pin", (PinBody body, SecurityService security, HttpContext context) =>
        {
            var isHost = IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None);
            if (security.PinRequired && !security.IsAuthenticated(context)) return Results.Unauthorized();
            if (!security.PinRequired && !isHost) return Results.Forbid();
            try
            {
                security.SetPin(body.Pin);
                var token = security.Login(body.Pin, context.Connection.RemoteIpAddress);
                context.Response.Cookies.Append(SecurityService.CookieName, token, CookieOptions(context));
                return Results.Ok();
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        g.MapDelete("/pin", (SecurityService security, HttpContext context) =>
        {
            if (!security.IsAuthenticated(context)) return Results.Unauthorized();
            security.RemovePin();
            context.Response.Cookies.Delete(SecurityService.CookieName);
            return Results.Ok();
        });

        g.MapPost("/logout", (SecurityService security, HttpContext context) =>
        {
            security.Logout(context);
            context.Response.Cookies.Delete(SecurityService.CookieName);
            return Results.Ok();
        });
    }

    private static CookieOptions CookieOptions(HttpContext context) => new()
    {
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = context.Request.Headers.ContainsKey("Origin") ? SameSiteMode.None : SameSiteMode.Strict,
        MaxAge = TimeSpan.FromHours(24),
        Path = "/"
    };

    public sealed record PinBody(string Pin);
}
