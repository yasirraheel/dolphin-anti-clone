using System.Text.Json.Serialization;

namespace AntiDetect.App.Models;

public sealed class UpdateManifest
{
    [JsonPropertyName("appVersion")]
    public string AppVersion { get; set; } = "";

    [JsonPropertyName("appUrl")]
    public string AppUrl { get; set; } = "";

    [JsonPropertyName("appSha256")]
    public string AppSha256 { get; set; } = "";

    [JsonPropertyName("engineVersion")]
    public string EngineVersion { get; set; } = "";

    [JsonPropertyName("engineUrl")]
    public string EngineUrl { get; set; } = "";

    [JsonPropertyName("engineSha256")]
    public string EngineSha256 { get; set; } = "";

    [JsonPropertyName("rulesVersion")]
    public string RulesVersion { get; set; } = "";

    [JsonPropertyName("rulesUrl")]
    public string RulesUrl { get; set; } = "";

    [JsonPropertyName("rulesSha256")]
    public string RulesSha256 { get; set; } = "";

    [JsonPropertyName("releaseNotes")]
    public string ReleaseNotes { get; set; } = "";
}

public sealed class UpdateCheckResult
{
    [JsonPropertyName("manifestConfigured")]
    public bool ManifestConfigured { get; set; }

    [JsonPropertyName("hasAppUpdate")]
    public bool HasAppUpdate { get; set; }

    [JsonPropertyName("hasEngineUpdate")]
    public bool HasEngineUpdate { get; set; }

    [JsonPropertyName("rulesUpdated")]
    public bool RulesUpdated { get; set; }

    [JsonPropertyName("currentAppVersion")]
    public string CurrentAppVersion { get; set; } = "";

    [JsonPropertyName("latestAppVersion")]
    public string LatestAppVersion { get; set; } = "";

    [JsonPropertyName("currentEngineVersion")]
    public string CurrentEngineVersion { get; set; } = "";

    [JsonPropertyName("latestEngineVersion")]
    public string LatestEngineVersion { get; set; } = "";

    [JsonPropertyName("currentRulesVersion")]
    public string CurrentRulesVersion { get; set; } = "";

    [JsonPropertyName("latestRulesVersion")]
    public string LatestRulesVersion { get; set; } = "";

    [JsonPropertyName("releaseNotes")]
    public string ReleaseNotes { get; set; } = "";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}
