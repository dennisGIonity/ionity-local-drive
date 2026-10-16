using System.Net;
using System.Text;
using IonityLocalDrive.Services;

namespace IonityLocalDrive.Api;

/// <summary>
/// Gate^Flame fleet dashboard — a thin streaming reverse-proxy BRIDGE, not a
/// second implementation.
///
///   /gateflame            -> 308 to /gateflame/ (the page uses relative URLs)
///   /gateflame/{**rest}   -> {GateFlameFleetUrl}/{rest}   (all methods)
///
/// The fleet itself is the Python service in the Gate^Flame repo (fleet/app.py,
/// default http://127.0.0.1:8091). It owns its own auth (login page + session
/// cookie, HTTP Basic for scripts, per-node bearer tokens), its own rate
/// limiting and its own security headers. This bridge only:
///   · forwards X-Forwarded-For / -Proto / -Host / -Prefix (client-supplied
///     X-Forwarded-* are dropped, so they cannot be spoofed through here);
///   · streams request and response bodies (no buffering);
///   · strips hop-by-hop headers;
///   · lets the fleet's security headers replace this app's global ones;
///   · answers 502 with a plain explanation when the fleet is not running.
///
/// /gateflame is outside /api and /dav, so this app's PIN/pairing gate does not
/// apply (by design — different product, different auth), and Program.cs
/// exempts it from the intrusion guard's miss counting (the fleet rate-limits
/// its own logins; a node or an expired session must not get the LAN banned).
/// </summary>
public static class GateFlameFleetApi
{
    public const string Prefix = "/gateflame";
    private const string ClientName = "gateflame-fleet";

