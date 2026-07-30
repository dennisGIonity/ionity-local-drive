using System.Net;
using System.Net.Sockets;
using System.Text;

namespace IonityLocalDrive.Services;

/// <summary>
/// Minimal mDNS responder: answers A/AAAA queries for "{name}.local" so phones/laptops on the
/// same Wi-Fi resolve the server without any setup. (The friendly domain ionity.wifi-drive is
/// handled by the hosts-file installer scripts, since OS resolvers only use mDNS for *.local.)
/// </summary>
public sealed class MdnsService : BackgroundService
{
    private readonly AppConfig _cfg;
    private readonly ILogger<MdnsService> _log;
    private static readonly IPAddress MdnsGroup = IPAddress.Parse("224.0.0.251");
    private const int MdnsPort = 5353;

    public MdnsService(AppConfig cfg, ILogger<MdnsService> log) { _cfg = cfg; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!_cfg.EnableMdns) return;
        try
        {
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            udp.JoinMulticastGroup(MdnsGroup);
            _log.LogInformation("mDNS responder active for {name}.local", _cfg.MdnsName);

            // Unsolicited announce on start
            await AnnounceAsync(udp);

            while (!ct.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(ct);
                try
                {
                    var reply = HandleQuery(result.Buffer);
                    if (reply != null)
                        await udp.SendAsync(reply, reply.Length, new IPEndPoint(MdnsGroup, MdnsPort));
                }
                catch { /* malformed packet — ignore */ }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.LogWarning("mDNS unavailable ({msg}); use the IP address or hosts file instead.", ex.Message);
        }
    }

    private async Task AnnounceAsync(UdpClient udp)
    {
        var names = new[] { $"{_cfg.MdnsName}.local" };
        foreach (var name in names)
        {
            var packet = BuildResponse(0, name, CertificateService.GetLanIps(), announce: true);
            if (packet != null)
                await udp.SendAsync(packet, packet.Length, new IPEndPoint(MdnsGroup, MdnsPort));
        }
    }

    private byte[]? HandleQuery(byte[] q)
    {
        if (q.Length < 12) return null;
        ushort id = (ushort)((q[0] << 8) | q[1]);
        bool isQuery = (q[2] & 0x80) == 0;
        if (!isQuery) return null;
        int qdCount = (q[4] << 8) | q[5];
        int pos = 12;
        var target = $"{_cfg.MdnsName}.local";

        for (int i = 0; i < qdCount; i++)
        {
            var name = ReadName(q, ref pos);
            if (pos + 4 > q.Length) return null;
            ushort qtype = (ushort)((q[pos] << 8) | q[pos + 1]);
            pos += 4;
            if (string.Equals(name, target, StringComparison.OrdinalIgnoreCase) && qtype is 1 or 255)
                return BuildResponse(id, target, CertificateService.GetLanIps(), announce: false);
        }
        return null;
    }

    private static string ReadName(byte[] buf, ref int pos)
    {
        var sb = new StringBuilder();
        while (pos < buf.Length)
        {
            int len = buf[pos++];
            if (len == 0) break;
            if ((len & 0xC0) == 0xC0) { pos++; break; } // compressed pointer — not expected in queries
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.ASCII.GetString(buf, pos, len));
            pos += len;
        }
        return sb.ToString();
    }

    private static byte[]? BuildResponse(ushort id, string name, List<IPAddress> ips, bool announce)
    {
        if (ips.Count == 0) return null;
        using var ms = new MemoryStream();
        void W16(int v) { ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)(v & 0xFF)); }

        W16(id);
        W16(0x8400);          // response, authoritative
        W16(0); W16(ips.Count); W16(0); W16(0);

        foreach (var ip in ips)
        {
            foreach (var label in name.Split('.'))
            {
                var b = Encoding.ASCII.GetBytes(label);
                ms.WriteByte((byte)b.Length);
                ms.Write(b);
            }
            ms.WriteByte(0);
            W16(1);                       // A
            W16(announce ? 0x8001 : 0x0001); // cache-flush on announce
            W16(0); W16(120);             // TTL 120s
            var addr = ip.GetAddressBytes();
            W16(addr.Length);
            ms.Write(addr);
        }
        return ms.ToArray();
    }
}
