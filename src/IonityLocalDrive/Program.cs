using System.Net;
using System.Net.Sockets;
using IonityLocalDrive.Api;
using IonityLocalDrive.Services;
using IonityLocalDrive.Services.Storage;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.FileProviders;

var cfg = AppConfig.Load();

// One-time Google Drive sign-in:  IonityLocalDrive --google-login
if (args.Any(a => a.Equals("--google-login", StringComparison.OrdinalIgnoreCase)))
{
    var ok = await GoogleAuth.RunLoginAsync(cfg, Console.Out, CancellationToken.None);
    Environment.Exit(ok ? 0 : 1);
}

// Launched as an ionity:// deep-link handler (clicking ionity://Shared/Photos anywhere)?
var deepLink = args.FirstOrDefault(a =>
    a.StartsWith("ionity://", StringComparison.OrdinalIgnoreCase) ||
    a.StartsWith("web+ionity://", StringComparison.OrdinalIgnoreCase));
if (deepLink is not null)
{
    var runningPort = new[] { cfg.HttpPort, cfg.HttpFallbackPort, 9080 }
        .FirstOrDefault(p => ProtocolService.IsHostRunning(p).GetAwaiter().GetResult(), 0);
    if (runningPort != 0)
    {
        // A host is already serving — just open the folder and exit.
        ProtocolService.OpenInBrowser(ProtocolService.ToLocalUrl(deepLink, runningPort));
        return;
    }
    // No host yet: fall through and start one, then open the link once listening.
}

// Single-instance guard: a second launch would land on a fallback port with its own
// storage view — devices would see stale/missing files. Hand off to the running host.
if (deepLink is null && Environment.GetEnvironmentVariable("IONITY_ALLOW_MULTIPLE") != "1")
{
    var existingPort = new[] { cfg.HttpPort, cfg.HttpFallbackPort, 9080 }
        .FirstOrDefault(p => ProtocolService.IsHostRunning(p).GetAwaiter().GetResult(), 0);
    if (existingPort != 0)
    {
        Console.WriteLine("Ionity Local Drive is already running on this machine — opening it instead.");
        Console.WriteLine("(Set IONITY_ALLOW_MULTIPLE=1 to intentionally run a second instance.)");
        ProtocolService.OpenInBrowser(ProtocolService.ToLocalUrl("ionity://", existingPort));
        return;
    }
}

var storage = await CreateStorageAsync(cfg);
if (storage is null) { Environment.ExitCode = 2; return; }

var cert = CertificateService.GetOrCreate(cfg, out var caPath);

var httpsPort = FirstFreePort(cfg.HttpsPort, cfg.HttpsFallbackPort, 9443);
var httpPort = FirstFreePort(cfg.HttpPort, cfg.HttpFallbackPort, 9080);
ActualPorts.Https = httpsPort;
ActualPorts.Http = httpPort;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Logging.ClearProviders();
if (Console.IsOutputRedirected) // plain logs for services/CI; interactive hosts use the dashboard
    builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
var logBuffer = new LogBufferService();
builder.Logging.AddProvider(logBuffer);

builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = cfg.MaxUploadBytes;
    k.Listen(IPAddress.Any, httpPort);
    k.Listen(IPAddress.Any, httpsPort, lo =>
    {
        lo.Protocols = HttpProtocols.Http1AndHttp2;
        // Selector re-reads on every handshake — renewed certificates apply instantly.
        lo.UseHttps(h => h.ServerCertificateSelector = (_, _) => CertificateService.Current ?? cert);
    });
});

builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = cfg.MaxUploadBytes;
    o.ValueLengthLimit = int.MaxValue;
});

