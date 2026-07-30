using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace IonityLocalDrive.Services;

public sealed record UpdateInfo(
    string CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    bool CanCheckPrivateRepository,
    DateTimeOffset? LastChecked,
    string? LastError);

public sealed class UpdateService : BackgroundService
{
    private readonly AppConfig _cfg;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<UpdateService> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset? _lastChecked;
    private string? _latestVersion;
    private JsonElement? _latestAsset;
    private string? _lastError;

    public UpdateService(AppConfig cfg, IHttpClientFactory httpFactory, ILogger<UpdateService> log)
    {
        _cfg = cfg;
        _httpFactory = httpFactory;
        _log = log;
    }

    private string CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private string? Token =>
        !string.IsNullOrWhiteSpace(_cfg.UpdateToken)
            ? _cfg.UpdateToken
            : Environment.GetEnvironmentVariable("GITHUB_TOKEN");

    public UpdateInfo Status => new(
        CurrentVersion,
        _latestVersion,
        IsNewer(_latestVersion, CurrentVersion),
        !string.IsNullOrWhiteSpace(Token),
        _lastChecked,
        _lastError);

    public async Task<UpdateInfo> CheckAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _lastError = null;
            using var client = CreateClient();
            using var response = await client.GetAsync(
                $"https://api.github.com/repos/{_cfg.UpdateRepository}/releases/latest", ct);
            if (!response.IsSuccessStatusCode)
            {
                _latestAsset = null;
                _lastError = response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized
                    ? "Private GitHub updates need UpdateToken in ionity.config.json or GITHUB_TOKEN."
                    : $"GitHub returned {(int)response.StatusCode} {response.ReasonPhrase}.";
                return Status;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = document.RootElement;
            _latestVersion = root.GetProperty("tag_name").GetString()?.TrimStart('v');
            var wanted = OperatingSystem.IsWindows()
                ? "IonityLocalDrive-win-x64.exe"
                : System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                  System.Runtime.InteropServices.Architecture.Arm64
                    ? "ionity-local-drive-linux-arm64.sh"
                    : "ionity-local-drive-linux-x64.sh";
            _latestAsset = root.GetProperty("assets")
                .EnumerateArray()
                .FirstOrDefault(x => string.Equals(
                    x.GetProperty("name").GetString(), wanted, StringComparison.OrdinalIgnoreCase))
                .Clone();
            if (_latestAsset.Value.ValueKind == JsonValueKind.Undefined)
            {
                _latestAsset = null;
                _lastError = $"Release does not contain {wanted}.";
            }
            return Status;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _latestAsset = null;
            _lastError = ex.Message;
            return Status;
        }
        finally
        {
            _lastChecked = DateTimeOffset.Now;
            _gate.Release();
        }
    }

    public async Task<string> DownloadAndScheduleAsync(CancellationToken ct)
    {
        var status = await CheckAsync(ct);
        if (!status.UpdateAvailable) return "No newer release is available.";
        if (_latestAsset is null) throw new InvalidOperationException(_lastError ?? "Update asset not found.");

        var processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot determine the running executable.");
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Self-update is available in the published portable app, not dotnet run.");

        var updateDir = Path.Combine(_cfg.DataDir, "updates");
        Directory.CreateDirectory(updateDir);
        var assetName = _latestAsset.Value.GetProperty("name").GetString()!;
        var downloadPath = Path.Combine(updateDir, assetName);
        var apiUrl = _latestAsset.Value.GetProperty("url").GetString()!;

        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using (var output = File.Create(downloadPath))
            await response.Content.CopyToAsync(output, ct);

        ScheduleReplacement(processPath, downloadPath);
        return $"Update {_latestVersion} downloaded. The app will restart in a few seconds.";
    }

    public async Task<(string Path, string FileName)> DownloadReleaseAssetAsync(
        string platform, CancellationToken ct)
    {
        var wanted = platform.ToLowerInvariant() switch
        {
            "windows" => "IonityLocalDrive-win-x64.exe",
            "linux-x64" => "ionity-local-drive-linux-x64.sh",
            "linux-arm64" or "rpi5" => "ionity-local-drive-linux-arm64.sh",
            _ => throw new ArgumentException("Unknown platform.")
        };

        using var client = CreateClient();
        using var releaseResponse = await client.GetAsync(
            $"https://api.github.com/repos/{_cfg.UpdateRepository}/releases/latest", ct);
        if (!releaseResponse.IsSuccessStatusCode)
            throw new InvalidOperationException(
                "Private release download needs UpdateToken in ionity.config.json or GITHUB_TOKEN.");
        using var document = JsonDocument.Parse(await releaseResponse.Content.ReadAsStringAsync(ct));
        var asset = document.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(x => string.Equals(x.GetProperty("name").GetString(), wanted, StringComparison.OrdinalIgnoreCase));
        if (asset.ValueKind == JsonValueKind.Undefined)
            throw new FileNotFoundException($"Latest release does not contain {wanted}.");

        var temp = Path.Combine(_cfg.DataDir, "download-" + Guid.NewGuid().ToString("N") + "-" + wanted);
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.GetProperty("url").GetString());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using (var output = File.Create(temp))
            await response.Content.CopyToAsync(output, ct);
        return (temp, wanted);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTime.Now;
            var next = now.Date.AddHours(Math.Clamp(_cfg.UpdateHourLocal, 0, 23));
            if (next <= now) next = next.AddDays(1);
            await Task.Delay(next - now, stoppingToken);
            if (!_cfg.AutoInstallUpdates) continue;

            try
            {
                var status = await CheckAsync(stoppingToken);
                if (status.UpdateAvailable)
                    await DownloadAndScheduleAsync(stoppingToken);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _log.LogWarning("Automatic update failed: {Message}", ex.Message);
            }
        }
    }

    private HttpClient CreateClient()
    {
        var client = _httpFactory.CreateClient("updates");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("IonityLocalDrive/" + CurrentVersion);
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        if (!string.IsNullOrWhiteSpace(Token))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return client;
    }

    private void ScheduleReplacement(string processPath, string downloadedPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(_cfg.DataDir, "apply-update.cmd");
            File.WriteAllText(script, $"""
                @echo off
                timeout /t 4 /nobreak >nul
                copy /y "{downloadedPath}" "{processPath}" >nul
                start "" "{processPath}"
                del /q "{downloadedPath}"
                del /q "%~f0"
                """);
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        else
        {
            var script = Path.Combine(_cfg.DataDir, "apply-update.sh");
            File.WriteAllText(script, $"""
                #!/usr/bin/env bash
                sleep 4
                chmod +x "{downloadedPath}"
                "{downloadedPath}" --extract "{_cfg.BaseDir}"
                nohup "{Path.Combine(_cfg.BaseDir, "IonityLocalDrive")}" >/dev/null 2>&1 &
                rm -f "{downloadedPath}" "$0"
                """);
            Process.Start(new ProcessStartInfo("/bin/bash", script)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            Environment.Exit(0);
        });
    }

    private static bool IsNewer(string? candidate, string current) =>
        Version.TryParse(candidate, out var latest) &&
        Version.TryParse(current, out var installed) &&
        latest > installed;
}
