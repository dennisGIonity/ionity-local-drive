using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IonityLocalDrive.Services.Storage;

/// <summary>
/// Google sign-in for the Drive backend. Two ways to authenticate:
///
///  1. <b>Your Google account (OAuth, recommended for a personal Drive folder)</b> —
///     run <c>IonityLocalDrive --google-login</c> once. A browser opens, you sign in as the
///     account that owns or can edit the folder, and a refresh token is saved to
///     <c>ionity-data/google-drive-token.json</c> (on this machine only, never in Drive).
///     Needs an OAuth "Desktop app" client JSON from Google Cloud (GoogleDrive.ClientSecretPath).
///
///  2. <b>Service account</b> — GoogleDrive.ServiceAccountKeyPath points at the key JSON and the
///     folder is shared with the service-account email. Note: Google gives service accounts no
///     storage quota, so uploads only work when the folder is on a Workspace <i>shared drive</i>.
/// </summary>
public sealed class GoogleAuth
{
    public const string Scope = "https://www.googleapis.com/auth/drive";
    private static readonly string TokenEndpoint =
        Environment.GetEnvironmentVariable("IONITY_GOOGLE_TOKEN_URL") ?? "https://oauth2.googleapis.com/token";
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";

    private readonly AppConfig _cfg;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _expires;

    public GoogleAuth(AppConfig cfg, HttpClient http) { _cfg = cfg; _http = http; }

    private GoogleDriveOptions Opt => _cfg.GoogleDrive;

    public static string TokenPath(AppConfig cfg) =>
        string.IsNullOrWhiteSpace(cfg.GoogleDrive.TokenPath)
            ? Path.Combine(cfg.DataDir, "google-drive-token.json")
            : cfg.GoogleDrive.TokenPath!;

    public bool UsesServiceAccount =>
        !string.IsNullOrWhiteSpace(Opt.ServiceAccountKeyPath) && File.Exists(Opt.ServiceAccountKeyPath);

    public bool HasCredentials => UsesServiceAccount || File.Exists(TokenPath(_cfg));

