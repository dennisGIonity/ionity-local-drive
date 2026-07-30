using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace IonityLocalDrive.Services;

/// <summary>
/// Generates (once) and loads a local root CA + HTTPS server certificate whose SANs cover
/// the friendly domain (ionity.local.home), mDNS name, machine hostname and every LAN IP,
/// so browsers on any device can trust a single exported CA file.
/// </summary>
public static class CertificateService
{
    public static X509Certificate2 GetOrCreate(AppConfig cfg, out string caPath)
    {
        caPath = cfg.CaCertPath;
        if (File.Exists(cfg.CertPath))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(cfg.CertPath, "ionity");
                // Regenerate when expiring soon or when LAN IPs changed since issuance.
                if (existing.NotAfter > DateTime.Now.AddDays(30) && SansCoverCurrentIps(existing))
                    return existing;
            }
            catch { /* fall through to regenerate */ }
        }

        var ca = CreateRootCa();
        var server = CreateServerCert(cfg, ca);

        File.WriteAllBytes(cfg.CertPath, server.Export(X509ContentType.Pfx, "ionity"));
        File.WriteAllText(cfg.CaCertPath,
            "-----BEGIN CERTIFICATE-----\n" +
            Convert.ToBase64String(ca.Export(X509ContentType.Cert), Base64FormattingOptions.InsertLineBreaks) +
            "\n-----END CERTIFICATE-----\n");

        return X509CertificateLoader.LoadPkcs12FromFile(cfg.CertPath, "ionity");
    }

    private static bool SansCoverCurrentIps(X509Certificate2 cert)
    {
        var sanText = cert.Extensions["2.5.29.17"]?.Format(false) ?? "";
        return GetLanIps().All(ip => sanText.Contains(ip.ToString()));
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
        var result = new List<IPAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                    result.Add(addr.Address);
        }
        return result;
    }
}
