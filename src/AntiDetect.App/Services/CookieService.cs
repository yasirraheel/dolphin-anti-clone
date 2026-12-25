using System.Text.Json;
using System.Text.Json.Serialization;

namespace AntiDetect.App.Services;

public sealed class CdpCookie
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";

    [JsonPropertyName("domain")]
    public string Domain { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "/";

    [JsonPropertyName("secure")]
    public bool Secure { get; set; }

    [JsonPropertyName("httpOnly")]
    public bool HttpOnly { get; set; }

    [JsonPropertyName("sameSite")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SameSite { get; set; }

    [JsonPropertyName("expires")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Expires { get; set; }
}

/// <summary>
/// Parses JSON (Cookie-Editor / EditThisCookie / Dolphin Anty) and Netscape cookie formats,
/// and persists queued cookies per profile for automatic CDP injection on launch.
/// </summary>
public sealed class CookieService
{
    private readonly StorageService _storage;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public CookieService(StorageService storage)
    {
        _storage = storage;
    }

    public string GetPendingFilePath(string profileId)
    {
        var dir = Path.Combine(_storage.DataDir, "cookies");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{profileId}.json");
    }

    public List<CdpCookie> Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new List<CdpCookie>();

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("[") || trimmed.StartsWith("{"))
            return ParseJson(trimmed);

        return ParseNetscape(trimmed);
    }

    public int SavePending(string profileId, string raw)
    {
        var cookies = Parse(raw);
        var path = GetPendingFilePath(profileId);
        if (cookies.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return 0;
        }
        File.WriteAllText(path, JsonSerializer.Serialize(cookies, JsonOptions));
        return cookies.Count;
    }

    public List<CdpCookie> LoadPending(string profileId)
    {
        var path = GetPendingFilePath(profileId);
        if (!File.Exists(path)) return new List<CdpCookie>();
        try
        {
            return JsonSerializer.Deserialize<List<CdpCookie>>(File.ReadAllText(path), JsonOptions)
                   ?? new List<CdpCookie>();
        }
        catch
        {
            return new List<CdpCookie>();
        }
    }

    public void ClearPending(string profileId)
    {
        var path = GetPendingFilePath(profileId);
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public int GetPendingCount(string profileId)
    {
        return LoadPending(profileId).Count;
    }

    private static List<CdpCookie> ParseJson(string json)
    {
        var result = new List<CdpCookie>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var items = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray().ToList()
            : root.TryGetProperty("cookies", out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().ToList()
                : new List<JsonElement> { root };

        foreach (var el in items)
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            var name = GetStr(el, "name");
            var domain = GetStr(el, "domain");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(domain)) continue;

            var c = new CdpCookie
            {
                Name = name,
                Value = GetStr(el, "value") ?? "",
                Domain = domain,
                Path = GetStr(el, "path") ?? "/",
                Secure = GetBool(el, "secure"),
                HttpOnly = GetBool(el, "httpOnly"),
                SameSite = NormalizeSameSite(GetStr(el, "sameSite"))
            };

            if (el.TryGetProperty("expirationDate", out var expEl) && expEl.TryGetDouble(out var expVal) && expVal > 0)
                c.Expires = expVal;
            else if (el.TryGetProperty("expires", out var expEl2) && expEl2.TryGetDouble(out var expVal2) && expVal2 > 0)
                c.Expires = expVal2;

            result.Add(c);
        }

        return result;
    }

    private static List<CdpCookie> ParseNetscape(string text)
    {
        var result = new List<CdpCookie>();
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line)) continue;

            bool httpOnly = false;
            if (line.StartsWith("#HttpOnly_", StringComparison.OrdinalIgnoreCase))
            {
                httpOnly = true;
                line = line["#HttpOnly_".Length..];
            }
            else if (line.StartsWith("#"))
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length < 7) continue;

            var domain = parts[0].Trim();
            var path = string.IsNullOrWhiteSpace(parts[2]) ? "/" : parts[2].Trim();
            var secure = parts[3].Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase);
            var expiresOk = double.TryParse(parts[4].Trim(), out var expires);
            var name = parts[5].Trim();
            var value = parts[6];

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(domain)) continue;

            result.Add(new CdpCookie
            {
                Name = name,
                Value = value,
                Domain = domain,
                Path = path,
                Secure = secure,
                HttpOnly = httpOnly,
                Expires = expiresOk && expires > 0 ? expires : null
            });
        }

        return result;
    }

    private static string? NormalizeSameSite(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim().ToLowerInvariant() switch
        {
            "strict" => "Strict",
            "lax" => "Lax",
            "none" or "no_restriction" => "None",
            _ => null
        };
    }

    private static string? GetStr(JsonElement el, string prop)
    {
        foreach (var p in el.EnumerateObject())
        {
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
                return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString();
        }
        return null;
    }

    private static bool GetBool(JsonElement el, string prop)
    {
        foreach (var p in el.EnumerateObject())
        {
            if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
                return p.Value.ValueKind == JsonValueKind.True;
        }
        return false;
    }
}
