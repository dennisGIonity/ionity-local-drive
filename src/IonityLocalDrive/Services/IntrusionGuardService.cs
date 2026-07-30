using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;

namespace IonityLocalDrive.Services;

/// <summary>
/// Intrusion guard — shields the host from scanners, brute force and enumeration:
///
///   · Counts security misses per remote IP (401/403/404 on /api|/dav and gate hits).
///   · Too many misses inside a window ⇒ the IP is banned for 15 minutes; every
///     request from it gets an identical minimal 429 with no server details.
///   · Failed auth attempts receive a small random delay (timing-noise) so response
///     times leak nothing about how close a guess was.
///   · All bans/misses surface in the Logs panel under [Security].
///
/// Loopback is never banned (the host itself). Successful auth clears the record.
/// </summary>
public sealed class IntrusionGuardService
{
    private const int MissLimit = 25;                                  // misses allowed per window
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BanDuration = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Record> _records = new();
    private readonly ILogger _log;

    public IntrusionGuardService(ILoggerFactory loggerFactory) =>
        _log = loggerFactory.CreateLogger("Security");

    public bool IsBanned(IPAddress? address)
    {
        if (address is null || IPAddress.IsLoopback(address)) return false;
        if (!_records.TryGetValue(Key(address), out var record) || record.BannedUntil is null) return false;
        if (record.BannedUntil > DateTimeOffset.UtcNow) return true;
        _records.TryRemove(Key(address), out _);                       // ban expired
        return false;
    }

    /// <summary>Record a security miss; returns true when this miss triggered a ban.</summary>
    public bool RegisterMiss(IPAddress? address, string what)
    {
        if (address is null || IPAddress.IsLoopback(address)) return false;
        var now = DateTimeOffset.UtcNow;
        var record = _records.AddOrUpdate(
            Key(address),
            _ => new Record(now, 1, null),
            (_, r) => now - r.WindowStart > Window && r.BannedUntil is null
                ? new Record(now, 1, null)
                : r with { Misses = r.Misses + 1 });

        if (record.BannedUntil is null && record.Misses >= MissLimit)
        {
            _records[Key(address)] = record with { BannedUntil = now + BanDuration };
            _log.LogWarning("BANNED {Ip} for {Minutes} min after {Misses} security misses (last: {What})",
                address, BanDuration.TotalMinutes, record.Misses, what);
            return true;
        }
        if (record.Misses is 5 or 15)                                  // early warnings, not every miss
            _log.LogWarning("Repeated security misses from {Ip} ({Misses}x, last: {What})", address, record.Misses, what);
        return false;
    }

    /// <summary>Successful authentication clears the slate for that IP.</summary>
    public void RegisterSuccess(IPAddress? address)
    {
        if (address is not null) _records.TryRemove(Key(address), out _);
    }

    /// <summary>Random 150–450 ms delay so failed-auth timing reveals nothing.</summary>
    public static Task TimingNoise() =>
        Task.Delay(150 + RandomNumberGenerator.GetInt32(300));

    private static string Key(IPAddress address) => address.ToString();

    private sealed record Record(DateTimeOffset WindowStart, int Misses, DateTimeOffset? BannedUntil);
}
