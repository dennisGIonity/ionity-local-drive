using System.Text;
using IonityLocalDrive.Services;

namespace IonityLocalDrive.Api;

public static class SystemApi
{
    public static void MapSystemApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/system");

        g.MapGet("/info", (AppConfig cfg, ShareService share, ReplicaService replica) =>
        {
            var (files, folders, bytes) = share.Stats();
            var drive = SafeDriveInfo(cfg.StorageRoot);
            return Results.Ok(new
            {
                name = "Ionity Local Drive",
                version = typeof(SystemApi).Assembly.GetName().Version?.ToString(3),
                domain = cfg.Domain,
                mdns = cfg.MdnsName + ".local",
                host = Environment.MachineName,
                ips = CertificateService.GetLanIps().Select(ip => ip.ToString()),
                httpsPort = ActualPorts.Https,
                storageRoot = cfg.StorageRoot,
                replica = replica.Enabled ? cfg.ReplicaRoot : null,
                files, folders, bytes,
                freeBytes = drive?.AvailableFreeSpace,
                totalDriveBytes = drive?.TotalSize
            });
        });

        // Live updates for all connected devices
        g.MapGet("/events", async (EventBus bus, HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            var (id, reader) = bus.Subscribe();
            try
            {
                await ctx.Response.WriteAsync(": connected\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);
                await foreach (var msg in reader.ReadAllAsync(ct))
                {
                    await ctx.Response.WriteAsync($"data: {msg}\n\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            finally { bus.Unsubscribe(id); }
        });

        // Downloadable root CA so devices can trust https://ionity.local.home
        g.MapGet("/ca.crt", (AppConfig cfg) =>
            File.Exists(cfg.CaCertPath)
                ? Results.File(cfg.CaCertPath, "application/x-x509-ca-cert", "ionity-root-ca.crt")
                : Results.NotFound());

        // Ready-made hosts-file helper scripts pointing at this server's LAN IP
        g.MapGet("/setup/windows", (AppConfig cfg) =>
        {
            var ip = CertificateService.GetLanIps().FirstOrDefault()?.ToString() ?? "127.0.0.1";
            var sb = new StringBuilder()
                .AppendLine("# Run in an elevated PowerShell to map " + cfg.Domain)
                .AppendLine("$entry = '" + ip + " " + cfg.Domain + "'")
                .AppendLine(@"$hosts = ""$env:SystemRoot\System32\drivers\etc\hosts""")
                .AppendLine(@"if (-not (Select-String -Path $hosts -Pattern ([regex]::Escape('" + cfg.Domain + @"')) -Quiet)) { Add-Content -Path $hosts -Value $entry }")
                .AppendLine("# Trust the Ionity root CA (downloads from this server)")
                .AppendLine("Invoke-WebRequest -Uri 'http://" + ip + ":" + ActualPorts.Http + "/api/system/ca.crt' -OutFile \"$env:TEMP\\ionity-root-ca.crt\"")
                .AppendLine("Import-Certificate -FilePath \"$env:TEMP\\ionity-root-ca.crt\" -CertStoreLocation Cert:\\LocalMachine\\Root");
            return Results.Text(sb.ToString(), "text/plain");
        });

        g.MapGet("/setup/linux", (AppConfig cfg) =>
        {
            var ip = CertificateService.GetLanIps().FirstOrDefault()?.ToString() ?? "127.0.0.1";
            var sb = new StringBuilder()
                .AppendLine("#!/usr/bin/env bash")
                .AppendLine("# Run with sudo to map " + cfg.Domain + " and trust the Ionity CA")
                .AppendLine("grep -q '" + cfg.Domain + "' /etc/hosts || echo '" + ip + " " + cfg.Domain + "' >> /etc/hosts")
                .AppendLine("curl -s http://" + ip + ":" + ActualPorts.Http + "/api/system/ca.crt -o /usr/local/share/ca-certificates/ionity-root-ca.crt")
                .AppendLine("update-ca-certificates 2>/dev/null || (cp /usr/local/share/ca-certificates/ionity-root-ca.crt /etc/pki/ca-trust/source/anchors/ && update-ca-trust)");
            return Results.Text(sb.ToString(), "text/plain");
        });
    }

    private static DriveInfo? SafeDriveInfo(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!); }
        catch { return null; }
    }
}

/// <summary>Ports the server actually bound to (443/80 preferred, fallbacks otherwise).</summary>
public static class ActualPorts
{
    public static int Https { get; set; }
    public static int Http { get; set; }
}
