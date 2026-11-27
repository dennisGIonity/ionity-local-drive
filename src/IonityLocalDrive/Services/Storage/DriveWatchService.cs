namespace IonityLocalDrive.Services.Storage;

/// <summary>
/// Watches the Google Drive change feed so files added, renamed or removed directly in
/// Google Drive (web, phone app, Drive for desktop) appear on every connected device
/// without a manual refresh. Idles while the local folder is the active location.
/// </summary>
public sealed class DriveWatchService : BackgroundService
{
    private readonly StorageManager _storage;
    private readonly AppConfig _cfg;
    private readonly ShareService _share;
    private readonly ILogger<DriveWatchService> _log;

    public DriveWatchService(StorageManager storage, AppConfig cfg, ShareService share, ILogger<DriveWatchService> log)
    { _storage = storage; _cfg = cfg; _share = share; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (_cfg.GoogleDrive.ChangePollSeconds <= 0) return;
        var interval = TimeSpan.FromSeconds(Math.Max(10, _cfg.GoogleDrive.ChangePollSeconds));
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Only while the cloud folder is the active location (it can be switched at runtime).
                if (_storage.Current is not GoogleDriveBackend drive) { failures = 0; await Task.Delay(interval, ct); continue; }
                foreach (var dir in await drive.PollChangesAsync(ct))
                    _share.Changed(dir);
                if (failures > 0) _log.LogInformation("Google Drive reachable again.");
                failures = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (failures++ == 0) _log.LogWarning("Google Drive change check failed: {m}", ex.Message);
            }
            try { await Task.Delay(failures > 0 ? interval * Math.Min(failures + 1, 10) : interval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}
