using System.Text;
using System.Diagnostics;
using System.Net;
using IonityLocalDrive.Services;
using IonityLocalDrive.Services.Storage;

namespace IonityLocalDrive.Api;

public static class SystemApi
{
    public static void MapSystemApi(this WebApplication app)
    {
        var g = app.MapGroup("/api/system");

        g.MapGet("/info", async (AppConfig cfg, ShareService share, ReplicaService replica, HttpContext context, CancellationToken ct) =>
        {
            var (files, folders, bytes) = await share.StatsAsync(ct);
            var (total, free) = await share.Store.CapacityAsync(ct);
            return Results.Ok(new
            {
                name = "Ionity Local Drive",
                version = typeof(SystemApi).Assembly.GetName().Version?.ToString(3),
                domain = cfg.Domain,
                mdns = cfg.MdnsName + ".local",
                host = Environment.MachineName,
                primaryIp = CertificateService.GetPrimaryLanIp()?.ToString(),
                ips = CertificateService.GetLanIps().Select(ip => ip.ToString()),
                httpsPort = ActualPorts.Https,
                httpPort = ActualPorts.Http,
                storageRoot = share.Root,
                storageMode = share.Store.Mode,
                baseDir = cfg.BaseDir,
                isHost = IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None),
                replica = replica.Enabled ? cfg.ReplicaRoot : null,
                firewallReady = !OperatingSystem.IsWindows() || FirewallService.IsAdministrator(),
                files, folders, bytes,
                freeBytes = free,
                totalDriveBytes = total
            });
        });

