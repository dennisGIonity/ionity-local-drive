using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace IonityLocalDrive.Services.Storage;

/// <summary>
/// The drive can run from either of two places, switchable at any time without a restart:
///   • Cloud — a Google Drive folder, read and written live through the Drive API
///   • Local — a folder on this machine (StorageRoot)
/// Both settings are kept in ionity.config.json; switching only changes which one is active.
/// Nothing is copied between them — each keeps its own files.
/// </summary>
public sealed class StorageManager
{
    private readonly AppConfig _cfg;
    private readonly HttpClient _driveHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.All
    }) { Timeout = Timeout.InfiniteTimeSpan }; // big uploads/downloads; calls are cancelled per request
    private readonly object _gate = new();
    private (string Url, Task<bool> Completion)? _login;
    private string? _loginLog;

    public StorageManager(AppConfig cfg, IStorageBackend initial)
    {
        _cfg = cfg;
        Backend = new SwitchableStorage(initial);
    }

    public SwitchableStorage Backend { get; }
    public IStorageBackend Current => Backend.Current;
    public GoogleAuth NewAuth() => new(_cfg, new HttpClient { Timeout = TimeSpan.FromSeconds(30) });

    /// <summary>Raised after the active location changes.</summary>
    public event Action? Switched;

    public static LocalStorageBackend CreateLocal(AppConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.StorageRoot)) cfg.StorageRoot = Path.Combine(cfg.BaseDir, "IonityDrive");
        var local = new LocalStorageBackend(cfg.StorageRoot);
        Directory.CreateDirectory(Path.Combine(cfg.StorageRoot, "Shared"));
        Directory.CreateDirectory(Path.Combine(cfg.StorageRoot, "PasteZone"));
        return local;
    }

    /// <summary>Signs in (if possible) and verifies the Drive folder. Throws with a readable message on failure.</summary>
    public async Task<(GoogleDriveBackend Drive, string FolderName, bool CanAdd)> CreateCloudAsync(CancellationToken ct)
    {
        var auth = NewAuth();
        if (!auth.HasCredentials)
            throw new InvalidOperationException("Not signed in to Google Drive yet. Use \"Sign in to Google\" first.");
        var drive = new GoogleDriveBackend(_cfg, auth, _driveHttp);
        var (name, canAdd) = await drive.VerifyAsync(ct);
        return (drive, name, canAdd);
    }

    /// <summary>Make "GoogleDrive" or "Local" the active location (and optionally change its folder).</summary>
    public async Task<object> SwitchAsync(string mode, string? localPath, string? folder, CancellationToken ct)
    {
        var cloud = mode.Equals("GoogleDrive", StringComparison.OrdinalIgnoreCase) || mode.Equals("cloud", StringComparison.OrdinalIgnoreCase);
        if (!cloud && !mode.Equals("Local", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Storage mode must be \"GoogleDrive\" or \"Local\".");

        IStorageBackend next;
        string? note = null;
        if (cloud)
        {
            var oldFolder = _cfg.GoogleDrive.FolderId;
            if (!string.IsNullOrWhiteSpace(folder)) _cfg.GoogleDrive.FolderId = ParseFolderId(folder);
            try
            {
                var (drive, name, canAdd) = await CreateCloudAsync(ct);
                next = drive;
                note = canAdd ? $"Google Drive folder \"{name}\"" : $"Google Drive folder \"{name}\" (read-only for this account)";
            }
            catch (FileNotFoundException)
            {
                _cfg.GoogleDrive.FolderId = oldFolder;
                throw new InvalidOperationException("That Google Drive folder was not found, or this Google account can't open it.");
            }
            catch { _cfg.GoogleDrive.FolderId = oldFolder; throw; }
            _cfg.StorageMode = "GoogleDrive";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                if (!Path.IsPathFullyQualified(localPath))
                    throw new ArgumentException("Give a full folder path, e.g. E:\\IonityDrive or /srv/ionity.");
                _cfg.StorageRoot = Path.GetFullPath(localPath);
            }
            next = CreateLocal(_cfg);
            _cfg.StorageMode = "Local";
            note = "local folder " + _cfg.StorageRoot;
        }

        Backend.Swap(next);
        _cfg.Save();
        Switched?.Invoke();
        return Status(note);
    }

    public static string ParseFolderId(string input)
    {
        input = input.Trim();
        var m = Regex.Match(input, @"/folders/([A-Za-z0-9_-]{10,})");
        if (m.Success) return m.Groups[1].Value;
        m = Regex.Match(input, @"[?&]id=([A-Za-z0-9_-]{10,})");
        if (m.Success) return m.Groups[1].Value;
        if (Regex.IsMatch(input, @"^[A-Za-z0-9_-]{10,}$")) return input;
        throw new ArgumentException("Paste a Google Drive folder link or folder id.");
    }

    public object Status(string? note = null)
    {
        var auth = NewAuth();
        var login = _login;
        return new
        {
            mode = Current.Mode,
            active = Current.DisplayRoot,
            note,
            local = new { path = string.IsNullOrWhiteSpace(_cfg.StorageRoot) ? Path.Combine(_cfg.BaseDir, "IonityDrive") : _cfg.StorageRoot },
            cloud = new
            {
                folderId = _cfg.GoogleDrive.FolderId,
                url = "https://drive.google.com/drive/folders/" + _cfg.GoogleDrive.FolderId,
                signedIn = auth.HasCredentials,
                account = auth.Describe(),
                clientConfigured = File.Exists(GoogleAuth.ClientSecretPath(_cfg)) || auth.UsesServiceAccount,
                loginInProgress = login is { Completion.IsCompleted: false },
                loginMessage = _loginLog
            }
        };
    }

    /// <summary>Starts Google sign-in on the host. Returns the Google URL for the host's browser.</summary>
    public string StartLogin()
    {
        lock (_gate)
        {
            if (_login is { Completion.IsCompleted: false } running) return running.Url;
            var log = new StringWriter();
            var login = GoogleAuth.BeginLogin(_cfg, log, CancellationToken.None);
            if (login == null)
                throw new InvalidOperationException("Upload the Google OAuth client file (Desktop app JSON) first.");
            _login = login;
            _loginLog = null;
            _ = login.Value.Completion.ContinueWith(t =>
                _loginLog = t.IsCompletedSuccessfully && t.Result ? "Signed in." : log.ToString().Trim(), TaskScheduler.Default);
            return login.Value.Url;
        }
    }

    /// <summary>Stores an uploaded OAuth "Desktop app" client JSON after validating it.</summary>
    public async Task SaveClientSecretAsync(Stream json, CancellationToken ct)
    {
        using var reader = new StreamReader(json);
        var text = await reader.ReadToEndAsync(ct);
        if (text.Length > 64 * 1024) throw new ArgumentException("That file is too large to be an OAuth client JSON.");
        JsonNode? node;
        try { node = JsonNode.Parse(text); } catch { throw new ArgumentException("That is not a JSON file."); }
        var inner = node?["installed"] ?? node?["web"];
        if (inner?["client_id"] == null)
            throw new ArgumentException("This JSON has no OAuth client_id. Download the \"Desktop app\" OAuth client from Google Cloud → Credentials.");
        var path = GoogleAuth.ClientSecretPath(_cfg);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text, ct);
    }
}