builder.Services.AddSingleton(cfg);
builder.Services.AddSingleton(logBuffer);
builder.Services.AddSingleton<EventBus>();
builder.Services.AddSingleton(storage);
builder.Services.AddHostedService<DriveWatchService>();
builder.Services.AddSingleton<ReplicaService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReplicaService>());
builder.Services.AddSingleton<ShareService>();
builder.Services.AddSingleton<SearchService>();
builder.Services.AddSingleton<PasteZoneService>();
builder.Services.AddSingleton<AiService>();
builder.Services.AddSingleton<SecurityService>();
builder.Services.AddSingleton<IntrusionGuardService>();
builder.Services.AddSingleton<CertificateMonitorService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CertificateMonitorService>());
builder.Services.AddSingleton<PairingService>();
builder.Services.AddHostedService<TrayIconService>();
builder.Services.AddHostedService<ConsoleDashboardService>();
builder.Services.AddSingleton<VaultService>();
builder.Services.AddGateFlameFleetBridge();
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());
builder.Services.AddHostedService<MdnsService>();
builder.Services.AddHttpClient();
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);

var app = builder.Build();

app.UseResponseCompression();
// Intrusion guard — banned IPs get one uniform minimal answer, nothing else.
app.Use(async (ctx, next) =>
{
    var guard = ctx.RequestServices.GetRequiredService<IntrusionGuardService>();
    if (guard.IsBanned(ctx.Connection.RemoteIpAddress))
    {
        await IntrusionGuardService.TimingNoise();
        ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        ctx.Response.Headers.RetryAfter = "900";
        await ctx.Response.WriteAsync("Too many requests.");
        return;
    }
    await next();
    // Count API/dav security misses so scanners and brute-forcers get banned.
    // /gateflame is exempt: the fleet dashboard rate-limits its own logins, and
    // a box posting with a stale token must not get a whole LAN address banned.
    if (GateFlameFleetApi.IsFleetPath(ctx.Request.Path)) return;
    if (ctx.Response.StatusCode is 401 or 403 ||
        (ctx.Response.StatusCode == 404 &&
         (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/dav"))))
        guard.RegisterMiss(ctx.Connection.RemoteIpAddress, $"{ctx.Response.StatusCode} {ctx.Request.Method} {ctx.Request.Path}");
});
app.Use(async (ctx, next) =>
{
    var origin = ctx.Request.Headers.Origin.ToString().TrimEnd('/');
    var allowed = !string.IsNullOrWhiteSpace(origin) &&
                  cfg.AllowedPwaOrigins.Any(x =>
                      string.Equals(x.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase));
    if (allowed)
    {
        ctx.Response.Headers.AccessControlAllowOrigin = origin;
        ctx.Response.Headers.AccessControlAllowCredentials = "true";
        ctx.Response.Headers.AccessControlAllowMethods = "GET,POST,PUT,DELETE,OPTIONS";
        ctx.Response.Headers.AccessControlAllowHeaders = "Content-Type,Range,Authorization";
        ctx.Response.Headers.AccessControlExposeHeaders = "Content-Disposition,Content-Length,Content-Range";
        ctx.Response.Headers.Vary = "Origin";
        if (HttpMethods.IsOptions(ctx.Request.Method))
        {
            ctx.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }
    }
    await next();
});
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers.XFrameOptions = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
    ctx.Response.Headers["X-Permitted-Cross-Domain-Policies"] = "none";
    ctx.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
    ctx.Response.Headers["Cross-Origin-Resource-Policy"] = "cross-origin"; // LAN PWA needs assets cross-origin
    ctx.Response.Headers.Remove("Server");
    ctx.Response.Headers.ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; " +
        "style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; connect-src 'self'; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    if (ctx.Request.IsHttps)
        ctx.Response.Headers.StrictTransportSecurity = "max-age=31536000";
    await next();
});
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    var security = ctx.RequestServices.GetRequiredService<SecurityService>();
    var pairing = ctx.RequestServices.GetRequiredService<PairingService>();
    var publicPath =
        path.StartsWithSegments("/api/auth") ||
        path.StartsWithSegments("/api/pair") ||
        path == "/api/system/ca.crt" ||
        path == "/api/system/ca.mobileconfig" ||
        path == "/api/system/bootstrap" ||
        path == "/api/system/setup/windows" ||
        path == "/api/system/setup/linux" ||
        path == "/api/system/app/current" ||
        path.StartsWithSegments("/api/system/app") ||
        !path.StartsWithSegments("/api") && !path.StartsWithSegments("/dav");
    var isLocal = ctx.Connection.RemoteIpAddress is { } rip && IPAddress.IsLoopback(rip);
    var paired = !cfg.RequirePairing || isLocal || pairing.IsAuthorized(ctx);
    if (publicPath || (paired && security.IsAuthenticated(ctx)))
    {
        await next();
        return;
    }

    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
    await ctx.Response.WriteAsJsonAsync(paired
        ? new { error = "Connection PIN required.", reason = "pin" }
        : new { error = "Pair this device with the host code.", reason = "pair" });
});

