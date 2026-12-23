using System.Text.Json.Serialization;

namespace AntiDetect.App.Models;

public sealed class BrandConfig
{
    [JsonPropertyName("appName")]
    public string AppName { get; set; } = "AntiDetect";

    [JsonPropertyName("shortName")]
    public string ShortName { get; set; } = "AD";

    [JsonPropertyName("tagline")]
    public string Tagline { get; set; } = "Isolated Browser Manager";

    [JsonPropertyName("appVersion")]
    public string AppVersion { get; set; } = "1.0.0";

    [JsonPropertyName("dataFolderName")]
    public string DataFolderName { get; set; } = "AntiDetect";

    [JsonPropertyName("accentColor")]
    public string AccentColor { get; set; } = "#8b5cf6";

    [JsonPropertyName("accentHover")]
    public string AccentHover { get; set; } = "#7c3aed";

    [JsonPropertyName("bgPrimary")]
    public string BgPrimary { get; set; } = "#111318";

    [JsonPropertyName("bgSecondary")]
    public string BgSecondary { get; set; } = "#171a21";

    [JsonPropertyName("bgSurface")]
    public string BgSurface { get; set; } = "#1e222b";

    [JsonPropertyName("borderColor")]
    public string BorderColor { get; set; } = "#2a2f3a";

    [JsonPropertyName("supportUrl")]
    public string SupportUrl { get; set; } = "";

    [JsonPropertyName("websiteUrl")]
    public string WebsiteUrl { get; set; } = "";

    [JsonPropertyName("manifestUrl")]
    public string ManifestUrl { get; set; } = "";

    [JsonPropertyName("defaultEnginePath")]
    public string DefaultEnginePath { get; set; } = @"G:\FingerprintChromium\chrome.exe";

    [JsonPropertyName("planBadge")]
    public string PlanBadge { get; set; } = "PRO";

    [JsonPropertyName("showPoweredBy")]
    public bool ShowPoweredBy { get; set; }

    [JsonPropertyName("poweredByText")]
    public string PoweredByText { get; set; } = "";
}
