using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;

namespace IonityLocalDrive.Services;

public sealed class SecurityService
{
    public const string CookieName = "ionity_session";
    private const int Iterations = 600_000;
    private readonly AppConfig _cfg;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new();
    private readonly ConcurrentDictionary<string, AttemptWindow> _attempts = new();

    public SecurityService(AppConfig cfg) => _cfg = cfg;

    public bool PinRequired =>
        !string.IsNullOrWhiteSpace(_cfg.PinSalt) &&
        !string.IsNullOrWhiteSpace(_cfg.PinHash);

    public bool IsAuthenticated(HttpContext context)
    {
        if (!PinRequired) return true;
        if (!context.Request.Cookies.TryGetValue(CookieName, out var token)) return false;
        if (!_sessions.TryGetValue(token, out var expires)) return false;
        if (expires <= DateTimeOffset.UtcNow)
        {
            _sessions.TryRemove(token, out _);
            return false;
        }
        _sessions[token] = DateTimeOffset.UtcNow.AddHours(24);
        return true;
    }

    public void SetPin(string pin)
    {
        ValidatePin(pin);
        var salt = RandomNumberGenerator.GetBytes(24);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            pin, salt, Iterations, HashAlgorithmName.SHA256, 32);
        _cfg.PinSalt = Convert.ToBase64String(salt);
        _cfg.PinHash = Convert.ToBase64String(hash);
        _cfg.Save();
        _sessions.Clear();
    }

    public void RemovePin()
    {
        _cfg.PinSalt = null;
        _cfg.PinHash = null;
        _cfg.Save();
        _sessions.Clear();
    }

    public string Login(string pin, IPAddress? address)
    {
        var key = address?.ToString() ?? "unknown";
        var now = DateTimeOffset.UtcNow;
        var window = _attempts.AddOrUpdate(
            key,
            _ => new AttemptWindow(now, 0),
            (_, existing) => now - existing.Start > TimeSpan.FromMinutes(10)
                ? new AttemptWindow(now, 0)
                : existing);
        if (window.Failures >= 5)
            throw new InvalidOperationException("Too many attempts. Wait 10 minutes.");

        var salt = Convert.FromBase64String(_cfg.PinSalt!);
        var expected = Convert.FromBase64String(_cfg.PinHash!);
        var actual = Rfc2898DeriveBytes.Pbkdf2(
            pin, salt, Iterations, HashAlgorithmName.SHA256, expected.Length);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            _attempts[key] = window with { Failures = window.Failures + 1 };
            throw new UnauthorizedAccessException("Incorrect PIN.");
        }

        _attempts.TryRemove(key, out _);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');
        _sessions[token] = now.AddHours(24);
        return token;
    }

    public void Logout(HttpContext context)
    {
        if (context.Request.Cookies.TryGetValue(CookieName, out var token))
            _sessions.TryRemove(token, out _);
    }

    private static void ValidatePin(string pin)
    {
        if (pin.Length is < 6 or > 64)
            throw new ArgumentException("PIN/passphrase must be 6–64 characters.");
        if (pin.All(char.IsDigit) && pin.Length < 8)
            throw new ArgumentException("A numbers-only PIN must be at least 8 digits.");
    }

    private sealed record AttemptWindow(DateTimeOffset Start, int Failures);
}