/// <summary>Stable IStorageBackend handed to every service; forwards to whichever location is active.</summary>
public sealed class SwitchableStorage : IStorageBackend
{
    private volatile IStorageBackend _current;
    public SwitchableStorage(IStorageBackend initial) => _current = initial;
    public IStorageBackend Current => _current;
    public void Swap(IStorageBackend next) => _current = next;

    public string Mode => _current.Mode;
    public string DisplayRoot => _current.DisplayRoot;
    public string? LocalRoot => _current.LocalRoot;
    public string? ToLocalPath(string path) => _current.ToLocalPath(path);
    public Task<StorageItem?> StatAsync(string path, CancellationToken ct = default) => _current.StatAsync(path, ct);
    public Task<IReadOnlyList<StorageItem>> ListAsync(string path, CancellationToken ct = default) => _current.ListAsync(path, ct);
    public IAsyncEnumerable<StorageItem> WalkAsync(string path, CancellationToken ct = default) => _current.WalkAsync(path, ct);
    public Task<Stream> OpenReadAsync(string path, long from = 0, long? to = null, CancellationToken ct = default) => _current.OpenReadAsync(path, from, to, ct);
    public Task WriteAsync(string path, Stream content, DateTimeOffset? modified = null, CancellationToken ct = default) => _current.WriteAsync(path, content, modified, ct);
    public Task CreateFolderAsync(string path, CancellationToken ct = default) => _current.CreateFolderAsync(path, ct);
    public Task DeleteAsync(string path, CancellationToken ct = default) => _current.DeleteAsync(path, ct);
    public Task MoveAsync(string source, string destination, CancellationToken ct = default) => _current.MoveAsync(source, destination, ct);
    public Task CopyAsync(string source, string destination, CancellationToken ct = default) => _current.CopyAsync(source, destination, ct);
    public Task<(long? Total, long? Free)> CapacityAsync(CancellationToken ct = default) => _current.CapacityAsync(ct);
    public Task<IReadOnlyCollection<string>?> FullTextSearchAsync(string text, CancellationToken ct = default) => _current.FullTextSearchAsync(text, ct);
}
