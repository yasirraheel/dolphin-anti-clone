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
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _watchers = new();

    public CdpInjectorService(StorageService storage, BrandService brand)
    {
        _storage = storage;
        _brand = brand;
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

                        // Re-evaluate idempotently (script guards itself with window.__AD_INJECTED_VER__)
                        var registerNewDoc = !configuredTargets.ContainsKey(id);
                        var ok = await InjectIntoTargetAsync(wsUrl, script, registerNewDoc, ct);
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

    private static async Task<bool> InjectIntoTargetAsync(string wsUrl, string script, bool registerNewDoc, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));

        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), timeout.Token);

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
