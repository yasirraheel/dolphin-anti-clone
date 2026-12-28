using System.Text.Json.Serialization;

namespace AntiDetect.App.Models;

public sealed class ProxyConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("protocol")]
    public string Protocol { get; set; } = "http";

    [JsonPropertyName("host")]
    public string Host { get; set; } = "";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 8080;

    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    [JsonPropertyName("password")]
    public string Password { get; set; } = "";

    [JsonPropertyName("country")]
    public string Country { get; set; } = "";

    [JsonPropertyName("changeIpUrl")]
    public string ChangeIpUrl { get; set; } = "";

    // Raw Surfshark / WireGuard .conf content when Protocol == "wireguard" (NEVER sent plaintext to server)
    [JsonPropertyName("wireGuardConfig")]
    public string WireGuardConfig { get; set; } = "";

    // Client-side AES-256-GCM encrypted WireGuard .conf blob for cross-PC cloud sync
    [JsonPropertyName("wireguardEncrypted")]
    public string WireGuardEncrypted { get; set; } = "";

    [JsonPropertyName("isShared")]
    public bool IsShared { get; set; }

    [JsonPropertyName("isOwner")]
    public bool IsOwner { get; set; } = true;

    public string ToServerArg()
    {
        if (string.Equals(Protocol, "wireguard", StringComparison.OrdinalIgnoreCase))
            return "";
        if (string.IsNullOrWhiteSpace(Host)) return "";
        var scheme = string.IsNullOrWhiteSpace(Protocol) ? "http" : Protocol.ToLowerInvariant();
        return $"{scheme}://{Host.Trim()}:{Port}";
    }
}

public sealed class BrowserProfile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonPropertyName("name")]
    public string Name { get; set; } = "New Profile";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "ready"; // ready | running | error

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = "";

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    [JsonPropertyName("folder")]
    public string Folder { get; set; } = "Default";

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "windows"; // windows | macos | linux

    [JsonPropertyName("platformVersion")]
    public string PlatformVersion { get; set; } = "15.0.0";

    [JsonPropertyName("browserBrand")]
    public string BrowserBrand { get; set; } = "Chrome";

    [JsonPropertyName("cpuCores")]
    public int CpuCores { get; set; } = 8;

    [JsonPropertyName("seed")]
    public int Seed { get; set; } = Random.Shared.Next(10000, 999999999);

    [JsonPropertyName("timezone")]
    public string Timezone { get; set; } = "America/New_York";

    [JsonPropertyName("language")]
    public string Language { get; set; } = "en-US";

    [JsonPropertyName("country")]
    public string Country { get; set; } = "US";

    [JsonPropertyName("startUrl")]
    public string StartUrl { get; set; } = "https://browserleaks.com/ip";

    [JsonPropertyName("proxyId")]
    public string? ProxyId { get; set; }

    [JsonPropertyName("proxyOverride")]
    public string ProxyOverride { get; set; } = "";

    [JsonPropertyName("allowedUrls")]
    public List<string> AllowedUrls { get; set; } = new();

    [JsonPropertyName("debugPort")]
    public int DebugPort { get; set; }

    [JsonPropertyName("lastLaunchedAt")]
    public DateTime? LastLaunchedAt { get; set; }

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Personal vault credentials — ALWAYS encrypted with AES-256-GCM before leaving this PC
    [JsonPropertyName("vaultCredsEncrypted")]
    public string VaultCredsEncrypted { get; set; } = "";

    [JsonPropertyName("accountUsername")]
    public string AccountUsername { get; set; } = "";

    [JsonPropertyName("accountPassword")]
    public string AccountPassword { get; set; } = "";

    [JsonPropertyName("totpSecret")]
    public string TotpSecret { get; set; } = "";

    [JsonPropertyName("backupCodes")]
    public string BackupCodes { get; set; } = "";

    // Optional per-profile bookmarks (one per line: "Title | https://url" or "https://url")
    [JsonPropertyName("profileBookmarks")]
    public string ProfileBookmarks { get; set; } = "";

    // Account type / purpose preset (google | facebook | tiktok | youtube | instagram | "")
    [JsonPropertyName("purpose")]
    public string Purpose { get; set; } = "";

    // Tracks unsynced local edits so PullAllAsync never overwrites local changes
    [JsonPropertyName("pendingSync")]
    public bool PendingSync { get; set; }

    [JsonPropertyName("updatedAt")]
    public DateTime? UpdatedAt { get; set; }

    // Passwords captured from Chromium's Login Data & synced AES-256-GCM encrypted in vaultCredsEncrypted
    [JsonPropertyName("savedPasswords")]
    public List<SavedPasswordItem> SavedPasswords { get; set; } = new();

    // Unpacked Chrome extension IDs loaded automatically via --load-extension on launch
    [JsonPropertyName("installedExtensionIds")]
    public List<string> InstalledExtensionIds { get; set; } = new();
}

public sealed class SavedPasswordItem
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    [JsonPropertyName("password")]
    public string Password { get; set; } = "";
}
