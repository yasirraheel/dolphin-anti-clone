using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using AntiDetect.App.Models;

namespace AntiDetect.App.Services;

public sealed class CdpInjectorService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private HttpClient _apiHttp = CloudSyncService.CreateProxiedHttpClient(TimeSpan.FromSeconds(12));

    public void ConfigureAppProxy()
    {
        var next = CloudSyncService.CreateProxiedHttpClient(TimeSpan.FromSeconds(12));
        var prev = _apiHttp;
        _apiHttp = next;
        try { prev.Dispose(); } catch { }
    }
    private readonly StorageService _storage;
    private readonly BrandService _brand;
    private readonly CookieService _cookies;
    private readonly CloudSyncService _cloudSync;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _watchers = new();

    public CdpInjectorService(StorageService storage, BrandService brand, CookieService cookies, CloudSyncService cloudSync)
    {
        _storage = storage;
        _brand = brand;
        _cookies = cookies;
        _cloudSync = cloudSync;
    }

    public string RulesDirectory => Path.Combine(AppContext.BaseDirectory, "rules");

    public void StartWatching(string profileId, int debugPort, List<string>? profileAllowedUrls = null)
    {
        if (debugPort <= 0) return;
        StopWatching(profileId);

        var cts = new CancellationTokenSource();
        _watchers[profileId] = cts;
        var allowedCopy = profileAllowedUrls != null ? new List<string>(profileAllowedUrls) : new List<string>();
        _ = Task.Run(() => WatchLoopAsync(profileId, debugPort, allowedCopy, cts.Token), cts.Token);
    }

    public void StopWatching(string profileId)
    {
        if (_watchers.TryRemove(profileId, out var cts))
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    public void StopAll()
    {
        foreach (var id in _watchers.Keys.ToList())
            StopWatching(id);
    }

    private string? BuildInjectionPayload(string profileId)
    {
        var userRules = Path.Combine(_storage.RulesDir, "rules.json");
        var appRules = Path.Combine(RulesDirectory, "rules.json");
        var rulesPath = File.Exists(userRules) ? userRules : appRules;

        var userInject = Path.Combine(_storage.RulesDir, "inject.js");
        var appInject = Path.Combine(RulesDirectory, "inject.js");
        var injectPath = File.Exists(userInject) ? userInject : appInject;

        if (!File.Exists(rulesPath) || !File.Exists(injectPath))
            return null;

        var rulesJson = File.ReadAllText(rulesPath).Trim();
        var injectFn = File.ReadAllText(injectPath).Trim().TrimEnd(';');
        var brandJson = JsonSerializer.Serialize(_brand.Current.AppName);
        var userContextJson = JsonSerializer.Serialize(new
        {
            apiBaseUrl = _cloudSync.ApiBaseUrl,
            token = _cloudSync.Session?.Token ?? "",
            email = _cloudSync.Session?.Email ?? "",
            role = _cloudSync.Session?.Role ?? "user",
            profileId
        });

        return $"({injectFn})({rulesJson}, {brandJson}, {userContextJson});";
    }

    private void Log(string msg)
    {
        try
        {
            var logPath = Path.Combine(_storage.TempDir, "cdp.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }

    private async Task WatchLoopAsync(string profileId, int debugPort, List<string> profileAllowedUrls, CancellationToken ct)
    {
        Log($"StartWatching profile={profileId} port={debugPort}");
        var configuredTargets = new ConcurrentDictionary<string, bool>();
        var startedAt = DateTime.UtcNow;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var script = BuildInjectionPayload(profileId);
                if (!string.IsNullOrWhiteSpace(script))
                {
                    var json = await _http.GetStringAsync($"http://127.0.0.1:{debugPort}/json/list", ct);
                    using var doc = JsonDocument.Parse(json);

                    foreach (var target in doc.RootElement.EnumerateArray())
                    {
                        var type = target.TryGetProperty("type", out var tEl) ? tEl.GetString() : "";
                        if (type != "page") continue;

                        var wsUrl = target.TryGetProperty("webSocketDebuggerUrl", out var wEl) ? wEl.GetString() : "";
                        var id = target.TryGetProperty("id", out var iEl) ? iEl.GetString() : "";
                        var url = target.TryGetProperty("url", out var uEl) ? uEl.GetString() : "";
                        if (string.IsNullOrWhiteSpace(wsUrl) || string.IsNullOrWhiteSpace(id)) continue;

                        // Cross-platform URL allowlist + blocklist enforcement (per-profile takes priority over global)
                        var appSettings = _storage.LoadSettings();
                        if (!string.IsNullOrWhiteSpace(url) && ShouldBlockUrl(url, appSettings, profileAllowedUrls))
                        {
                            await BlockTargetUrlAsync(wsUrl, ct);
                            Log($"URL blocked by policy: {url}");
                            continue;
                        }

                        // Re-evaluate idempotently (script guards itself with window.__AD_INJECTED_VER__)
                        var registerNewDoc = !configuredTargets.ContainsKey(id);
                        var pendingCookies = _cookies.LoadPending(profileId);
                        var ok = await InjectIntoTargetAsync(wsUrl, script, registerNewDoc, pendingCookies, ct);
                        if (ok && pendingCookies.Count > 0)
                        {
                            _cookies.ClearPending(profileId);
                            Log($"Imported {pendingCookies.Count} cookies into profile={profileId}");
                        }
                        if (ok && registerNewDoc)
                        {
                            configuredTargets[id] = true;
                            Log($"Injected target={id} url={url}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"Loop wait: {ex.Message}");
            }

            var delayMs = (DateTime.UtcNow - startedAt).TotalSeconds < 12 ? 200 : 400;
            try { await Task.Delay(delayMs, ct); } catch { break; }
        }
        Log($"StopWatching profile={profileId}");
    }

    private async Task<bool> InjectIntoTargetAsync(string wsUrl, string script, bool registerNewDoc, List<CdpCookie>? pendingCookies, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));

        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), timeout.Token);

            if (pendingCookies != null && pendingCookies.Count > 0)
            {
                await SendCdpAndWaitAsync(ws, 10, "Network.enable", new { }, timeout.Token);
                await SendCdpAndWaitAsync(ws, 11, "Network.setCookies", new { cookies = pendingCookies }, timeout.Token);
            }

            if (registerNewDoc)
            {
                await SendCdpAndWaitAsync(ws, 1, "Page.enable", new { }, timeout.Token);
                await SendCdpAndWaitAsync(ws, 4, "Page.setBypassCSP", new { enabled = true }, timeout.Token);
                await SendCdpAndWaitAsync(ws, 2, "Page.addScriptToEvaluateOnNewDocument", new { source = script }, timeout.Token);
            }

            var evalReply = await SendCdpAndReadAsync(ws, 3, "Runtime.evaluate", new { expression = "window.__adCdpBridgeActive = true;\n" + script, awaitPromise = false }, timeout.Token);
            if (evalReply.Contains("\"exceptionDetails\""))
            {
                Log("JS EXCEPTION: " + (evalReply.Length > 300 ? evalReply[..300] : evalReply));
            }

            // Drain CSP-proof API bridge queue with its own 15s timeout (not the 4s CDP connect timeout!)
            using var bridgeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bridgeTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            await DrainApiBridgeQueueAsync(ws, bridgeTimeout.Token);

            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            Log($"InjectIntoTarget error: {ex.Message}");
            return false;
        }
    }

    private async Task DrainApiBridgeQueueAsync(ClientWebSocket ws, CancellationToken ct)
    {
        try
        {
            var token = _cloudSync.Session?.Token ?? "";
            var apiBase = _cloudSync.ApiBaseUrl.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(apiBase)) return;

            var drainReply = await SendCdpAndReadAsync(
                ws, 50, "Runtime.evaluate",
                new { expression = "JSON.stringify((window.__adApiQueue || []).splice(0, 8))", returnByValue = true },
                ct);

            using var doc = JsonDocument.Parse(drainReply);
            if (!doc.RootElement.TryGetProperty("result", out var r1) ||
                !r1.TryGetProperty("result", out var r2) ||
                !r2.TryGetProperty("value", out var valEl) ||
                valEl.ValueKind != JsonValueKind.String)
                return;

            var queueJson = valEl.GetString();
            if (string.IsNullOrWhiteSpace(queueJson) || queueJson == "[]") return;

            using var itemsDoc = JsonDocument.Parse(queueJson);
            var seq = 60;
            foreach (var item in itemsDoc.RootElement.EnumerateArray())
            {
                var id = item.GetProperty("id").GetString() ?? "";
                var method = item.GetProperty("method").GetString() ?? "GET";
                var path = item.GetProperty("path").GetString() ?? "";
                var body = item.TryGetProperty("body", out var bEl) ? bEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(id) || !path.StartsWith("/api/")) continue;

                int status = 500;
                string respText = "{\"error\":\"Bridge request failed\"}";
                try
                {
                    using var req = new HttpRequestMessage(new HttpMethod(method), apiBase + path);
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    if (!string.IsNullOrEmpty(body) && (method == "POST" || method == "PUT" || method == "PATCH"))
                        req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                    using var resp = await _apiHttp.SendAsync(req, ct);
                    status = (int)resp.StatusCode;
                    respText = await resp.Content.ReadAsStringAsync(ct);
                }
                catch (Exception ex)
                {
                    respText = JsonSerializer.Serialize(new { error = ex.Message });
                }

                var jsId = JsonSerializer.Serialize(id);
                var jsText = JsonSerializer.Serialize(respText);
                await SendCdpAndWaitAsync(
                    ws, seq++, "Runtime.evaluate",
                    new { expression = $"window.__adApiResolve && window.__adApiResolve({jsId}, {status}, {jsText});" },
                    ct);
                Log($"API bridge {method} {path} -> {status}");
            }
        }
        catch (Exception ex)
        {
            Log($"API bridge err: {ex.Message}");
        }
    }

    public async Task<int> ImportCookiesLiveAsync(int debugPort, List<CdpCookie> cookies, CancellationToken ct = default)
    {
        if (debugPort <= 0 || cookies.Count == 0) return 0;
        var wsUrl = await GetFirstPageWsUrlAsync(debugPort, ct);
        if (string.IsNullOrWhiteSpace(wsUrl)) return 0;

        using var ws = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));

        await ws.ConnectAsync(new Uri(wsUrl), timeout.Token);
        await SendCdpAndWaitAsync(ws, 1, "Network.enable", new { }, timeout.Token);
        await SendCdpAndWaitAsync(ws, 2, "Network.setCookies", new { cookies }, timeout.Token);
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        return cookies.Count;
    }

    public async Task<string> ExportCookiesAsync(int debugPort, CancellationToken ct = default)
    {
        if (debugPort <= 0)
            throw new InvalidOperationException("Profile must be running to export live cookies.");

        var wsUrl = await GetFirstPageWsUrlAsync(debugPort, ct)
                    ?? throw new InvalidOperationException("No active browser tab found to export cookies.");

        using var ws = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));

        await ws.ConnectAsync(new Uri(wsUrl), timeout.Token);
        await SendCdpAndWaitAsync(ws, 1, "Network.enable", new { }, timeout.Token);
        var reply = await SendCdpAndReadAsync(ws, 2, "Network.getAllCookies", new { }, timeout.Token);
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);

        using var doc = JsonDocument.Parse(reply);
        if (doc.RootElement.TryGetProperty("result", out var res) &&
            res.TryGetProperty("cookies", out var arr))
        {
            return JsonSerializer.Serialize(arr, new JsonSerializerOptions { WriteIndented = true });
        }
        return "[]";
    }

    private async Task<string?> GetFirstPageWsUrlAsync(int debugPort, CancellationToken ct)
    {
        var json = await _http.GetStringAsync($"http://127.0.0.1:{debugPort}/json/list", ct);
        using var doc = JsonDocument.Parse(json);
        foreach (var target in doc.RootElement.EnumerateArray())
        {
            if (target.TryGetProperty("type", out var tEl) && tEl.GetString() == "page" &&
                target.TryGetProperty("webSocketDebuggerUrl", out var wEl))
                return wEl.GetString();
        }
        return null;
    }

    private static async Task<string> SendCdpAndReadAsync(ClientWebSocket ws, int id, string method, object @params, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new { id, method, @params });
        var bytes = Encoding.UTF8.GetBytes(payload);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);

        var buffer = new byte[32768];
        while (!ct.IsCancellationRequested)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (result.MessageType == WebSocketMessageType.Close) return "{}";
                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var msg = Encoding.UTF8.GetString(ms.ToArray());
            if (msg.Contains($"\"id\":{id}", StringComparison.Ordinal))
                return msg;
        }
        return "{}";
    }

    private static bool ShouldBlockUrl(string url, AppSettings settings, List<string>? profileAllowedUrls)
    {
        // Always allow safe internal pages & our own blocked screen
        if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("chrome://newtab", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("chrome://new-tab-page", StringComparison.OrdinalIgnoreCase))
            return false;

        // 1. Explicit blocklist (e.g. chrome://extensions)
        if (IsUrlBlocked(url, settings.BlockedUrls))
            return true;

        // 2. Whitelist / Allowlist mode: per-profile list overrides global list when non-empty
        var profileClean = (profileAllowedUrls ?? new List<string>())
            .Select(x => (x ?? "").Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();

        var allowed = profileClean.Count > 0
            ? profileClean
            : (settings.AllowedUrls ?? new List<string>())
                .Select(x => (x ?? "").Trim())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();

        if (allowed.Count == 0)
            return false;

        return !IsUrlAllowed(url, allowed);
    }

    private static bool IsUrlAllowed(string url, List<string> allowedPatterns)
    {
        Uri.TryCreate(url, UriKind.Absolute, out var targetUri);
        var targetHost = targetUri?.Host.ToLowerInvariant() ?? "";

        foreach (var raw in allowedPatterns)
        {
            var entry = raw.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(entry)) continue;

            // Strip scheme if user pasted https://example.com/path
            var noScheme = entry;
            if (noScheme.StartsWith("https://")) noScheme = noScheme[8..];
            else if (noScheme.StartsWith("http://")) noScheme = noScheme[7..];
            noScheme = noScheme.TrimStart('*').TrimStart('.');

            var slashIdx = noScheme.IndexOf('/');
            var entryHost = (slashIdx >= 0 ? noScheme[..slashIdx] : noScheme).TrimEnd('/');
            var entryPath = slashIdx >= 0 ? noScheme[slashIdx..].TrimEnd('*') : "";

            // Match domain + ALL subdomains (e.g. google.com allows labs.google.com, flow.google.com, www.google.com)
            if (!string.IsNullOrEmpty(targetHost) && !string.IsNullOrEmpty(entryHost))
            {
                bool hostMatches = targetHost == entryHost || targetHost.EndsWith("." + entryHost, StringComparison.Ordinal);
                if (hostMatches)
                {
                    if (string.IsNullOrEmpty(entryPath) || entryPath == "/")
                        return true;
                    if (url.Contains(entryPath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            else if (url.Contains(noScheme.TrimEnd('*'), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsUrlBlocked(string url, List<string>? patterns)
    {
        if (patterns == null || patterns.Count == 0) return false;
        foreach (var raw in patterns)
        {
            var pat = (raw ?? "").Trim();
            if (string.IsNullOrWhiteSpace(pat)) continue;
            var needle = pat.TrimEnd('*');
            if (needle.Length > 0 && url.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task BlockTargetUrlAsync(string wsUrl, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), timeout.Token);
            const string blockedPage = "data:text/html,<html><body style='background:%23151619;color:%23e6e8ec;font-family:Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0'><div style='text-align:center'><h2 style='color:%23ef4444;margin:0 0 8px'>Access Blocked</h2><p style='color:%239aa0aa;margin:0'>This URL has been restricted by your administrator.</p></div></body></html>";
            await SendCdpAndWaitAsync(ws, 99, "Page.navigate", new { url = blockedPage }, timeout.Token);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "blocked", CancellationToken.None);
        }
        catch { }
    }

    private static async Task SendCdpAndWaitAsync(ClientWebSocket ws, int id, string method, object @params, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new { id, method, @params });
        var bytes = Encoding.UTF8.GetBytes(payload);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);

        var buffer = new byte[16384];
        while (!ct.IsCancellationRequested)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (result.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var msg = Encoding.UTF8.GetString(ms.ToArray());
            if (msg.Contains($"\"id\":{id}", StringComparison.Ordinal))
                return;
        }
    }
}
