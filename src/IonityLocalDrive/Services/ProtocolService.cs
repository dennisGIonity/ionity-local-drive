using System.Diagnostics;

namespace IonityLocalDrive.Services;

/// <summary>
/// The ionity:// URL scheme — open drive folders/files from anywhere without http(s).
///
///   ionity://Shared            → the Shared folder
///   ionity://Shared/Photos     → a nested folder
///   ionity://                  → drive root
///
/// Windows: registered per-user in HKCU\Software\Classes (no admin required).
/// Linux:   registered by the self-extractor via an x-scheme-handler .desktop entry.
/// PWA:     Android/desktop browsers handle web+ionity:// links via the manifest.
/// Clicking a link launches this executable, which forwards to the running host
/// (or starts it) and opens the browser at the right folder.
/// </summary>
public static class ProtocolService
{
    public const string Scheme = "ionity";

    public static void RegisterWindows(ILogger log)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)) return;

            using var root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + Scheme);
            root.SetValue("", "URL:Ionity Local Drive");
            root.SetValue("URL Protocol", "");
            using (var icon = root.CreateSubKey("DefaultIcon"))
                icon.SetValue("", $"\"{exe}\",0");
            using (var cmd = root.CreateSubKey(@"shell\open\command"))
                cmd.SetValue("", $"\"{exe}\" \"%1\"");
            log.LogInformation("ionity:// protocol registered for the current user.");
        }
        catch (Exception e) { log.LogWarning("Could not register ionity:// protocol: {Message}", e.Message); }
    }

    /// <summary>ionity://Shared/Photos → http://127.0.0.1:{port}/#Shared/Photos</summary>
    public static string ToLocalUrl(string ionityUri, int httpPort)
    {
        var rest = ionityUri
            .Replace("web+ionity://", "", StringComparison.OrdinalIgnoreCase)
            .Replace(Scheme + "://", "", StringComparison.OrdinalIgnoreCase)
            .Trim('/');
        // 127.0.0.1, not localhost: the server listens on IPv4 while localhost may resolve to ::1.
        var origin = httpPort == 80 ? "http://127.0.0.1" : $"http://127.0.0.1:{httpPort}";
        return string.IsNullOrEmpty(rest) ? origin + "/" : origin + "/#" + Uri.EscapeDataString(rest).Replace("%2F", "/");
    }

    public static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch
        {
            if (OperatingSystem.IsLinux())
                try { Process.Start("xdg-open", url); } catch { }
        }
    }

    /// <summary>True when another Ionity host already answers on this machine.</summary>
    public static async Task<bool> IsHostRunning(int httpPort)
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(1.5) };
            var origin = httpPort == 80 ? "http://127.0.0.1" : $"http://127.0.0.1:{httpPort}";
            using var resp = await http.GetAsync(origin + "/api/pair/status");
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }
}
