using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;

namespace IonityLocalDrive.Services;

/// <summary>
/// Certificate automation — no manual steps, ever:
///   · checks every 2 minutes (and instantly on network-address changes) whether the
///     HTTPS certificate still covers the current LAN IPs and is far from expiry;
///   · reissues it from the persistent root CA and hot-swaps it into the live
///     listener without restarting — devices keep their one-time CA trust.
/// </summary>
public sealed class CertificateMonitorService : BackgroundService
{
    private readonly AppConfig _cfg;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _renewGate = new(1, 1);

    public CertificateMonitorService(AppConfig cfg, ILoggerFactory loggerFactory)
    {
        _cfg = cfg;
        _log = loggerFactory.CreateLogger("Certificates");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
                CheckAndRenew("periodic check");
            }
        }
        catch (OperationCanceledException) { }
        finally { NetworkChange.NetworkAddressChanged -= OnNetworkChanged; }
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        // Give DHCP a moment to settle, then re-cover the new addresses.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            CheckAndRenew("network change");
        });
    }

    /// <summary>Returns the new certificate when a renewal happened, otherwise null.</summary>
    public X509Certificate2? CheckAndRenew(string reason, bool force = false)
    {
        if (!_renewGate.Wait(0)) return null; // renewal already in flight
        try
        {
            var current = CertificateService.Current;
            if (!force && current is not null && !CertificateService.NeedsRenewal(current, _cfg))
                return null;

            var renewed = CertificateService.Renew(_cfg);
            _log.LogInformation(
                "HTTPS certificate reissued ({Reason}) — valid to {NotAfter:yyyy-MM-dd}, covers {Ips}. Hot-swapped, no restart needed.",
                reason, renewed.NotAfter, string.Join(", ", CertificateService.GetLanIps()));
            return renewed;
        }
        catch (Exception ex)
        {
            _log.LogWarning("Certificate renewal failed ({Reason}): {Message}", reason, ex.Message);
            return null;
        }
        finally { _renewGate.Release(); }
    }
}
