using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IonityLocalDrive.Services;

public record DuplicateGroup(string Hash, long Size, List<string> Paths);
public record TagResult(string Path, string[] Tags);

/// <summary>
/// AI features:
///  - Duplicate finder (size pre-group + SHA-256, parallel) to reclaim space
///  - Auto-tagging via heuristics (type, age, size, name signals) — instant, offline
///  - Storage insights (largest files/folders, stale files)
///  - "Ask AI" chat grounded in the current folder listing via any local Ollama or
///    OpenAI-compatible endpoint (fully optional — configured in ionity.config.json)
/// </summary>
public sealed class AiService
{
    private readonly AppConfig _cfg;
    private readonly ShareService _share;
    private readonly IHttpClientFactory _http;

    public AiService(AppConfig cfg, ShareService share, IHttpClientFactory http)
    { _cfg = cfg; _share = share; _http = http; }

    public bool LlmConfigured => !string.IsNullOrWhiteSpace(_cfg.AiEndpoint);

    // ---------- Duplicates ----------
    public List<DuplicateGroup> FindDuplicates(string? scope)
    {
        var root = _share.Resolve(scope);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var bySize = Directory.EnumerateFiles(root, "*", opts)
            .Select(f => { try { return new FileInfo(f); } catch { return null; } })
            .Where(fi => fi is { Length: > 0 })
            .GroupBy(fi => fi!.Length)
            .Where(g => g.Count() > 1);

        var groups = new List<DuplicateGroup>();
        var gate = new object();
        Parallel.ForEach(bySize, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, g =>
        {
            var byHash = new Dictionary<string, List<string>>();
            foreach (var fi in g)
            {
                try
                {
                    using var fs = File.OpenRead(fi!.FullName);
                    var hash = Convert.ToHexString(SHA256.HashData(fs));
                    (byHash.TryGetValue(hash, out var list) ? list : byHash[hash] = new()).Add(_share.ToRelative(fi.FullName));
                }
                catch { }
            }
            foreach (var kv in byHash.Where(kv => kv.Value.Count > 1))
                lock (gate) groups.Add(new DuplicateGroup(kv.Key[..16], g.Key, kv.Value.OrderBy(p => p).ToList()));
        });
        return groups.OrderByDescending(g => g.Size * (g.Paths.Count - 1)).Take(200).ToList();
    }

    // ---------- Auto tags ----------
    public List<TagResult> AutoTag(string? scope)
    {
        var root = _share.Resolve(scope);
        var results = new List<TagResult>();
        var now = DateTimeOffset.UtcNow;
        foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Take(5000))
        {
            FileInfo fi;
            try { fi = new FileInfo(f); } catch { continue; }
            var tags = new List<string> { ShareService.KindOf(fi.Name) };
            if (fi.Length > 512L * 1024 * 1024) tags.Add("huge");
            else if (fi.Length > 64L * 1024 * 1024) tags.Add("large");
            var age = now - fi.LastWriteTimeUtc;
            if (age < TimeSpan.FromDays(2)) tags.Add("recent");
            else if (age > TimeSpan.FromDays(365)) tags.Add("stale");
            var lower = fi.Name.ToLowerInvariant();
            if (lower.Contains("invoice") || lower.Contains("receipt") || lower.Contains("statement")) tags.Add("finance");
            if (lower.Contains("backup") || lower.Contains("copy") || lower.Contains(" (1)") || lower.Contains(" - copy")) tags.Add("possible-duplicate");
            if (lower.Contains("screenshot") || lower.Contains("screen shot")) tags.Add("screenshot");
            if (lower.Contains("password") || lower.Contains("secret") || lower.Contains("credential")) tags.Add("sensitive");
            results.Add(new TagResult(_share.ToRelative(f), tags.Distinct().ToArray()));
        }
        return results;
    }

    // ---------- Insights ----------
    public object Insights()
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var files = Directory.EnumerateFiles(_share.Root, "*", opts)
            .Select(f => { try { return new FileInfo(f); } catch { return null; } })
            .Where(fi => fi != null).Select(fi => fi!).ToList();

        var byKind = files.GroupBy(f => ShareService.KindOf(f.Name))
            .Select(g => new { kind = g.Key, count = g.Count(), bytes = g.Sum(f => f.Length) })
            .OrderByDescending(x => x.bytes).ToList();

        var largest = files.OrderByDescending(f => f.Length).Take(10)
            .Select(f => new { path = _share.ToRelative(f.FullName), bytes = f.Length }).ToList();

        var stale = files.Where(f => DateTimeOffset.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(365))
            .OrderByDescending(f => f.Length).Take(10)
            .Select(f => new { path = _share.ToRelative(f.FullName), bytes = f.Length, modified = (DateTimeOffset)f.LastWriteTimeUtc }).ToList();

        return new { totalFiles = files.Count, totalBytes = files.Sum(f => f.Length), byKind, largest, stale };
    }

    // ---------- Ask AI (optional LLM) ----------
    public async Task<string> AskAsync(string question, string? scope, CancellationToken ct)
    {
        if (!LlmConfigured)
            return "AI endpoint not configured. Set \"AiEndpoint\" in ionity.config.json (e.g. \"http://localhost:11434\" for Ollama) and restart. All other features work offline.";

        var listing = new StringBuilder();
        try
        {
            foreach (var e in _share.List(scope).Take(150))
                listing.AppendLine($"{(e.IsDir ? "DIR " : "FILE")} {e.Path} {(e.Size >= 0 ? e.Size + "B" : "")} modified {e.Modified:yyyy-MM-dd}");
        }
        catch { }

        var system = "You are the AI assistant inside Ionity Local Drive, a LAN file sharing app. " +
                     "Answer briefly and practically about the user's files. Current folder listing:\n" + listing;

        var endpoint = _cfg.AiEndpoint!.TrimEnd('/');
        var client = _http.CreateClient("ai");
        client.Timeout = TimeSpan.FromSeconds(120);

        // Try OpenAI-compatible /v1/chat/completions first (works for Ollama too), fall back to native Ollama /api/chat.
        var body = JsonSerializer.Serialize(new
        {
            model = _cfg.AiModel ?? "llama3.2",
            messages = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content = question }
            },
            stream = false
        });

        foreach (var path in new[] { "/v1/chat/completions", "/api/chat" })
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint + path)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                if (!string.IsNullOrEmpty(_cfg.AiApiKey))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _cfg.AiApiKey);
                using var resp = await client.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode) continue;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("choices", out var choices))
                    return choices[0].GetProperty("message").GetProperty("content").GetString() ?? "";
                if (doc.RootElement.TryGetProperty("message", out var msg))
                    return msg.GetProperty("content").GetString() ?? "";
            }
            catch (OperationCanceledException) { throw; }
            catch { /* try next shape */ }
        }
        return "Could not reach the AI endpoint at " + endpoint + ". Check that it is running (e.g. `ollama serve`).";
    }
}