    public string Describe()
    {
        if (UsesServiceAccount)
        {
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(Opt.ServiceAccountKeyPath!));
                return "service account " + j?["client_email"];
            }
            catch { return "service account"; }
        }
        return File.Exists(TokenPath(_cfg)) ? "Google account (OAuth token)" : "not signed in";
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        if (_accessToken != null && DateTimeOffset.UtcNow < _expires) return _accessToken;
        await _gate.WaitAsync(ct);
        try
        {
            if (_accessToken != null && DateTimeOffset.UtcNow < _expires) return _accessToken;
            var form = UsesServiceAccount ? ServiceAccountForm() : RefreshForm();
            using var resp = await _http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"Google sign-in failed ({(int)resp.StatusCode}): {body}. " +
                    "Run IonityLocalDrive --google-login again.");
            var json = JsonNode.Parse(body)!;
            _accessToken = json["access_token"]!.GetValue<string>();
            var secs = json["expires_in"]?.GetValue<int>() ?? 3600;
            _expires = DateTimeOffset.UtcNow.AddSeconds(secs - 120);
            return _accessToken;
        }
        finally { _gate.Release(); }
    }

    public void Invalidate() => _accessToken = null;

    private Dictionary<string, string> RefreshForm()
    {
        var path = TokenPath(_cfg);
        if (!File.Exists(path))
            throw new InvalidOperationException("Not signed in to Google Drive. Run: IonityLocalDrive --google-login");
        var t = JsonNode.Parse(File.ReadAllText(path))!;
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = t["refresh_token"]!.GetValue<string>(),
            ["client_id"] = t["client_id"]!.GetValue<string>(),
        };
        if (t["client_secret"]?.GetValue<string>() is { Length: > 0 } secret) form["client_secret"] = secret;
        return form;
    }

    private Dictionary<string, string> ServiceAccountForm()
    {
        var key = JsonNode.Parse(File.ReadAllText(Opt.ServiceAccountKeyPath!))!;
        var email = key["client_email"]!.GetValue<string>();
        var pem = key["private_key"]!.GetValue<string>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = B64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = new Dictionary<string, object>
        {
            ["iss"] = email, ["scope"] = Scope, ["aud"] = TokenEndpoint, ["iat"] = now, ["exp"] = now + 3600
        };
        if (!string.IsNullOrWhiteSpace(Opt.ImpersonateUser)) claims["sub"] = Opt.ImpersonateUser!;
        var payload = B64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        var sig = rsa.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["assertion"] = header + "." + payload + "." + B64Url(sig)
        };
    }

    private static string B64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string ClientSecretPath(AppConfig cfg) =>
        string.IsNullOrWhiteSpace(cfg.GoogleDrive.ClientSecretPath)
            ? Path.Combine(cfg.DataDir, "google-oauth-client.json")
            : cfg.GoogleDrive.ClientSecretPath!;

    public static string SetupHelp(string secretPath) => $$"""

          Google Drive sign-in needs an OAuth client file, which was not found at:
            {{secretPath}}

          One-time setup (about 3 minutes):
            1. https://console.cloud.google.com → create/select a project.
            2. APIs & Services → Library → enable "Google Drive API".
            3. APIs & Services → OAuth consent screen → External, then set it to "In production"
               (in "Testing" Google expires the sign-in after 7 days).
            4. Credentials → Create credentials → OAuth client ID → Application type "Desktop app".
            5. Download the JSON and save it as the path above
               (or upload it in the app: Connect & Setup → Storage location,
                or set "GoogleDrive": {"ClientSecretPath": "..."} in ionity.config.json,
                e.g. E:\.claude\_vault\ionity-drive-oauth-client.json).
            6. Run:  IonityLocalDrive --google-login
        """;

    /// <summary>One-time interactive sign-in from the console (<c>--google-login</c>).</summary>
    public static async Task<bool> RunLoginAsync(AppConfig cfg, TextWriter output, CancellationToken ct)
    {
        var login = BeginLogin(cfg, output, ct);
        if (login == null) return false;
        output.WriteLine();
        output.WriteLine("  Sign in to Google Drive in the browser window that just opened.");
        output.WriteLine("  Use the Google account that owns (or can edit) the storage folder.");
        output.WriteLine("  If no browser opened, paste this address into one on THIS machine:");
        output.WriteLine();
        output.WriteLine("  " + login.Value.Url);
        output.WriteLine();
        ProtocolService.OpenInBrowser(login.Value.Url);
        return await login.Value.Completion;
    }

    /// <summary>
    /// Starts the installed-app sign-in (PKCE + loopback redirect on 127.0.0.1). Returns the Google
    /// address to open in a browser on this machine, and a task that completes once the user has
    /// signed in (true) or it failed/timed out (false). Returns null when no OAuth client file exists.
    /// The refresh token is saved next to the other host secrets in ionity-data.
    /// </summary>
    public static (string Url, Task<bool> Completion)? BeginLogin(AppConfig cfg, TextWriter output, CancellationToken ct)
    {
        var secretPath = ClientSecretPath(cfg);
        if (!File.Exists(secretPath))
        {
            output.WriteLine(SetupHelp(secretPath));
            return null;
        }

        var secret = JsonNode.Parse(File.ReadAllText(secretPath))!;
        var node = secret["installed"] ?? secret["web"] ?? secret;
        var clientId = node["client_id"]!.GetValue<string>();
        var clientSecret = node["client_secret"]?.GetValue<string>();

        var port = FreeLoopbackPort();
        var redirect = $"http://127.0.0.1:{port}/";
        var verifier = B64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = B64Url(RandomNumberGenerator.GetBytes(16));

        var url = AuthEndpoint +
                  "?client_id=" + Uri.EscapeDataString(clientId) +
                  "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                  "&response_type=code&access_type=offline&prompt=consent" +
                  "&scope=" + Uri.EscapeDataString(Scope) +
                  "&code_challenge=" + challenge + "&code_challenge_method=S256" +
                  "&state=" + state +
                  (string.IsNullOrWhiteSpace(cfg.GoogleDrive.LoginHint) ? "" : "&login_hint=" + Uri.EscapeDataString(cfg.GoogleDrive.LoginHint!));

        var listener = new HttpListener();
        listener.Prefixes.Add(redirect);
        listener.Start();

        async Task<bool> CompleteAsync()
        {
            using var _ = listener;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().WaitAsync(timeout.Token); }
            catch (OperationCanceledException) { output.WriteLine("  Sign-in timed out."); return false; }

            var q = System.Web.HttpUtility.ParseQueryString(ctx.Request.Url!.Query);
            var ok = q["state"] == state && !string.IsNullOrEmpty(q["code"]);
            var page = ok
                ? "<h2>Ionity Local Drive is connected to Google Drive.</h2><p>You can close this tab.</p>"
                : "<h2>Sign-in failed.</h2><p>" + WebUtility.HtmlEncode(q["error"] ?? "state mismatch") + "</p>";
            var bytes = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><body style=\"font-family:sans-serif;padding:2em\">" + page);
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.OutputStream.WriteAsync(bytes, ct);
            ctx.Response.Close();
            if (!ok) { output.WriteLine("  Sign-in failed: " + (q["error"] ?? "state mismatch")); return false; }

            using var http = new HttpClient();
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = q["code"]!,
                ["client_id"] = clientId,
                ["redirect_uri"] = redirect,
                ["code_verifier"] = verifier,
            };
            if (!string.IsNullOrEmpty(clientSecret)) form["client_secret"] = clientSecret;
            using var resp = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) { output.WriteLine("  Token exchange failed: " + body); return false; }
            var tok = JsonNode.Parse(body)!;
            var refresh = tok["refresh_token"]?.GetValue<string>();
            if (string.IsNullOrEmpty(refresh)) { output.WriteLine("  Google returned no refresh token — try again."); return false; }

            var tokenPath = TokenPath(cfg);
            Directory.CreateDirectory(Path.GetDirectoryName(tokenPath)!);
            var saved = new JsonObject
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = refresh,
                ["scope"] = Scope,
                ["created"] = DateTimeOffset.UtcNow.ToString("o")
            };
            await File.WriteAllTextAsync(tokenPath, saved.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
            TryRestrictToOwner(tokenPath);
            output.WriteLine("  Signed in. Token saved to " + tokenPath);
            return true;
        }

        return (url, CompleteAsync());
    }

    private static int FreeLoopbackPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static void TryRestrictToOwner(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { }
    }
}
