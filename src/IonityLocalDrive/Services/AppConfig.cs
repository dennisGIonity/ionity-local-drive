using System.Text.Json;
using System.Text.Json.Serialization;

namespace IonityLocalDrive.Services;

public sealed class AppConfig
{
    public string Domain { get; set; } = "ionity.wifi.storage";
    public string MdnsName { get; set; } = "ionity";
    public int HttpsPort { get; set; } = 443;
    public int HttpsFallbackPort { get; set; } = 8443;
    public int HttpPort { get; set; } = 80;
    public int HttpFallbackPort { get; set; } = 8080;
    /// <summary>"GoogleDrive" (default): files live directly in the Google Drive folder below —
    /// nothing is kept or synced locally. "Local": files live in <see cref="StorageRoot"/> on this machine.</summary>
    public string StorageMode { get; set; } = "GoogleDrive";
    public GoogleDriveOptions GoogleDrive { get; set; } = new();
    /// <summary>Local storage folder, used only when StorageMode is "Local".</summary>
    public string StorageRoot { get; set; } = "";
    /// <summary>Optional custom folder for the encrypted vault store. Defaults to ionity-data/vault.</summary>
    public string? VaultRoot { get; set; }
    /// <summary>Optional second path (other disk / NAS) mirrored for redundancy.</summary>
    public string? ReplicaRoot { get; set; }
    public bool EnableMdns { get; set; } = true;
    public bool EnableContentSearch { get; set; } = true;
    public long MaxUploadBytes { get; set; } = 32L * 1024 * 1024 * 1024; // 32 GB
    public int PasteZoneRetentionDays { get; set; } = 30;

    // AI (all optional; app is fully functional offline)
    public string? AiEndpoint { get; set; } // e.g. http://localhost:11434 (Ollama) or OpenAI-compatible base url
    public string? AiModel { get; set; } = "llama3.2";
    public string? AiApiKey { get; set; }

    // Updates. A private repository requires a fine-grained read-only token here or in GITHUB_TOKEN.
    public string UpdateRepository { get; set; } = "Ionity-Global-Pty-Ltd/ionity-local-drive";
    public string? UpdateToken { get; set; }
    public bool AutoInstallUpdates { get; set; } = true;
    public int UpdateHourLocal { get; set; } = 12;

    // Optional connection PIN. Only a salted PBKDF2 hash is persisted.
    public string? PinSalt { get; set; }
    public string? PinHash { get; set; }

    /// <summary>Gate^Flame fleet dashboard served at /gateflame/ by the reverse-proxy
    /// bridge in Api/GateFlameFleetApi.cs. The fleet (Gate^Flame repo, fleet/app.py)
    /// holds its own secrets; nothing Gate^Flame-specific is stored here.</summary>
    public string GateFlameFleetUrl { get; set; } = "http://127.0.0.1:8091";
    /// <summary>SSH-style Wi-Fi pairing: devices join by scanning the cycling code. No certificates needed.</summary>
    public bool RequirePairing { get; set; } = true;
    public string[] AllowedPwaOrigins { get; set; } =
    [
        "https://ionity-global-pty-ltd.github.io",
        "https://refactored-adventure-kmrnvyq.pages.github.io"
    ];

    [JsonIgnore] public bool UseGoogleDrive =>
        string.Equals(StorageMode, "GoogleDrive", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public string BaseDir { get; private set; } = "";
    [JsonIgnore] public string DataDir => Path.Combine(BaseDir, "ionity-data");
    [JsonIgnore] public string CertPath => Path.Combine(DataDir, "ionity-server.pfx");
    [JsonIgnore] public string CaCertPath => Path.Combine(DataDir, "ionity-root-ca.crt");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppConfig Load()
    {
        var baseDir = AppContext.BaseDirectory;
        var cfgPath = Path.Combine(baseDir, "ionity.config.json");
        AppConfig cfg;
        var needsSave = !File.Exists(cfgPath);
        if (File.Exists(cfgPath))
        {
            try
            {
                var raw = File.ReadAllText(cfgPath);
                cfg = JsonSerializer.Deserialize<AppConfig>(raw) ?? new AppConfig();
                // Older configs predate cloud storage: write the new keys so they are visible/editable.
                if (!raw.Contains("\"StorageMode\"", StringComparison.Ordinal)) needsSave = true;
            }
            catch { cfg = new AppConfig(); }
        }
        else cfg = new AppConfig();
        cfg.GoogleDrive ??= new GoogleDriveOptions();

        cfg.BaseDir = baseDir;
        // Migrate old default domains from persisted configs (user-customized names are kept).
        if (cfg.Domain is "ionity.local.home" or "ionity.wifi-drive")
        {
            cfg.Domain = "ionity.wifi.storage";
            try { File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg, JsonOpts)); } catch { }
        }
        if (string.IsNullOrWhiteSpace(cfg.StorageRoot))
            cfg.StorageRoot = Path.Combine(baseDir, "IonityDrive");

        if (!cfg.UseGoogleDrive)
        {
            Directory.CreateDirectory(cfg.StorageRoot);
            Directory.CreateDirectory(Path.Combine(cfg.StorageRoot, "Shared"));
            Directory.CreateDirectory(Path.Combine(cfg.StorageRoot, "PasteZone"));
        }
        Directory.CreateDirectory(cfg.DataDir);

        if (needsSave)
        {
            try { File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg, JsonOpts)); } catch { /* read-only media */ }
        }
        return cfg;
    }

    public void Save()
    {
        var cfgPath = Path.Combine(BaseDir, "ionity.config.json");
        try { File.WriteAllText(cfgPath, JsonSerializer.Serialize(this, JsonOpts)); } catch { }
    }
}

/// <summary>Google Drive storage settings (StorageMode = "GoogleDrive").</summary>
public sealed class GoogleDriveOptions
{
    /// <summary>The Drive folder the app runs from — the id in its URL
    /// (drive.google.com/drive/folders/&lt;id&gt;). Default: the Ionity "Offline_Server" folder.</summary>
    public string FolderId { get; set; } = "1FPglU6NBZIm-KKR-Nal_mx5owEMXV-1C";
    /// <summary>OAuth "Desktop app" client JSON, needed once for --google-login.
    /// Default: ionity-data/google-oauth-client.json. Keep it in E:\.claude\_vault.</summary>
    public string? ClientSecretPath { get; set; }
    /// <summary>Where the sign-in token is stored. Default: ionity-data/google-drive-token.json.</summary>
    public string? TokenPath { get; set; }
    /// <summary>Optional e-mail pre-filled on the Google sign-in page.</summary>
    public string? LoginHint { get; set; }
    /// <summary>Alternative to OAuth: a service-account key JSON (folder must be shared with it;
    /// uploads need a Workspace shared drive because service accounts have no storage quota).</summary>
    public string? ServiceAccountKeyPath { get; set; }
    /// <summary>Workspace domain-wide delegation: user the service account acts as.</summary>
    public string? ImpersonateUser { get; set; }
    /// <summary>How long folder listings are cached (seconds).</summary>
    public int CacheSeconds { get; set; } = 20;
    /// <summary>How often changes made directly in Google Drive are picked up (seconds, 0 = off).</summary>
    public int ChangePollSeconds { get; set; } = 30;
}
