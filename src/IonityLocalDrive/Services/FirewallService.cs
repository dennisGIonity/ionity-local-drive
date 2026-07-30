using System.Diagnostics;
using System.Security.Principal;

namespace IonityLocalDrive.Services;

public static class FirewallService
{
    public static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return true;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool EnsureWindowsRules(int httpPort, int httpsPort, ILogger logger)
    {
        if (!OperatingSystem.IsWindows()) return true;
        if (!IsAdministrator()) return false;

        foreach (var (name, port) in new[]
                 {
                     ("Ionity Local Drive HTTP", httpPort),
                     ("Ionity Local Drive HTTPS", httpsPort),
                     ("Ionity Local Drive mDNS", 5353)
                 })
        {
            var protocol = port == 5353 ? "UDP" : "TCP";
            var args = $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow protocol={protocol} localport={port} remoteip=localsubnet profile=any";
            using var process = Process.Start(new ProcessStartInfo("netsh", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            process?.WaitForExit(5000);
            if (process?.ExitCode != 0)
                logger.LogWarning("Could not create Windows Firewall rule {Name}.", name);
        }
        return true;
    }
}
