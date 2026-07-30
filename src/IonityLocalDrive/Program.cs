using System.Net;
using System.Net.Sockets;
using IonityLocalDrive.Api;
using IonityLocalDrive.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.FileProviders;

var cfg = AppConfig.Load();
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
builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });

builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = cfg.MaxUploadBytes;
    k.Listen(IPAddress.Any, httpPort);
    k.Listen(IPAddress.Any, httpsPort, lo =>
    {
        lo.Protocols = HttpProtocols.Http1AndHttp2;
        lo.UseHttps(cert);
    });
});

builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = cfg.MaxUploadBytes;
    o.ValueLengthLimit = int.MaxValue;
});

builder.Services.AddSingleton(cfg);
builder.Services.AddSingleton<EventBus>();
builder.Services.AddSingleton<ReplicaService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReplicaService>());
builder.Services.AddSingleton<ShareService>();
builder.Services.AddSingleton<SearchService>();
builder.Services.AddSingleton<PasteZoneService>();
builder.Services.AddSingleton<AiService>();
builder.Services.AddHostedService<MdnsService>();
builder.Services.AddHttpClient();
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);

var app = builder.Build();

app.UseResponseCompression();

// Web UI is embedded in the executable (single portable file)
var embedded = new ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot");
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = embedded });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = embedded,
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name is "sw.js" or "index.html")
            ctx.Context.Response.Headers.CacheControl = "no-cache";
        else
            ctx.Context.Response.Headers.CacheControl = "public,max-age=86400";
    }
});

app.MapFileApi();
app.MapPasteApi();
app.MapAiApi();
app.MapSystemApi();
app.MapSyncApi();
app.MapDav();

PrintBanner(cfg, httpsPort, httpPort);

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

static void PrintBanner(AppConfig cfg, int httpsPort, int httpPort)
{
    var ips = CertificateService.GetLanIps();
    string HttpsUrl(string host) => httpsPort == 443 ? $"https://{host}" : $"https://{host}:{httpsPort}";
    string HttpUrl(string host) => httpPort == 80 ? $"http://{host}" : $"http://{host}:{httpPort}";

    Console.WriteLine();
    Console.WriteLine("  ██╗ ██████╗ ███╗   ██╗██╗████████╗██╗   ██╗");
    Console.WriteLine("  ██║██╔═══██╗████╗  ██║██║╚══██╔══╝╚██╗ ██╔╝");
    Console.WriteLine("  ██║██║   ██║██╔██╗ ██║██║   ██║    ╚████╔╝ ");
    Console.WriteLine("  ██║██║   ██║██║╚██╗██║██║   ██║     ╚██╔╝  ");
    Console.WriteLine("  ██║╚██████╔╝██║ ╚████║██║   ██║      ██║   ");
    Console.WriteLine("  ╚═╝ ╚═════╝ ╚═╝  ╚═══╝╚═╝   ╚═╝      ╚═╝   ");
    Console.WriteLine("  LOCAL DRIVE — your Wi-Fi share, PasteZone & AI file hub");
    Console.WriteLine();
    Console.WriteLine($"  Friendly address : {HttpsUrl(cfg.Domain)}   (after hosts setup — see Setup tab)");
    Console.WriteLine($"  mDNS address     : {HttpsUrl(cfg.MdnsName + ".local")}");
    foreach (var ip in ips)
        Console.WriteLine($"  Direct           : {HttpsUrl(ip.ToString())}  |  {HttpUrl(ip.ToString())}");
    Console.WriteLine($"  Storage root     : {cfg.StorageRoot}");
    Console.WriteLine($"  Replica          : {(string.IsNullOrWhiteSpace(cfg.ReplicaRoot) ? "off (set ReplicaRoot in ionity.config.json)" : cfg.ReplicaRoot)}");
    Console.WriteLine($"  AI endpoint      : {(string.IsNullOrWhiteSpace(cfg.AiEndpoint) ? "offline features only (set AiEndpoint for Ask-AI)" : cfg.AiEndpoint)}");
    Console.WriteLine();
    Console.WriteLine("  Open the address on any phone/laptop on the same Wi-Fi. Install as app from the browser menu.");
    Console.WriteLine();
}
