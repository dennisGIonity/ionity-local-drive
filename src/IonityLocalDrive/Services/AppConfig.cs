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
        if (File.Exists(cfgPath))
        {
            try { cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(cfgPath)) ?? new AppConfig(); }
            catch { cfg = new AppConfig(); }
        }
        else cfg = new AppConfig();

        cfg.BaseDir = baseDir;
        // Migrate old default domains from persisted configs (user-customized names are kept).
        if (cfg.Domain is "ionity.local.home" or "ionity.wifi-drive")
        {
            cfg.Domain = "ionity.wifi.storage";
            try { File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg, JsonOpts)); } catch { }
        }
        if (string.IsNullOrWhiteSpace(cfg.StorageRoot))
            cfg.StorageRoot = Path.Combine(baseDir, "IonityDrive");

        Directory.CreateDirectory(cfg.StorageRoot);
        Directory.CreateDirectory(Path.Combine(cfg.StorageRoot, "Shared"));
        Directory.CreateDirectory(Path.Combine(cfg.StorageRoot, "PasteZone"));
        Directory.CreateDirectory(cfg.DataDir);

        if (!File.Exists(cfgPath))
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
