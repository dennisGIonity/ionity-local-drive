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

    public List<SearchHit> Search(string query, string? scope, bool content, int limit = 200)
    {
        query = query.Trim();
        if (query.Length == 0) return new();
        var root = _share.Resolve(scope);
        if (!Directory.Exists(root)) return new();

        var hits = new List<SearchHit>();
        var gate = new object();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };

        // Name matches (files + folders)
        foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", opts))
        {
            var name = Path.GetFileName(entry);
            var score = ScoreName(name, query);
            if (score <= 0) continue;
            var isDir = Directory.Exists(entry);
            long size = -1; DateTimeOffset mod = default;
            try
            {
                if (isDir) { mod = new DirectoryInfo(entry).LastWriteTimeUtc; }
                else { var fi = new FileInfo(entry); size = fi.Length; mod = fi.LastWriteTimeUtc; }
            }
            catch { }
            hits.Add(new SearchHit(name, _share.ToRelative(entry), isDir, size, mod,
                isDir ? "folder" : ShareService.KindOf(name), score, null));
            if (hits.Count >= limit * 3) break;
        }

        // Content matches
        if (content && _cfg.EnableContentSearch)
        {
            var candidates = Directory.EnumerateFiles(root, "*", opts)
                .Where(f => TextExts.Contains(Path.GetExtension(f)))
                .Where(f => { try { return new FileInfo(f).Length <= 4 * 1024 * 1024; } catch { return false; } })
                .Take(20000);

            Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                file =>
                {
                    try
                    {
                        var text = File.ReadAllText(file);
                        var idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                        if (idx < 0) return;
                        var start = Math.Max(0, idx - 60);
                        var len = Math.Min(text.Length - start, 160);
                        var snippet = text.Substring(start, len).ReplaceLineEndings(" ");
                        var fi = new FileInfo(file);
                        var hit = new SearchHit(fi.Name, _share.ToRelative(file), false, fi.Length,
                            fi.LastWriteTimeUtc, ShareService.KindOf(fi.Name), 0.55, snippet);
                        lock (gate) hits.Add(hit);
                    }
                    catch { }
                });
        }

        return hits
            .GroupBy(h => h.Path).Select(g => g.OrderByDescending(h => h.Score).First())
            .OrderByDescending(h => h.Score).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit).ToList();
    }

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