        // Host report + live log tail for the PWA Logs panel (protected — paired devices only)
        g.MapGet("/logs", (LogBufferService logs, PairingService pairing, long? after) =>
        {
            var (lastId, items) = logs.Snapshot(after ?? 0);
            var (code, secondsLeft) = pairing.CurrentCode();
            return Results.Json(new { report = logs.Report, lastId, items, pairingCode = code, pairingSecondsLeft = secondsLeft });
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

        // Downloadable root CA so devices can trust https://ionity.wifi-drive
        g.MapGet("/ca.crt", (AppConfig cfg) =>
            File.Exists(cfg.CaCertPath)
                ? Results.File(cfg.CaCertPath, "application/x-x509-ca-cert", "ionity-root-ca.crt")
                : Results.NotFound());

        // iPhone/iPad one-tap trust: a configuration profile embedding the root CA.
        g.MapGet("/ca.mobileconfig", (AppConfig cfg) =>
        {
            if (!File.Exists(cfg.CaCertPath)) return Results.NotFound();
            var pem = File.ReadAllText(cfg.CaCertPath);
            var der = Convert.FromBase64String(string.Concat(
                pem.Split('\n').Where(l => !l.Contains("CERTIFICATE") && l.Trim().Length > 0)));
            var payloadUuid = Guid.NewGuid().ToString().ToUpperInvariant();
            var profileUuid = Guid.NewGuid().ToString().ToUpperInvariant();
            var plist = $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                  <key>PayloadContent</key><array><dict>
                    <key>PayloadCertificateFileName</key><string>ionity-root-ca.crt</string>
                    <key>PayloadContent</key><data>{Convert.ToBase64String(der)}</data>
                    <key>PayloadDescription</key><string>Trusts the Ionity Local Drive root certificate</string>
                    <key>PayloadDisplayName</key><string>Ionity Local Root CA</string>
                    <key>PayloadIdentifier</key><string>za.co.ionity.localdrive.ca.{payloadUuid}</string>
                    <key>PayloadType</key><string>com.apple.security.root</string>
                    <key>PayloadUUID</key><string>{payloadUuid}</string>
                    <key>PayloadVersion</key><integer>1</integer>
                  </dict></array>
                  <key>PayloadDescription</key><string>Secure HTTPS access to your Ionity Local Drive on this Wi-Fi.</string>
                  <key>PayloadDisplayName</key><string>Ionity Local Drive</string>
                  <key>PayloadIdentifier</key><string>za.co.ionity.localdrive.{profileUuid}</string>
                  <key>PayloadOrganization</key><string>Ionity Global (Pty) Ltd</string>
                  <key>PayloadType</key><string>Configuration</string>
                  <key>PayloadUUID</key><string>{profileUuid}</string>
                  <key>PayloadVersion</key><integer>1</integer>
                </dict></plist>
                """;
            return Results.File(Encoding.UTF8.GetBytes(plist),
                "application/x-apple-aspen-config", "ionity-local-drive.mobileconfig");
        });

        // Certificate automation status + manual renewal (host only).
        g.MapGet("/cert/status", (AppConfig cfg) =>
        {
            var cert = CertificateService.Current;
            if (cert is null) return Results.NotFound(new { error = "No certificate loaded." });
            var sans = cert.Extensions["2.5.29.17"]?.Format(false) ?? "";
            return Results.Json(new
            {
                thumbprint = cert.Thumbprint,
                notAfter = cert.NotAfter,
                daysLeft = (int)(cert.NotAfter - DateTime.Now).TotalDays,
                coversCurrentNetwork = !CertificateService.NeedsRenewal(cert, cfg),
                sans,
                automation = "Auto-renews on expiry or network change and hot-swaps without restart."
            });
        });

        g.MapPost("/cert/renew", (CertificateMonitorService monitor, HttpContext context) =>
        {
            if (!IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None))
                return Results.Forbid();
            var renewed = monitor.CheckAndRenew("manual renew", force: true);
            return renewed is null
                ? Results.Json(new { error = "Renewal already in progress." }, statusCode: 409)
                : Results.Json(new { ok = true, thumbprint = renewed.Thumbprint, notAfter = renewed.NotAfter });
        });

        g.MapGet("/bootstrap", (AppConfig cfg) =>
        {
            var ip = CertificateService.GetPrimaryLanIp()?.ToString() ?? "127.0.0.1";
            var http = Url("http", ip, ActualPorts.Http);
            var https = Url("https", ip, ActualPorts.Https);
            var html = $$"""
                <!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1">
                <meta name="theme-color" content="#07080D"><title>Ionity Local Drive Setup</title>
                <style>body{margin:0;background:#07080D;color:#EEF2FB;font:16px system-ui;display:grid;place-items:center;min-height:100vh}
                main{max-width:620px;margin:24px;padding:28px;background:#0E1018;border:1px solid #263550;border-radius:18px}
                h1{color:#00D2FF}.btn{display:inline-block;margin:8px 4px;padding:12px 16px;border-radius:10px;background:linear-gradient(120deg,#0079E3,#00D2FF);color:#021018;text-decoration:none;font-weight:700}
                code{color:#9FD8FF;word-break:break-all}.warn{border-left:3px solid #FF9500;padding-left:12px}</style></head>
                <body><main><h1>IONITY LOCAL DRIVE</h1>
                <p>This page intentionally uses HTTP so a new phone can download the local certificate first.</p>
                <ol><li>Download the Ionity certificate.</li>
                <li>Android: Settings → Security/Encryption → Install certificate → CA certificate.</li>
                <li>Return here and open the secure app.</li></ol>
                <p><a class="btn" href="{{http}}/api/system/ca.crt" download="ionity-root-ca.crt">1. Download certificate</a>
                <a class="btn" href="{{http}}/api/system/ca.mobileconfig">iPhone/iPad: install profile</a>
                <a class="btn" href="{{https}}/">2. Open secure app</a></p>
                <p class="warn">If neither button responds, Windows Firewall is blocking the server. On the host PC, download and run the Windows setup script as Administrator.</p>
                <p><a class="btn" href="{{http}}/api/system/setup/windows" download="ionity-setup.ps1">Windows host setup</a></p>
                <p>Host storage: <code>{{System.Net.WebUtility.HtmlEncode(cfg.UseGoogleDrive ? "Google Drive folder " + cfg.GoogleDrive.FolderId : cfg.StorageRoot)}}</code></p>
                </main></body></html>
                """;
            return Results.Content(html, "text/html; charset=utf-8");
        });

        // Ready-made hosts-file helper scripts pointing at this server's LAN IP
        g.MapGet("/setup/windows", (AppConfig cfg) =>
        {
            var ip = CertificateService.GetPrimaryLanIp()?.ToString() ?? "127.0.0.1";
            var sb = new StringBuilder()
                .AppendLine("# Run in an elevated PowerShell. Adds firewall, friendly name, and certificate trust.")
                .AppendLine("$ErrorActionPreference = 'Stop'")
                .AppendLine($"New-NetFirewallRule -DisplayName 'Ionity Local Drive HTTP' -Direction Inbound -Action Allow -Protocol TCP -LocalPort {ActualPorts.Http} -Profile Any -RemoteAddress LocalSubnet -ErrorAction SilentlyContinue")
                .AppendLine($"New-NetFirewallRule -DisplayName 'Ionity Local Drive HTTPS' -Direction Inbound -Action Allow -Protocol TCP -LocalPort {ActualPorts.Https} -Profile Any -RemoteAddress LocalSubnet -ErrorAction SilentlyContinue")
                .AppendLine("New-NetFirewallRule -DisplayName 'Ionity Local Drive mDNS' -Direction Inbound -Action Allow -Protocol UDP -LocalPort 5353 -Profile Any -RemoteAddress LocalSubnet -ErrorAction SilentlyContinue")
                .AppendLine("$entry = '" + ip + " " + cfg.Domain + "'")
                .AppendLine(@"$hosts = ""$env:SystemRoot\System32\drivers\etc\hosts""")
                .AppendLine(@"$lines = Get-Content $hosts | Where-Object { $_ -notmatch ([regex]::Escape('" + cfg.Domain + @"')) }")
                .AppendLine(@"Set-Content -Path $hosts -Value @($lines; $entry)")
                .AppendLine("# Trust the Ionity root CA (downloads from this server)")
                .AppendLine($"Invoke-WebRequest -Uri '{Url("http", ip, ActualPorts.Http)}/api/system/ca.crt' -OutFile \"$env:TEMP\\ionity-root-ca.crt\"")
                .AppendLine("Import-Certificate -FilePath \"$env:TEMP\\ionity-root-ca.crt\" -CertStoreLocation Cert:\\LocalMachine\\Root")
                .AppendLine($"Write-Host 'Ready: {Url("https", cfg.Domain, ActualPorts.Https)}' -ForegroundColor Green");
            return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/plain", "ionity-setup.ps1");
        });

        g.MapGet("/setup/linux", (AppConfig cfg) =>
        {
            var ip = CertificateService.GetPrimaryLanIp()?.ToString() ?? "127.0.0.1";
            var sb = new StringBuilder()
                .AppendLine("#!/usr/bin/env bash")
                .AppendLine("# Run with sudo to map " + cfg.Domain + " and trust the Ionity CA")
                .AppendLine("grep -q '" + cfg.Domain + "' /etc/hosts || echo '" + ip + " " + cfg.Domain + "' >> /etc/hosts")
                .AppendLine($"curl -s {Url("http", ip, ActualPorts.Http)}/api/system/ca.crt -o /usr/local/share/ca-certificates/ionity-root-ca.crt")
                .AppendLine("update-ca-certificates 2>/dev/null || (cp /usr/local/share/ca-certificates/ionity-root-ca.crt /etc/pki/ca-trust/source/anchors/ && update-ca-trust)");
            return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/x-shellscript", "ionity-setup.sh");
        });

        // ---- Storage location: cloud (Google Drive folder) or local folder, switchable live ----
        g.MapGet("/storage", (StorageManager storage) => Results.Ok(storage.Status()));

        g.MapPost("/storage", async ([Microsoft.AspNetCore.Mvc.FromBody] StorageBody body, StorageManager storage, HttpContext context, CancellationToken ct) =>
        {
            if (!IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None))
                return Results.Json(new { error = "Change the storage location on the host computer itself." }, statusCode: 403);
            try { return Results.Ok(await storage.SwitchAsync(body.Mode, body.LocalPath, body.Folder, ct)); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });

        g.MapPost("/storage/google-login", (StorageManager storage, HttpContext context) =>
        {
            if (!IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None))
                return Results.Json(new { error = "Sign in to Google on the host computer itself." }, statusCode: 403);
            try { return Results.Ok(new { url = storage.StartLogin() }); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        g.MapPost("/storage/google-client", async (HttpRequest req, StorageManager storage, HttpContext context, CancellationToken ct) =>
        {
            if (!IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None))
                return Results.Json(new { error = "Upload the Google client file on the host computer itself." }, statusCode: 403);
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "multipart/form-data expected" });
            var form = await req.ReadFormAsync(ct);
            var file = form.Files.FirstOrDefault();
            if (file == null) return Results.BadRequest(new { error = "No file" });
            try
            {
                await using var stream = file.OpenReadStream();
                await storage.SaveClientSecretAsync(stream, ct);
                return Results.Ok(storage.Status());
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).DisableAntiforgery();

        g.MapPost("/open-storage", (ShareService share, HttpContext context) =>
        {
            if (!IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None))
                return Results.Forbid();
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = share.Root, // local folder, or the Drive folder URL in the browser
                    UseShellExecute = true
                });
                return Results.Ok();
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        g.MapGet("/update", (UpdateService updates) => Results.Ok(updates.Status));
        g.MapPost("/update/check", async (UpdateService updates, CancellationToken ct) =>
            Results.Ok(await updates.CheckAsync(ct)));
        g.MapPost("/update/install", async (UpdateService updates, CancellationToken ct) =>
        {
            try { return Results.Ok(new { message = await updates.DownloadAndScheduleAsync(ct) }); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        g.MapGet("/app/current", (AppConfig cfg) =>
        {
            var processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath) ||
                Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Path.Combine(cfg.BaseDir, "IonityLocalDrive.deps.json")))
                return Results.BadRequest(new { error = "Current app download is available from the published portable build." });
            var name = OperatingSystem.IsWindows()
                ? "IonityLocalDrive-win-x64.exe"
                : "IonityLocalDrive-" +
                  System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            return Results.File(processPath, "application/octet-stream", name, enableRangeProcessing: true);
        });

        g.MapGet("/app/{platform}", async (string platform, UpdateService updates, HttpContext context, CancellationToken ct) =>
        {
            try
            {
                var asset = await updates.DownloadReleaseAssetAsync(platform, ct);
                context.Response.OnCompleted(() =>
                {
                    try { File.Delete(asset.Path); } catch { }
                    return Task.CompletedTask;
                });
                return Results.File(asset.Path, "application/octet-stream", asset.FileName, enableRangeProcessing: true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FileNotFoundException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });

        g.MapGet("/app/install/windows", (AppConfig cfg) =>
        {
            var ip = CertificateService.GetPrimaryLanIp()?.ToString() ?? "127.0.0.1";
            var server = Url("http", ip, ActualPorts.Http);
            var script = $$"""
                # Ionity Local Drive one-click Windows installer. Run in PowerShell.
                $ErrorActionPreference = 'Stop'
                $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
                if (-not $admin) {
                  Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"" -Verb RunAs
                  exit
                }
                $install = Join-Path $env:ProgramFiles 'Ionity Local Drive'
                New-Item -ItemType Directory -Force $install | Out-Null
                Invoke-WebRequest '{{server}}/api/system/app/current' -OutFile (Join-Path $install 'IonityLocalDrive.exe')
                foreach ($rule in @(
                  @{Name='Ionity Local Drive HTTP';Protocol='TCP';Ports=@(80,8080,9080)},
                  @{Name='Ionity Local Drive HTTPS';Protocol='TCP';Ports=@(443,8443,9443)},
                  @{Name='Ionity Local Drive mDNS';Protocol='UDP';Ports=@(5353)}
                )) {
                  Remove-NetFirewallRule -DisplayName $rule.Name -ErrorAction SilentlyContinue
                  New-NetFirewallRule -DisplayName $rule.Name -Direction Inbound -Action Allow -Protocol $rule.Protocol -LocalPort $rule.Ports -Profile Any -RemoteAddress LocalSubnet | Out-Null
                }
                $wsh = New-Object -ComObject WScript.Shell
                $shortcut = $wsh.CreateShortcut((Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Ionity Local Drive.lnk'))
                $shortcut.TargetPath = Join-Path $install 'IonityLocalDrive.exe'
                $shortcut.WorkingDirectory = $install
                $shortcut.Save()
                $startup = $wsh.CreateShortcut((Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\StartUp\Ionity Local Drive.lnk'))
                $startup.TargetPath = Join-Path $install 'IonityLocalDrive.exe'
                $startup.WorkingDirectory = $install
                $startup.Save()
                Start-Process (Join-Path $install 'IonityLocalDrive.exe')
                Start-Sleep 8
                $ca = Join-Path $install 'ionity-data\ionity-root-ca.crt'
                if (Test-Path $ca) { Import-Certificate $ca -CertStoreLocation Cert:\LocalMachine\Root | Out-Null }
                $localIp = Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -and $_.NetAdapter.Status -eq 'Up' -and $_.InterfaceAlias -notmatch 'VPN|WSL|Hyper-V|vEthernet|Docker' } | Select-Object -First 1 -ExpandProperty IPv4Address | Select-Object -ExpandProperty IPAddress
                if (-not $localIp) { $localIp = '127.0.0.1' }
                $entry = "$localIp {{cfg.Domain}}"
                $hosts = "$env:SystemRoot\System32\drivers\etc\hosts"
                $lines = Get-Content $hosts | Where-Object { $_ -notmatch [regex]::Escape('{{cfg.Domain}}') }
                Set-Content $hosts @($lines; $entry)
                Write-Host 'Ionity Local Drive installed and running.' -ForegroundColor Green
                Write-Host '{{Url("https", cfg.Domain, ActualPorts.Https)}}' -ForegroundColor Cyan
                Read-Host 'Press Enter to close'
                """;
            return Results.File(Encoding.UTF8.GetBytes(script), "text/plain", "Install-IonityLocalDrive.ps1");
        });
    }


    private static string Url(string scheme, string host, int port) =>
        port == (scheme == "https" ? 443 : 80) ? $"{scheme}://{host}" : $"{scheme}://{host}:{port}";

    public record StorageBody(string Mode, string? LocalPath, string? Folder);
}

/// <summary>Ports the server actually bound to (443/80 preferred, fallbacks otherwise).</summary>
public static class ActualPorts
{
    public static int Https { get; set; }
    public static int Http { get; set; }
}
