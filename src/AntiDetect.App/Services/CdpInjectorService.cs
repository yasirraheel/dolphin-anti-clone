using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace AntiDetect.App.Services;

public sealed class CdpInjectorService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly StorageService _storage;
    private readonly BrandService _brand;
    private readonly CookieService _cookies;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _watchers = new();

    public CdpInjectorService(StorageService storage, BrandService brand, CookieService cookies)
    {
        _storage = storage;
        _brand = brand;
        _cookies = cookies;
    }

    public string RulesDirectory => Path.Combine(AppContext.BaseDirectory, "rules");

    public void StartWatching(string profileId, int debugPort)
    {
        if (debugPort <= 0) return;
        StopWatching(profileId);

        var cts = new CancellationTokenSource();
        _watchers[profileId] = cts;
        _ = Task.Run(() => WatchLoopAsync(profileId, debugPort, cts.Token), cts.Token);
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

    private string? BuildInjectionPayload()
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

        return $"({injectFn})({rulesJson}, {brandJson});";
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

    private async Task WatchLoopAsync(string profileId, int debugPort, CancellationToken ct)
    {
        Log($"StartWatching profile={profileId} port={debugPort}");
        var configuredTargets = new ConcurrentDictionary<string, bool>();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var script = BuildInjectionPayload();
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

                        // Cross-platform global URL block enforcement (works even on non-Admin Windows!)
                        var appSettings = _storage.LoadSettings();
                        if (!string.IsNullOrWhiteSpace(url) && IsUrlBlocked(url, appSettings.BlockedUrls))
                        {
                            await BlockTargetUrlAsync(wsUrl, ct);
                            Log($"Blocked URL enforced: {url}");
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

            try { await Task.Delay(1500, ct); } catch { break; }
        }
        Log($"StopWatching profile={profileId}");
    }

    private static async Task<bool> InjectIntoTargetAsync(string wsUrl, string script, bool registerNewDoc, List<CdpCookie>? pendingCookies, CancellationToken ct)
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
                await SendCdpAndWaitAsync(ws, 2, "Page.addScriptToEvaluateOnNewDocument", new { source = script }, timeout.Token);
            }

            await SendCdpAndWaitAsync(ws, 3, "Runtime.evaluate", new { expression = script, awaitPromise = false }, timeout.Token);

            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            return true;
        }
        catch
        {
            return false;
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
