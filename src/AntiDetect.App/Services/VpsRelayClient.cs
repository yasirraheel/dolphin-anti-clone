using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace AntiDetect.App.Services;

public sealed class VpsRelayStatus
{
    public bool Ok { get; set; }
    public string Host { get; set; } = "";
    public int XrayPort { get; set; } = 8443;
    public string RealityPublicKey { get; set; } = "";
    public string RealityShortId { get; set; } = "";
    public string RealitySni { get; set; } = "www.microsoft.com";
    public string DirectUuid { get; set; } = "";
    public string SubscriptionUrl { get; set; } = "";
    public int TunnelsCount { get; set; }
    public Dictionary<string, string> TunnelUuids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Error { get; set; } = "";
}

/// <summary>
/// Client for the ProfileVault VPS Relay Controller (/opt/pv-relay/relay.py).
/// Manages Surfshark/WireGuard .conf tunnels on the VPS and returns VLESS+Reality routing UUIDs.
/// </summary>
public sealed class VpsRelayClient
{
    private HttpClient _http = CloudSyncService.CreateProxiedHttpClient(TimeSpan.FromSeconds(45));

    public void ConfigureAppProxy()
    {
        var next = CloudSyncService.CreateProxiedHttpClient(TimeSpan.FromSeconds(45));
        var prev = _http;
        _http = next;
        try { prev.Dispose(); } catch { }
    }

    public static bool IsConfigured(string? url, string? token) =>
        !string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(token);

    public async Task<VpsRelayStatus> GetStatusAsync(string baseUrl, string token)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl.TrimEnd('/') + "/status");
            req.Headers.Add("X-Relay-Token", token.Trim());
            using var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return new VpsRelayStatus { Ok = false, Error = ExtractError(body, (int)resp.StatusCode) };

            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            var status = new VpsRelayStatus
            {
                Ok = r.TryGetProperty("ok", out var okEl) && okEl.GetBoolean(),
                Host = r.TryGetProperty("host", out var hEl) ? hEl.GetString() ?? "" : "",
                XrayPort = r.TryGetProperty("xrayPort", out var pEl) ? pEl.GetInt32() : 8443,
                RealityPublicKey = r.TryGetProperty("realityPublicKey", out var pkEl) ? pkEl.GetString() ?? "" : "",
                RealityShortId = r.TryGetProperty("realityShortId", out var sidEl) ? sidEl.GetString() ?? "" : "",
                RealitySni = r.TryGetProperty("realitySni", out var sniEl) ? sniEl.GetString() ?? "www.microsoft.com" : "www.microsoft.com",
                DirectUuid = r.TryGetProperty("directUuid", out var duEl) ? duEl.GetString() ?? "" : "",
                SubscriptionUrl = r.TryGetProperty("subscriptionUrl", out var subEl) ? subEl.GetString() ?? "" : "",
                TunnelsCount = r.TryGetProperty("tunnelsCount", out var tcEl) ? tcEl.GetInt32() : 0
            };
            if (r.TryGetProperty("tunnels", out var tObj) && tObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in tObj.EnumerateObject())
                {
                    if (prop.Value.TryGetProperty("uuid", out var uEl))
                        status.TunnelUuids[prop.Name] = uEl.GetString() ?? "";
                }
            }
            return status;
        }
        catch (Exception ex)
        {
            return new VpsRelayStatus { Ok = false, Error = ex.Message };
        }
    }

    public async Task<(bool ok, string uuid, string error)> SyncTunnelAsync(
        string baseUrl, string token, string proxyId, string rawConf, string name, string country)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/sync")
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    proxyId,
                    conf = rawConf,
                    name,
                    country
                }), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("X-Relay-Token", token.Trim());
            using var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return (false, "", ExtractError(body, (int)resp.StatusCode));

            using var doc = JsonDocument.Parse(body);
            var uuid = doc.RootElement.TryGetProperty("uuid", out var uEl) ? uEl.GetString() ?? "" : "";
            return (true, uuid, "");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    public async Task<(bool ok, string message, string ip, string country, string city)> TestTunnelAsync(
        string baseUrl, string token, string proxyId)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/test")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { proxyId }), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("X-Relay-Token", token.Trim());
            using var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return (false, ExtractError(body, (int)resp.StatusCode), "", "", "");

            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            var ok = r.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            var msg = r.TryGetProperty("message", out var mEl) ? mEl.GetString() ?? "" : "";
            var ip = r.TryGetProperty("ip", out var ipEl) ? ipEl.GetString() ?? "" : "";
            var cc = r.TryGetProperty("country", out var cEl) ? cEl.GetString() ?? "" : "";
            var city = r.TryGetProperty("city", out var ctEl) ? ctEl.GetString() ?? "" : "";
            return (ok, msg, ip, cc, city);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, "", "", "");
        }
    }

    public async Task DeleteTunnelAsync(string baseUrl, string token, string proxyId)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/delete")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { proxyId }), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("X-Relay-Token", token.Trim());
            await _http.SendAsync(req);
        }
        catch { }
    }

    private static string ExtractError(string body, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e))
                return e.GetString() ?? $"HTTP {status}";
        }
        catch { }
        return $"HTTP {status}: {body}";
    }
}
