using System.Threading.Channels;

namespace IonityLocalDrive.Services;

/// <summary>
/// Redundancy: mirrors every change to an optional second root (another disk / USB / NAS path).
/// Mirroring is queued on a background worker so the UI never waits for the copy,
/// and a periodic full sync heals any drift (e.g. replica was offline for a while).
/// </summary>
public sealed class ReplicaService : BackgroundService
{
    private readonly AppConfig _cfg;
    private readonly ILogger<ReplicaService> _log;
    private readonly Channel<Action> _queue = Channel.CreateUnbounded<Action>();

    public ReplicaService(AppConfig cfg, ILogger<ReplicaService> log) { _cfg = cfg; _log = log; }

    public bool Enabled => !_cfg.UseGoogleDrive && !string.IsNullOrWhiteSpace(_cfg.ReplicaRoot);

    private string? Map(string relative)
    {
        if (!Enabled) return null;
        var full = Path.GetFullPath(Path.Combine(_cfg.ReplicaRoot!, relative.Replace('\\', '/').TrimStart('/')));
        if (!full.StartsWith(Path.GetFullPath(_cfg.ReplicaRoot!), StringComparison.OrdinalIgnoreCase)) return null;
        return full;
    }

    public void MirrorFile(string relative) => Enqueue(() =>
    {
        var dest = Map(relative); if (dest == null) return;
        var src = Path.Combine(_cfg.StorageRoot, relative);
        if (!File.Exists(src)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(src, dest + ".part", overwrite: true);
        File.Move(dest + ".part", dest, overwrite: true);
    });

    public void MirrorPath(string relative) => Enqueue(() =>
    {
        var src = Path.Combine(_cfg.StorageRoot, relative);
        if (File.Exists(src)) { MirrorFileNow(relative); return; }
        if (!Directory.Exists(src)) return;
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            MirrorFileNow(Path.GetRelativePath(_cfg.StorageRoot, f));
    });

    public void MirrorCreateFolder(string relative) => Enqueue(() =>
    {
        var dest = Map(relative); if (dest != null) Directory.CreateDirectory(dest);
    });

    public void MirrorRename(string oldRel, string newRel) => Enqueue(() =>
    {
        var oldDest = Map(oldRel); var newDest = Map(newRel);
        if (oldDest == null || newDest == null) return;
        try
        {
            if (File.Exists(oldDest)) { Directory.CreateDirectory(Path.GetDirectoryName(newDest)!); File.Move(oldDest, newDest, true); }
            else if (Directory.Exists(oldDest)) Directory.Move(oldDest, newDest);
            else MirrorPathNow(newRel); // replica didn't have it — copy fresh
        }
        catch (Exception ex) { _log.LogWarning("Replica rename failed: {m}", ex.Message); }
    });

    public void MirrorDelete(string relative) => Enqueue(() =>
    {
        var dest = Map(relative); if (dest == null) return;
        try
        {
            if (File.Exists(dest)) File.Delete(dest);
            else if (Directory.Exists(dest)) Directory.Delete(dest, true);
        }
        catch (Exception ex) { _log.LogWarning("Replica delete failed: {m}", ex.Message); }
    });

    private void MirrorFileNow(string relative)
    {
        var dest = Map(relative); if (dest == null) return;
        var src = Path.Combine(_cfg.StorageRoot, relative);
        if (!File.Exists(src)) return;
        var si = new FileInfo(src); var di = new FileInfo(dest);
        if (di.Exists && di.Length == si.Length && di.LastWriteTimeUtc >= si.LastWriteTimeUtc) return;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(src, dest + ".part", true);
        File.Move(dest + ".part", dest, true);
    }

    private void MirrorPathNow(string relative)
    {
        var src = Path.Combine(_cfg.StorageRoot, relative);
        if (File.Exists(src)) MirrorFileNow(relative);
        else if (Directory.Exists(src))
            foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
                MirrorFileNow(Path.GetRelativePath(_cfg.StorageRoot, f));
    }

    private void Enqueue(Action work)
    {
        if (Enabled) _queue.Writer.TryWrite(work);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        _log.LogInformation("Replica mirroring enabled → {root}", _cfg.ReplicaRoot);
        Directory.CreateDirectory(_cfg.ReplicaRoot!);

        var healTimer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        var healTask = Task.Run(async () =>
        {
            while (await healTimer.WaitForNextTickAsync(ct))
                Enqueue(() => MirrorPathNow(""));
        }, ct);

        Enqueue(() => MirrorPathNow("")); // initial full sync

        await foreach (var work in _queue.Reader.ReadAllAsync(ct))
        {
            try { work(); }
            catch (Exception ex) { _log.LogWarning("Replica op failed: {m}", ex.Message); }
        }
    }
}
