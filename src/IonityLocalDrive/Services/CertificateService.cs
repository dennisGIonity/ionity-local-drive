using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace IonityLocalDrive.Services;

/// <summary>
/// Generates (once) and loads a local root CA + HTTPS server certificate whose SANs cover
/// the friendly domain (ionity.wifi-drive), mDNS name, machine hostname and every LAN IP,
/// so browsers on any device can trust a single exported CA file.
/// </summary>
public static class CertificateService
{
    /// <summary>Currently served HTTPS certificate — hot-swappable without restart.</summary>
    private static volatile X509Certificate2? _current;
    public static X509Certificate2? Current => _current;

    public static X509Certificate2 GetOrCreate(AppConfig cfg, out string caPath)
    {
        caPath = cfg.CaCertPath;
        var ca = LoadOrCreateRootCa(cfg);

        if (File.Exists(cfg.CertPath))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(cfg.CertPath, "ionity");
                if (!NeedsRenewal(existing, cfg))
                {
                    TrustRootForCurrentUser(cfg.CaCertPath);
                    _current = existing;
                    return existing;
                }
            }
            catch { /* fall through to reissue */ }
        }

        var server = IssueServerCert(cfg, ca);
        TrustRootForCurrentUser(cfg.CaCertPath);
        _current = server;
        return server;
    }

    /// <summary>Expiring soon, LAN IPs changed, or the friendly domain changed?</summary>
    public static bool NeedsRenewal(X509Certificate2 cert, AppConfig cfg)
    {
        var sanText = cert.Extensions["2.5.29.17"]?.Format(false) ?? "";
        return cert.NotAfter <= DateTime.Now.AddDays(30)
            || !GetLanIps().All(ip => sanText.Contains(ip.ToString()))
            || !sanText.Contains(cfg.Domain);
    }

    /// <summary>Reissues the server certificate from the persistent CA and hot-swaps it. Devices keep their trust.</summary>
    public static X509Certificate2 Renew(AppConfig cfg)
    {
        var server = IssueServerCert(cfg, LoadOrCreateRootCa(cfg));
        _current = server;
        return server;
    }

    /// <summary>
    /// The root CA persists (key and all) so devices trust it exactly once; only
    /// short-lived server certificates rotate beneath it.
    /// </summary>
    private static X509Certificate2 LoadOrCreateRootCa(AppConfig cfg)
    {
        var caPfxPath = Path.Combine(cfg.DataDir, "ionity-root-ca.pfx");
        if (File.Exists(caPfxPath))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(caPfxPath, "ionity");
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddYears(1))
                {
                    EnsureCaExported(existing, cfg.CaCertPath);
                    return existing;
                }
            }
            catch { /* corrupt — recreate below */ }
        }

        var ca = CreateRootCa();
        File.WriteAllBytes(caPfxPath, ca.Export(X509ContentType.Pfx, "ionity"));
        EnsureCaExported(ca, cfg.CaCertPath);
        return ca;
    }

    private static void EnsureCaExported(X509Certificate2 ca, string caCertPath)
    {
        var pem = "-----BEGIN CERTIFICATE-----\n" +
                  Convert.ToBase64String(ca.Export(X509ContentType.Cert), Base64FormattingOptions.InsertLineBreaks) +
                  "\n-----END CERTIFICATE-----\n";
        if (!File.Exists(caCertPath) || File.ReadAllText(caCertPath) != pem)
            File.WriteAllText(caCertPath, pem);
    }

    private static X509Certificate2 IssueServerCert(AppConfig cfg, X509Certificate2 ca)
    {
        var server = CreateServerCert(cfg, ca);
        File.WriteAllBytes(cfg.CertPath, server.Export(X509ContentType.Pfx, "ionity"));
        return X509CertificateLoader.LoadPkcs12FromFile(cfg.CertPath, "ionity");
    }

    private static X509Certificate2 CreateRootCa()
    {
        using var rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=Ionity Local Root CA, O=Ionity Global (Pty) Ltd",
            rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(15));
    }

    private static X509Certificate2 CreateServerCert(AppConfig cfg, X509Certificate2 ca)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cfg.Domain}, O=Ionity Global (Pty) Ltd",
            rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true)); // serverAuth

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(cfg.Domain);
        san.AddDnsName($"{cfg.MdnsName}.local");
        san.AddDnsName("localhost");
        san.AddDnsName(Dns.GetHostName());
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        foreach (var ip in GetLanIps()) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());

        var serial = new byte[12];
        RandomNumberGenerator.Fill(serial);
        var cert = req.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5), serial);
        return cert.CopyWithPrivateKey(rsa);
    }

    public static List<IPAddress> GetLanIps()
    {
        return GetLanInterfaces().SelectMany(x => x.Addresses).Distinct().ToList();
    }

    public static IPAddress? GetPrimaryLanIp()
    {
        return GetLanInterfaces()
            .OrderByDescending(x => x.HasDefaultGateway)
            .ThenBy(x => x.InterfaceIndex)
            .SelectMany(x => x.Addresses)
            .FirstOrDefault();
    }

    private static IEnumerable<LanInterface> GetLanInterfaces()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            var description = $"{nic.Name} {nic.Description}";
            if (IsVirtualOrVpn(description)) continue;

            IPInterfaceProperties properties;
            try { properties = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }

            var addresses = properties.UnicastAddresses
                .Select(x => x.Address)
                .Where(x => x.AddressFamily == AddressFamily.InterNetwork && IsPrivateLanAddress(x))
                .ToList();
            if (addresses.Count == 0) continue;

            var hasGateway = properties.GatewayAddresses.Any(x =>
                x.Address.AddressFamily == AddressFamily.InterNetwork &&
                !x.Address.Equals(IPAddress.Any));
            var index = properties.GetIPv4Properties()?.Index ?? int.MaxValue;
            yield return new LanInterface(addresses, hasGateway, index);
        }
    }

    private static bool IsVirtualOrVpn(string description)
    {
        string[] blocked =
        [
            "vpn", "wireguard", "proton", "hyper-v", "vethernet", "virtual",
            "wsl", "docker", "loopback", "tailscale", "zerotier", "hamachi"
        ];
        return blocked.Any(x => description.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPrivateLanAddress(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168);
    }

    private static void TrustRootForCurrentUser(string caPath)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(caPath)) return;
        try
        {
            var ca = X509CertificateLoader.LoadCertificateFromFile(caPath);
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            if (!store.Certificates.Any(x => x.Thumbprint == ca.Thumbprint))
                store.Add(ca);
        }
        catch
        {
            // Other devices still install the exported CA through the HTTP bootstrap page.
        }
    }

    private sealed record LanInterface(List<IPAddress> Addresses, bool HasDefaultGateway, int InterfaceIndex);
}
