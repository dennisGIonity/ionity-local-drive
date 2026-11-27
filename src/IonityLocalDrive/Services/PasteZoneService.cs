using System.Text.Json;

namespace IonityLocalDrive.Services;

public record PasteItem(string Id, string Type, string? Text, string? FilePath, string? FileName,
    long Size, string Device, DateTimeOffset At);

/// <summary>
/// PasteZone: a shared drop-zone / clipboard every device on the Wi-Fi can paste text and
/// files into. Items are persisted under {root}/PasteZone and broadcast live over SSE.
/// </summary>
public sealed class PasteZoneService
{
    private readonly AppConfig _cfg;
    private readonly ShareService _share;
    private readonly EventBus _bus;
    private readonly object _gate = new();
    private List<PasteItem> _items = new();

    private string IndexPath => Path.Combine(_cfg.DataDir, "pastezone.json");

    public PasteZoneService(AppConfig cfg, ShareService share, EventBus bus)
    {
        _cfg = cfg; _share = share; _bus = bus;
        Load();
        Prune();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(IndexPath))
                _items = JsonSerializer.Deserialize<List<PasteItem>>(File.ReadAllText(IndexPath)) ?? new();
        }
        catch { _items = new(); }
        // Drop entries whose backing file vanished (checked against the active storage backend)
        _items = _items.Where(i => i.Type == "text" || (i.FilePath != null && FileExists(i.FilePath))).ToList();
    }

    private bool FileExists(string rel)
    {
        try { return _share.StatAsync(rel).GetAwaiter().GetResult() != null; }
        catch { return true; } // offline / transient error: keep the entry
    }

    private void Persist()
    {
        try { File.WriteAllText(IndexPath, JsonSerializer.Serialize(_items)); } catch { }
    }

    private void Prune()
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-_cfg.PasteZoneRetentionDays);
        lock (_gate)
        {
            _items.RemoveAll(i => i.At < cutoff);
            Persist();
        }
    }

    public List<PasteItem> All()
    {
        lock (_gate) return _items.OrderByDescending(i => i.At).ToList();
    }

    public PasteItem AddText(string text, string device)
    {
        var item = new PasteItem(Guid.NewGuid().ToString("N")[..12], "text", text, null, null,
            text.Length, device, DateTimeOffset.UtcNow);
        lock (_gate) { _items.Add(item); Persist(); }
        _bus.Publish("paste-added", item);
        return item;
    }

    public async Task<PasteItem> AddFileAsync(string fileName, Stream content, string device, CancellationToken ct)
    {
        var rel = await _share.SaveUploadAsync("PasteZone", fileName, content, ct);
        var size = (await _share.StatAsync(rel, ct))?.Size ?? 0;
        var item = new PasteItem(Guid.NewGuid().ToString("N")[..12], "file", null, rel,
            Path.GetFileName(rel), size, device, DateTimeOffset.UtcNow);
        lock (_gate) { _items.Add(item); Persist(); }
        _bus.Publish("paste-added", item);
        return item;
    }

    public bool Remove(string id)
    {
        PasteItem? item;
        lock (_gate)
        {
            item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null) return false;
            _items.Remove(item);
            Persist();
        }
        if (item.FilePath != null)
        {
            try { _share.DeleteAsync(item.FilePath).GetAwaiter().GetResult(); } catch { }
        }
        _bus.Publish("paste-removed", new { id });
        return true;
    }
}
