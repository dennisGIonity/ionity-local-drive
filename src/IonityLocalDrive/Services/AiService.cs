using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IonityLocalDrive.Services;

public record DuplicateGroup(string Hash, long Size, List<string> Paths);
public record TagResult(string Path, string[] Tags);
public record SecretFinding(string Path, Dictionary<string, int> Hits, string Severity);
public record MovePlan(string From, string To);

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

    // ---------- Sensitive-data scanner (offline, security-focused) ----------
    private static readonly (string Name, Regex Rx, int Weight)[] SecretRules =
    {
        ("private-key", new Regex(@"-----BEGIN (?:RSA |EC |OPENSSH |PGP )?PRIVATE KEY-----", RegexOptions.Compiled), 5),
        ("aws-access-key", new Regex(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled), 5),
        ("google-api-key", new Regex(@"\bAIza[0-9A-Za-z\-_]{35}\b", RegexOptions.Compiled), 5),
        ("slack-token", new Regex(@"\bxox[baprs]-[0-9A-Za-z-]{10,}\b", RegexOptions.Compiled), 5),
        ("bearer-jwt", new Regex(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b", RegexOptions.Compiled), 4),
        ("password-assignment", new Regex(@"(?i)\b(pass(word)?|secret|api[_-]?key|token)\b\s*[:=]\s*[""']?[^\s""']{6,}", RegexOptions.Compiled), 3),
        ("credit-card", new Regex(@"\b(?:\d[ -]*?){13,16}\b", RegexOptions.Compiled), 3),
        ("email", new Regex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled), 1),
    };

    /// <summary>Scans text-like files for exposed secrets/PII entirely offline. Helps catch leaks before sharing.</summary>
    public List<SecretFinding> ScanSecrets(string? scope)
    {
        var root = _share.Resolve(scope);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var findings = new List<SecretFinding>();
        var gate = new object();
        var files = Directory.EnumerateFiles(root, "*", opts)
            .Where(f => { var k = ShareService.KindOf(Path.GetFileName(f)); return k is "text" or "code"; })
            .Take(4000);

        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, f =>
        {
            try
            {
                var fi = new FileInfo(f);
                if (fi.Length == 0 || fi.Length > 4L * 1024 * 1024) return; // skip empty/huge
                var text = File.ReadAllText(f);
                var hits = new Dictionary<string, int>();
                var score = 0;
                foreach (var (name, rx, weight) in SecretRules)
                {
                    var c = rx.Matches(text).Count;
                    if (c <= 0) continue;
                    hits[name] = c;
                    score += weight * Math.Min(c, 5);
                }
                if (hits.Count == 0) return;
                var severity = score >= 8 ? "high" : score >= 4 ? "medium" : "low";
                lock (gate) findings.Add(new SecretFinding(_share.ToRelative(f), hits, severity));
            }
            catch { }
        });
        return findings
            .OrderByDescending(x => x.Severity == "high").ThenByDescending(x => x.Severity == "medium")
            .ThenByDescending(x => x.Hits.Values.Sum())
            .Take(200).ToList();
    }

    // ---------- Smart organizer (proposes & applies type-based foldering) ----------
    private static string FolderForKind(string kind) => kind switch
    {
        "image" => "Images", "video" => "Videos", "audio" => "Audio", "pdf" => "Documents",
        "doc" => "Documents", "sheet" => "Spreadsheets", "slides" => "Presentations",
        "archive" => "Archives", "text" => "Text", "code" => "Code", "app" => "Installers",
        _ => "Other"
    };

    /// <summary>Proposes moving loose files in a folder into per-type subfolders (Images/, Documents/, …).</summary>
    public List<MovePlan> OrganizePlan(string? scope)
    {
        var dir = _share.Resolve(scope);
        var plans = new List<MovePlan>();
        if (!Directory.Exists(dir)) return plans;
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(f);
            var folder = FolderForKind(ShareService.KindOf(name));
            var rel = _share.ToRelative(f);
            var scopeRel = _share.ToRelative(dir);
            var target = (string.IsNullOrEmpty(scopeRel) ? "" : scopeRel + "/") + folder + "/" + name;
            if (rel != target) plans.Add(new MovePlan(rel, target));
        }
        return plans.OrderBy(p => p.To, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Applies a proposed organization, moving each file into its type subfolder.</summary>
    public int ApplyOrganize(string? scope)
    {
        var moved = 0;
        foreach (var plan in OrganizePlan(scope))
        {
            try
            {
                var from = _share.Resolve(plan.From);
                var to = _share.Resolve(plan.To);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (File.Exists(to)) continue; // never clobber
                File.Move(from, to);
                moved++;
            }
            catch { }
        }
        return moved;
    }

    // ---------- Extractive summary (offline, no LLM) ----------
    /// <summary>Frequency-based extractive summary of a text/code file — top sentences, no network.</summary>
    public object Summarize(string relPath, int maxSentences = 5)
    {
        var full = _share.Resolve(relPath);
        if (!File.Exists(full)) throw new FileNotFoundException(relPath);
        if (ShareService.KindOf(Path.GetFileName(full)) is not ("text" or "code" or "doc"))
            return new { summary = "", note = "Summarize works on text-like files (.txt, .md, .log, code, …)." };

        var text = File.ReadAllText(full);
        if (text.Length > 400_000) text = text[..400_000];

        var sentences = Regex.Split(text, @"(?<=[.!?])\s+|\r?\n\r?\n")
            .Select(s => s.Trim()).Where(s => s.Length is > 20 and < 600).Distinct().ToList();
        if (sentences.Count == 0) return new { summary = text.Trim()[..Math.Min(500, text.Trim().Length)], note = "" };

        var stop = new HashSet<string>("the a an and or of to in is are for on with this that it be as at by from your you we our".Split(' '));
        var freq = new Dictionary<string, int>();
        foreach (Match m in Regex.Matches(text.ToLowerInvariant(), @"[a-z][a-z0-9']{2,}"))
            if (!stop.Contains(m.Value)) freq[m.Value] = freq.GetValueOrDefault(m.Value) + 1;

        var ranked = sentences
            .Select((s, i) => (s, i, score: Regex.Matches(s.ToLowerInvariant(), @"[a-z][a-z0-9']{2,}")
                .Sum(w => freq.GetValueOrDefault(w.Value)) / Math.Max(1.0, s.Length / 12.0)))
            .OrderByDescending(x => x.score).Take(maxSentences)
            .OrderBy(x => x.i).Select(x => x.s).ToList();

        return new { summary = string.Join(" ", ranked), sentences = ranked.Count, note = "" };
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
