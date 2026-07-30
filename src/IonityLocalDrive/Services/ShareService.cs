using System.IO.Compression;

namespace IonityLocalDrive.Services;

public record FileEntry(string Name, string Path, bool IsDir, long Size, DateTimeOffset Modified, string? Kind);

/// <summary>
/// All filesystem access goes through this service. Every relative path is resolved and
/// verified to stay inside the storage root (blocks ../ traversal, absolute paths, etc.).
/// Writes are atomic (temp file + move) and mirrored to the replica root when configured.
/// </summary>
public sealed class ShareService
{
    private readonly AppConfig _cfg;
    private readonly EventBus _bus;
    private readonly ReplicaService _replica;

    public ShareService(AppConfig cfg, EventBus bus, ReplicaService replica)
    { _cfg = cfg; _bus = bus; _replica = replica; }

    public string Root => _cfg.StorageRoot;

    /// <summary>Resolve a client-supplied relative path safely inside the root.</summary>
    public string Resolve(string? relative)
    {
        relative ??= "";
        relative = relative.Replace('\\', '/').TrimStart('/');
        var full = Path.GetFullPath(Path.Combine(Root, relative));
        var rootFull = Path.GetFullPath(Root);
        if (!full.StartsWith(rootFull, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Path escapes the share root.");
        return full;
    }

    public string ToRelative(string full)
    {
        var rel = Path.GetRelativePath(Root, full).Replace('\\', '/');
        return rel == "." ? "" : rel;
    }

    public IEnumerable<FileEntry> List(string? relative)
    {
        var dir = Resolve(relative);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(relative);
        foreach (var d in Directory.EnumerateDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var di = new DirectoryInfo(d);
            yield return new FileEntry(di.Name, ToRelative(d), true, -1, di.LastWriteTimeUtc, "folder");
        }
        foreach (var f in Directory.EnumerateFiles(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var fi = new FileInfo(f);
            yield return new FileEntry(fi.Name, ToRelative(f), false, fi.Length, fi.LastWriteTimeUtc, KindOf(fi.Name));
        }
    }

    public static string KindOf(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" or ".ico" or ".avif" => "image",
            ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" => "video",
            ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".aac" => "audio",
            ".pdf" => "pdf",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".xz" => "archive",
            ".txt" or ".md" or ".log" or ".json" or ".xml" or ".yml" or ".yaml" or ".csv" or ".ini" or ".cfg" or ".conf" => "text",
            ".doc" or ".docx" or ".odt" or ".rtf" => "doc",
            ".xls" or ".xlsx" or ".ods" => "sheet",
            ".ppt" or ".pptx" or ".odp" => "slides",
            ".cs" or ".js" or ".ts" or ".py" or ".go" or ".rs" or ".java" or ".c" or ".cpp" or ".h" or ".html" or ".css" or ".sh" or ".ps1" or ".sql" => "code",
            ".exe" or ".msi" or ".apk" or ".deb" or ".rpm" or ".appimage" => "app",
            _ => "file"
        };
    }

    public void CreateFolder(string relative)
    {
        var full = Resolve(relative);
        Directory.CreateDirectory(full);
        _replica.MirrorCreateFolder(ToRelative(full));
        Changed(Path.GetDirectoryName(ToRelative(full)) ?? "");
    }

    public async Task<string> SaveUploadAsync(string? dirRelative, string fileName, Stream content, CancellationToken ct, bool overwrite = false)
    {
        // Folder uploads send relative paths ("Photos/2024/img.jpg") — sanitize each segment.
        var segments = fileName.Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s != "." && s != "..")
            .Select(SanitizeName)
            .Where(s => s.Length > 0)
            .ToArray();
        if (segments.Length == 0) throw new ArgumentException("Empty file name.");
        fileName = segments[^1];
        var dir = Resolve(dirRelative);
        if (segments.Length > 1)
            dir = Path.Combine([dir, .. segments[..^1]]);
        Directory.CreateDirectory(dir);
        var desired = Path.Combine(dir, fileName);
        var target = overwrite ? desired : UniquePath(desired);
        var tmp = target + ".ionity-part";
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
                await content.CopyToAsync(fs, ct);
            File.Move(tmp, target, overwrite);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
        var rel = ToRelative(target);
        _replica.MirrorFile(rel);
        Changed(dirRelative ?? "");
        return rel;
    }

    public void Rename(string relative, string newName)
    {
        newName = SanitizeName(newName);
        var full = Resolve(relative);
        var target = Path.Combine(Path.GetDirectoryName(full)!, newName);
        if (File.Exists(full)) File.Move(full, target);
        else if (Directory.Exists(full)) Directory.Move(full, target);
        else throw new FileNotFoundException(relative);
        _replica.MirrorRename(relative, ToRelative(target));
        Changed(Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "");
    }

    public void Delete(string relative)
    {
        var full = Resolve(relative);
        if (string.Equals(Path.GetFullPath(full), Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Cannot delete the root.");
        if (File.Exists(full)) File.Delete(full);
        else if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        _replica.MirrorDelete(relative);
        Changed(Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "");
    }

    public string CopyOrMove(string srcRelative, string destDirRelative, bool move)
    {
        var src = Resolve(srcRelative);
        var destDir = Resolve(destDirRelative);
        Directory.CreateDirectory(destDir);
        var target = UniquePath(Path.Combine(destDir, Path.GetFileName(src.TrimEnd('/', '\\'))));

        if (File.Exists(src))
        {
            if (move) File.Move(src, target);
            else File.Copy(src, target);
        }
        else if (Directory.Exists(src))
        {
            if (Path.GetFullPath(target).StartsWith(Path.GetFullPath(src) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cannot copy a folder into itself.");
            if (move) Directory.Move(src, target);
            else CopyDirectory(src, target);
        }
        else throw new FileNotFoundException(srcRelative);

        var rel = ToRelative(target);
        if (move) _replica.MirrorRename(srcRelative, rel);
        else _replica.MirrorPath(rel);
        Changed(destDirRelative);
        if (move) Changed(Path.GetDirectoryName(srcRelative)?.Replace('\\', '/') ?? "");
        return rel;
    }

    private static void CopyDirectory(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(src))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
        foreach (var d in Directory.EnumerateDirectories(src))
            CopyDirectory(d, Path.Combine(dest, Path.GetFileName(d)));
    }

    public async Task WriteTextAsync(string relative, string content, CancellationToken ct)
    {
        var full = Resolve(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".ionity-part";
        await File.WriteAllTextAsync(tmp, content, ct);
        File.Move(tmp, full, overwrite: true);
        _replica.MirrorFile(ToRelative(full));
        Changed(Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "");
    }

    public void ZipTo(string relative, Stream output)
    {
        var full = Resolve(relative);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        if (File.Exists(full))
        {
            zip.CreateEntryFromFile(full, Path.GetFileName(full), CompressionLevel.Fastest);
            return;
        }
        var baseName = Path.GetFileName(full.TrimEnd('/', '\\'));
        foreach (var f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
        {
            var entryName = baseName + "/" + Path.GetRelativePath(full, f).Replace('\\', '/');
            zip.CreateEntryFromFile(f, entryName, CompressionLevel.Fastest);
        }
    }

    public (long files, long folders, long bytes) Stats()
    {
        long files = 0, folders = 0, bytes = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            { files++; try { bytes += new FileInfo(f).Length; } catch { } }
            folders = Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories).LongCount();
        }
        catch { }
        return (files, folders, bytes);
    }

    public static string SanitizeName(string name)
    {
        name = Path.GetFileName(name.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") name = "unnamed";
        return name;
    }

    public static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    private void Changed(string dirRelative) =>
        _bus.Publish("fs-changed", new { dir = dirRelative.Replace('\\', '/') });
}
