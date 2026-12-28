using System.Text.Json.Serialization;

namespace AntiDetect.App.Models;

public sealed class AppSettings
{
    [JsonPropertyName("enginePath")]
    public string EnginePath { get; set; } = "";

    [JsonPropertyName("manifestUrl")]
    public string ManifestUrl { get; set; } = "";

    [JsonPropertyName("autoCheckUpdates")]
    public bool AutoCheckUpdates { get; set; } = true;

    [JsonPropertyName("defaultStartUrl")]
    public string DefaultStartUrl { get; set; } = "https://browserleaks.com/ip";

    [JsonPropertyName("defaultTimezone")]
    public string DefaultTimezone { get; set; } = "America/New_York";

    [JsonPropertyName("defaultLanguage")]
    public string DefaultLanguage { get; set; } = "en-US";

    [JsonPropertyName("enableCdpPort")]
    public bool EnableCdpPort { get; set; } = true;

    [JsonPropertyName("lockDevTools")]
    public bool LockDevTools { get; set; } = false;

    [JsonPropertyName("blockExtensions")]
    public bool BlockExtensions { get; set; } = false;

    [JsonPropertyName("blockedUrls")]
    public List<string> BlockedUrls { get; set; } = new();

    [JsonPropertyName("allowedUrls")]
    public List<string> AllowedUrls { get; set; } = new();

    // Optional proxy/WireGuard tunnel used ONLY for ProfileVault's own API/sync traffic (never touches Windows VPN/proxy)
    [JsonPropertyName("appProxyId")]
    public string? AppProxyId { get; set; }

    // VPS Relay (Xray VLESS+Reality + remote wireproxy) — bypasses ISP DPI completely for all Surfshark .conf proxies
    [JsonPropertyName("useVpsRelay")]
    public bool UseVpsRelay { get; set; } = false;

    [JsonPropertyName("vpsRelayUrl")]
    public string VpsRelayUrl { get; set; } = "";

    [JsonPropertyName("vpsRelayToken")]
    public string VpsRelayToken { get; set; } = "";
}
