using IonityLocalDrive.Services.Storage;

namespace IonityLocalDrive.Services;

public record SearchHit(string Name, string Path, bool IsDir, long Size, DateTimeOffset Modified,
    string? Kind, double Score, string? Snippet);

/// <summary>
/// Smart search: exact/substring name matching, fuzzy (subsequence + edit-distance) scoring,
/// and optional content search inside text-like files. Runs parallel over the tree.
/// </summary>
public sealed class SearchService
{
    private readonly ShareService _share;
    private readonly AppConfig _cfg;
    private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt",".md",".log",".json",".xml",".yml",".yaml",".csv",".ini",".cfg",".conf",
        ".cs",".js",".ts",".py",".go",".rs",".java",".c",".cpp",".h",".html",".css",".sh",".ps1",".sql",".bat",".toml"
    };

    public SearchService(ShareService share, AppConfig cfg) { _share = share; _cfg = cfg; }

    public async Task<List<SearchHit>> SearchAsync(string query, string? scope, bool content, int limit = 200, CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length == 0) return new();
        var root = await _share.StatAsync(scope, ct);
        if (root is not { IsDir: true }) return new();

        var hits = new List<SearchHit>();
        var gate = new object();
        var all = new List<StorageItem>();
        var cap = _share.IsCloud ? 50_000 : 200_000;

        // Name matches (files + folders)
        await foreach (var entry in _share.WalkAsync(root.Path, ct))
        {
            all.Add(entry);
            if (all.Count >= cap) break;
            var score = ScoreName(entry.Name, query);
            if (score <= 0 || hits.Count >= limit * 3) continue;
            hits.Add(ToHit(entry, score, null));
        }

        // Content matches
        if (content && _cfg.EnableContentSearch)
        {
            // Google Drive indexes file contents (incl. PDFs and Office docs) — ask it, then keep
            // only hits that live inside the searched folder.
            var serverIds = await _share.Store.FullTextSearchAsync(query, ct);
            if (serverIds != null)
            {
                foreach (var f in all.Where(f => !f.IsDir && f.Id != null && serverIds.Contains(f.Id)))
                    hits.Add(ToHit(f, 0.55, "contains “" + query + "”"));
            }
            else
            {
                var candidates = all
                    .Where(f => !f.IsDir && TextExts.Contains(Path.GetExtension(f.Name)) && f.Size <= 4 * 1024 * 1024)
                    .Take(20000);
                await Parallel.ForEachAsync(candidates,
                    new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
                    async (file, token) =>
                    {
                        try
                        {
                            var text = await _share.ReadTextAsync(file.Path, 4 * 1024 * 1024, token);
                            if (text == null) return;
                            var idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                            if (idx < 0) return;
                            var start = Math.Max(0, idx - 60);
                            var len = Math.Min(text.Length - start, 160);
                            var snippet = text.Substring(start, len).ReplaceLineEndings(" ");
                            lock (gate) hits.Add(ToHit(file, 0.55, snippet));
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                    });
            }
        }

        return hits
            .GroupBy(h => h.Path).Select(g => g.OrderByDescending(h => h.Score).First())
            .OrderByDescending(h => h.Score).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit).ToList();
    }

    private static SearchHit ToHit(StorageItem i, double score, string? snippet) =>
        new(i.Name, i.Path, i.IsDir, i.IsDir ? -1 : i.Size, i.Modified,
            i.IsDir ? "folder" : ShareService.KindOf(i.Name), score, snippet);

    /// <summary>1.0 exact, 0.9 prefix, 0.8 substring, 0.3-0.7 fuzzy subsequence, 0 no match.</summary>
    public static double ScoreName(string name, string query)
    {
        if (name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 1.0;
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0.9;
        if (name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 0.8;

        // fuzzy subsequence: all query chars appear in order
        int qi = 0;
        foreach (var c in name)
        {
            if (qi < query.Length && char.ToLowerInvariant(c) == char.ToLowerInvariant(query[qi])) qi++;
        }
        if (qi == query.Length && query.Length >= 3)
            return 0.3 + 0.4 * (query.Length / (double)Math.Max(name.Length, 1));

        // small typo tolerance for short-ish names
        if (query.Length >= 4 && Math.Abs(name.Length - query.Length) <= 3)
        {
            var stem = Path.GetFileNameWithoutExtension(name);
            if (Levenshtein(stem.ToLowerInvariant(), query.ToLowerInvariant()) <= 2) return 0.6;
        }
        return 0;
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= b.Length; j++)
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }
}
