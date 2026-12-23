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
    public string AccentColor { get; set; } = "#2b7fff";

    [JsonPropertyName("accentHover")]
    public string AccentHover { get; set; } = "#1a6ce8";

    [JsonPropertyName("bgPrimary")]
    public string BgPrimary { get; set; } = "#151619";

    [JsonPropertyName("bgSecondary")]
    public string BgSecondary { get; set; } = "#1b1c20";

    [JsonPropertyName("bgSurface")]
    public string BgSurface { get; set; } = "#202227";

    [JsonPropertyName("borderColor")]
    public string BorderColor { get; set; } = "#2c2f36";

    [JsonPropertyName("supportUrl")]
    public string SupportUrl { get; set; } = "";

    [JsonPropertyName("websiteUrl")]
    public string WebsiteUrl { get; set; } = "";

    [JsonPropertyName("manifestUrl")]
    public string ManifestUrl { get; set; } = "";

    [JsonPropertyName("apiBaseUrl")]
    public string ApiBaseUrl { get; set; } = "https://antidetect.previewforge.online";

    [JsonPropertyName("defaultEnginePath")]
    public string DefaultEnginePath { get; set; } = @"G:\FingerprintChromium\chrome.exe";

    [JsonPropertyName("planBadge")]
    public string PlanBadge { get; set; } = "PRO";

    [JsonPropertyName("showPoweredBy")]
    public bool ShowPoweredBy { get; set; }

    [JsonPropertyName("poweredByText")]
    public string PoweredByText { get; set; } = "";
}