// Web UI is embedded in the executable (single portable file)
var embedded = new ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot");
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = embedded });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = embedded,
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name is "sw.js" or "index.html" or "app.js" or "icons.js" or "style.css" or "manifest.webmanifest")
            ctx.Context.Response.Headers.CacheControl = "no-cache";
        else
            ctx.Context.Response.Headers.CacheControl = "public,max-age=86400";
    }
});

app.MapFileApi();
app.MapPasteApi();
app.MapAiApi();
app.MapSystemApi();
app.MapAuthApi();
app.MapPairApi();
app.MapVaultApi();
app.MapSyncApi();
app.MapDav();
app.MapGateFlameFleetApi();

PrintBanner(cfg, httpsPort, httpPort);
logBuffer.SetReport(BuildReport(cfg, httpsPort, httpPort));
ProtocolService.RegisterWindows(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Protocol"));
if (deepLink is not null)
    app.Lifetime.ApplicationStarted.Register(() =>
        ProtocolService.OpenInBrowser(ProtocolService.ToLocalUrl(deepLink, httpPort)));
var pairingSvc = app.Services.GetRequiredService<PairingService>();
// Interactive consoles get the fixed dashboard (report pinned top, logs scrolling,
// blue pairing line pinned bottom). Redirected consoles get one plain code line.
if (Console.IsOutputRedirected)
{
    var (code, _) = pairingSvc.CurrentCode();
    Console.WriteLine($"  PAIRING CODE     : {code[..3]} {code[3..]}   (cycles every 60 s — live code in the app's Logs panel)");
}
var firewallLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Firewall");
var firewallReady = FirewallService.EnsureWindowsRules(httpPort, httpsPort, firewallLogger);
if (!firewallReady)
    Console.WriteLine("  IMPORTANT: Run the Windows setup script as Administrator to allow phones through Firewall.");

app.Run();

static int FirstFreePort(params int[] candidates)
{
    foreach (var port in candidates)
    {
        try
        {
            var probe = new TcpListener(IPAddress.Any, port);
            probe.Start();
            probe.Stop();
            return port;
        }
        catch (SocketException) { /* occupied or not permitted — try next */ }
    }
    return candidates[^1];
}

// Picks the storage backend. In Google Drive mode, makes sure we are signed in and can reach
// the folder before the server starts, so problems show up here and not as empty folders.
static async Task<IStorageBackend?> CreateStorageAsync(AppConfig cfg)
{
    if (!cfg.UseGoogleDrive) return new LocalStorageBackend(cfg.StorageRoot);

    var http = new HttpClient(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.All
    });
    var auth = new GoogleAuth(cfg, new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
    if (!auth.HasCredentials)
    {
        Console.WriteLine();
        Console.WriteLine("  Storage is set to Google Drive, but this machine is not signed in yet.");
        var interactive = Environment.UserInteractive && !Console.IsInputRedirected;
        if (!interactive || !await GoogleAuth.RunLoginAsync(cfg, Console.Out, CancellationToken.None))
        {
            Console.WriteLine("  Run  IonityLocalDrive --google-login  on this machine, then start the drive again.");
            Console.WriteLine("  (To use a local folder instead, set \"StorageMode\": \"Local\" in ionity.config.json.)");
            return null;
        }
    }

    var drive = new GoogleDriveBackend(cfg, auth, http);
    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (name, canAdd) = await drive.VerifyAsync(cts.Token);
        Console.WriteLine($"  Google Drive     : \"{name}\" via {auth.Describe()}{(canAdd ? "" : "  (READ-ONLY — ask the owner for Editor access)")}");
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("sign-in", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("--google-login"))
    {
        Console.WriteLine("  " + ex.Message);
        return null;
    }
    catch (FileNotFoundException)
    {
        Console.WriteLine($"  Google Drive folder {cfg.GoogleDrive.FolderId} was not found for {auth.Describe()}.");
        Console.WriteLine("  Check GoogleDrive.FolderId in ionity.config.json and that the folder is shared with this account.");
        return null;
    }
    catch (Exception ex)
    {
        // No internet right now: start anyway; the drive comes alive once Google is reachable.
        Console.WriteLine($"  Google Drive not reachable yet ({ex.Message}). Starting anyway; retrying in the background.");
    }
    return drive;
}

static List<string> BuildReport(AppConfig cfg, int httpsPort, int httpPort)
{
    var ips = CertificateService.GetLanIps();
    var primary = CertificateService.GetPrimaryLanIp();
    string HttpsUrl(string host) => httpsPort == 443 ? $"https://{host}" : $"https://{host}:{httpsPort}";
    string HttpUrl(string host) => httpPort == 80 ? $"http://{host}" : $"http://{host}:{httpPort}";

    var report = new List<string>
    {
        $"Friendly address : {HttpsUrl(cfg.Domain)}   (after hosts setup — see Setup tab)",
        $"mDNS address     : {HttpsUrl(cfg.MdnsName + ".local")}"
    };
    if (primary != null)
        report.Add($"PHONE SETUP QR   : {HttpUrl(primary.ToString())}/api/system/bootstrap");
    report.AddRange(ips.Select(ip => $"Direct           : {HttpsUrl(ip.ToString())}  |  {HttpUrl(ip.ToString())}"));
    report.Add($"Gate^Flame fleet : {HttpsUrl(cfg.MdnsName + ".local")}/gateflame/   (bridge to {cfg.GateFlameFleetUrl})");
    if (cfg.UseGoogleDrive)
    {
        report.Add($"Storage          : Google Drive (live, no local copy)");
        report.Add($"Drive folder     : https://drive.google.com/drive/folders/{cfg.GoogleDrive.FolderId}");
    }
    else
    {
        report.Add($"Storage root     : {cfg.StorageRoot}");
        report.Add($"Replica          : {(string.IsNullOrWhiteSpace(cfg.ReplicaRoot) ? "off (set ReplicaRoot in ionity.config.json)" : cfg.ReplicaRoot)}");
    }
    report.Add($"AI endpoint      : {(string.IsNullOrWhiteSpace(cfg.AiEndpoint) ? "offline features only (set AiEndpoint for Ask-AI)" : cfg.AiEndpoint)}");
    report.Add($"Ports            : HTTP {httpPort} · HTTPS {httpsPort} · mDNS UDP 5353");
    report.Add("Ionity Global    : www.ionity.co.za");
    return report;
}

static void PrintBanner(AppConfig cfg, int httpsPort, int httpPort)
{
    Console.WriteLine();
    Console.WriteLine("  ██╗ ██████╗ ███╗   ██╗██╗████████╗██╗   ██╗");
    Console.WriteLine("  ██║██╔═══██╗████╗  ██║██║╚══██╔══╝╚██╗ ██╔╝");
    Console.WriteLine("  ██║██║   ██║██╔██╗ ██║██║   ██║    ╚████╔╝ ");
    Console.WriteLine("  ██║██║   ██║██║╚██╗██║██║   ██║     ╚██╔╝  ");
    Console.WriteLine("  ██║╚██████╔╝██║ ╚████║██║   ██║      ██║   ");
    Console.WriteLine("  ╚═╝ ╚═════╝ ╚═╝  ╚═══╝╚═╝   ╚═╝      ╚═╝   ");
    Console.WriteLine("  LOCAL DRIVE — your Wi-Fi share, PasteZone & AI file hub");
    Console.WriteLine();
    foreach (var line in BuildReport(cfg, httpsPort, httpPort))
        Console.WriteLine("  " + line);
    Console.WriteLine();
    Console.WriteLine("  Open the address on any phone/laptop on the same Wi-Fi. Install as app from the browser menu.");
    Console.WriteLine();
}