    private static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authenticate", "Proxy-Authorization",
        "TE", "Trailer", "Transfer-Encoding", "Upgrade", "Host", "Expect",
    };

    // Set globally by Program.cs before the endpoint runs; the fleet sends its
    // own (stricter CSP, same-origin CORP), so ours are removed for proxied responses.
    private static readonly string[] AppSecurityHeaders =
    [
        "Content-Security-Policy", "X-Frame-Options", "Referrer-Policy", "Permissions-Policy",
        "X-Permitted-Cross-Domain-Policies", "Cross-Origin-Opener-Policy", "Cross-Origin-Resource-Policy",
        "X-Content-Type-Options", "Cache-Control",
    ];

    public static bool IsFleetPath(PathString path) => path.StartsWithSegments(Prefix);

    public static IServiceCollection AddGateFlameFleetBridge(this IServiceCollection services)
    {
        services.AddHttpClient(ClientName, c => c.Timeout = TimeSpan.FromSeconds(120))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,          // the fleet's 303s go to the browser as-is
                UseCookies = false,                 // cookies pass through as headers, never pooled
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(3),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            });
        return services;
    }

    public static void MapGateFlameFleetApi(this WebApplication app)
    {
        // Both patterns go to one handler: endpoint routing treats "/gateflame"
        // and "/gateflame/" as the same route, so a separate redirect endpoint
        // would also catch "/gateflame/" and redirect it to itself forever.
        app.Map(Prefix, Proxy);
        app.Map(Prefix + "/{**rest}", Proxy);
    }

    private static async Task Proxy(HttpContext ctx, AppConfig cfg, IHttpClientFactory factory, ILoggerFactory logs)
    {
        if (string.Equals(ctx.Request.Path.Value, Prefix, StringComparison.OrdinalIgnoreCase))
        {
            // No trailing slash: the page's relative URLs would resolve against "/".
            ctx.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
            ctx.Response.Headers.Location = Prefix + "/" + ctx.Request.QueryString.ToUriComponent();
            return;
        }
        var baseUrl = (string.IsNullOrWhiteSpace(cfg.GateFlameFleetUrl) ? "http://127.0.0.1:8091" : cfg.GateFlameFleetUrl)
            .TrimEnd('/');
        // Re-escaped path, prefix removed: /gateflame/api/v1/nodes -> /api/v1/nodes
        var rest = ctx.Request.Path.ToUriComponent()[Prefix.Length..];
        if (rest.Length == 0) rest = "/";
        var target = new Uri(baseUrl + rest + ctx.Request.QueryString.ToUriComponent());

        using var req = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), target);
        var hasBody = ctx.Request.ContentLength > 0 ||
                      ctx.Request.Headers.ContainsKey("Transfer-Encoding");
        if (hasBody) req.Content = new StreamContent(ctx.Request.Body);

        foreach (var (key, value) in ctx.Request.Headers)
        {
            if (HopByHop.Contains(key) || key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!req.Headers.TryAddWithoutValidation(key, (IEnumerable<string?>)value))
                req.Content?.Headers.TryAddWithoutValidation(key, (IEnumerable<string?>)value);
        }
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote is { IsIPv4MappedToIPv6: true }) remote = remote.MapToIPv4();
        req.Headers.TryAddWithoutValidation("X-Forwarded-For", remote?.ToString() ?? "unknown");
        req.Headers.TryAddWithoutValidation("X-Forwarded-Proto", ctx.Request.Scheme);
        req.Headers.TryAddWithoutValidation("X-Forwarded-Host", ctx.Request.Host.Value ?? "");
        req.Headers.TryAddWithoutValidation("X-Forwarded-Prefix", Prefix);

        HttpResponseMessage resp;
        try
        {
            resp = await factory.CreateClient(ClientName)
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
        }
        catch (Exception ex) when ((ex is HttpRequestException || ex is TaskCanceledException) &&
                                   !ctx.RequestAborted.IsCancellationRequested)
        {
            logs.CreateLogger("GateFlame").LogWarning("Fleet dashboard not reachable at {Url}: {Msg}", baseUrl, ex.Message);
            await WriteBadGateway(ctx, baseUrl);
            return;
        }

        using (resp)
        {
            ctx.Response.StatusCode = (int)resp.StatusCode;
            foreach (var name in AppSecurityHeaders) ctx.Response.Headers.Remove(name);
            foreach (var (key, values) in resp.Headers)
                if (!HopByHop.Contains(key)) ctx.Response.Headers[key] = values.ToArray();
            foreach (var (key, values) in resp.Content.Headers)
                if (!HopByHop.Contains(key)) ctx.Response.Headers[key] = values.ToArray();
            if (!ctx.Response.Headers.ContainsKey("Cache-Control")) ctx.Response.Headers.CacheControl = "no-store";

            await using var body = await resp.Content.ReadAsStreamAsync(ctx.RequestAborted);
            await body.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
        }
    }

    private static Task WriteBadGateway(HttpContext ctx, string baseUrl)
    {
        ctx.Response.StatusCode = StatusCodes.Status502BadGateway;
        ctx.Response.Headers.CacheControl = "no-store";
        var wantsHtml = ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);
        if (!wantsHtml)
        {
            return ctx.Response.WriteAsJsonAsync(new
            {
                error = "The Gate^Flame fleet dashboard is not running on this server.",
                fleet = baseUrl,
                fix = "Start it with tools\\START-IONITY-SERVER.cmd in the Gate^Flame repo.",
            });
        }
        ctx.Response.ContentType = "text/html; charset=utf-8";
        var html = new StringBuilder()
            .Append("<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content=\"width=device-width,initial-scale=1\">")
            .Append("<title>Fleet dashboard not running</title><style>body{margin:0;min-height:100vh;display:grid;place-items:center;")
            .Append("background:#0b0d12;color:#e7ebf2;font:15px/1.6 Inter,Segoe UI,system-ui,sans-serif}main{max-width:520px;padding:28px;")
            .Append("border:1px solid #242b38;border-radius:18px;background:#151922}h1{font-size:19px;margin:0 0 8px}p{color:#8b93a4;margin:0 0 10px}")
            .Append("code{color:#00d2ff}</style><main><h1>The Gate^Flame fleet dashboard is not running</h1>")
            .Append("<p>This Ionity server reached nothing at <code>").Append(WebUtility.HtmlEncode(baseUrl)).Append("</code>. ")
            .Append("That means the fleet service is stopped — not that any box is offline.</p>")
            .Append("<p>Start it on this machine with <code>tools\\START-IONITY-SERVER.cmd</code> (Gate^Flame repo), then reload.</p></main></html>")
            .ToString();
        return ctx.Response.WriteAsync(html);
    }
}
