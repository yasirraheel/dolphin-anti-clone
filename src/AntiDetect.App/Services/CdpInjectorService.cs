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

    private async Task WatchLoopAsync(string profileId, int debugPort, CancellationToken ct)
    {
        var injectedTargets = new ConcurrentDictionary<string, bool>();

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
                        if (string.IsNullOrWhiteSpace(wsUrl) || string.IsNullOrWhiteSpace(id)) continue;

                        if (injectedTargets.ContainsKey(id)) continue;

                        if (await InjectIntoTargetAsync(wsUrl, script, ct))
                        {
                            injectedTargets[id] = true;
                        }
                    }
                }
            }
            catch
            {
                // Browser may still be starting up or closed
            }

            try { await Task.Delay(1200, ct); } catch { break; }
        }
    }

    private static async Task<bool> InjectIntoTargetAsync(string wsUrl, string script, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));

        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), timeout.Token);

            // 1. Ensure future navigations/reloads in this tab get the script before page JS runs
            await SendCdpAndWaitAsync(ws, 1, "Page.enable", new { }, timeout.Token);
            await SendCdpAndWaitAsync(ws, 2, "Page.addScriptToEvaluateOnNewDocument", new { source = script }, timeout.Token);

            // 2. Apply immediately to the currently loaded DOM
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
