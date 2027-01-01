using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using AntiDetect.App.Models;
using AntiDetect.App.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AntiDetect.App;

public sealed class MainForm : Form
{
    private readonly BrandService _brandService;
    private readonly StorageService _storage;
    private readonly BrowserLauncher _launcher;
    private readonly PolicyService _policyService;
    private readonly UpdateService _updateService;
    private readonly CookieService _cookieService;
    private readonly CdpInjectorService _cdpInjector;
    private readonly CloudSyncService _cloudSync;
    private readonly WireGuardBridgeService _appProxyBridge;
    private readonly VpsRelayClient _relayClient = new();
    private readonly WebView2 _webView;
    private string _appProxyStatus = "Direct (no proxy)";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainForm(BrandService brandService, StorageService storage, BrowserLauncher launcher, PolicyService policyService, UpdateService updateService, CookieService cookieService, CdpInjectorService cdpInjector, CloudSyncService cloudSync)
    {
        _brandService = brandService;
        _storage = storage;
        _launcher = launcher;
        _policyService = policyService;
        _updateService = updateService;
        _cookieService = cookieService;
        _cdpInjector = cdpInjector;
        _cloudSync = cloudSync;
        _appProxyBridge = new WireGuardBridgeService(_storage);
        if (_cloudSync.IsAuthenticated)
            ApplyAppProxy(_storage.LoadSettings());

        _updateService.ProgressChanged += (layer, percent, status) =>
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(() => PostEvent("updateProgress", new { layer, percent, status }));
            }
            catch { }
        };

        Text = $"{_brandService.Current.AppName} — {_brandService.Current.Tagline}";
        Width = 1220;
        Height = 740;
        MinimumSize = new Size(960, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ColorTranslator.FromHtml(_brandService.Current.BgPrimary);

        try
        {
            var icoPath = Path.Combine(_brandService.BrandDirectory, "app.ico");
            if (File.Exists(icoPath))
                Icon = new Icon(icoPath);
        }
        catch { }

        ApplyDarkTitleBar();

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = ColorTranslator.FromHtml(_brandService.Current.BgPrimary)
        };
        Controls.Add(_webView);

        _launcher.ProfileStateChanged += (profileId, running) =>
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(() => PostEvent("profileState", new { profileId, running }));
            }
            catch
            {
                // Ignore if window is closing
            }
        };

        Load += async (_, _) => await InitializeWebViewAsync();
        FormClosing += (_, _) =>
        {
            _launcher.StopAll();
            _appProxyBridge.StopAll();
        };
    }

    private static async Task<bool> IsDirectTcpReachableAsync(string host, int port, int timeoutMs = 2500)
    {
        if (string.IsNullOrWhiteSpace(host) || port <= 0) return false;
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await tcp.ConnectAsync(host.Trim(), port, cts.Token);
            return tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static string ExtractRelayHost(string? relayUrl)
    {
        if (string.IsNullOrWhiteSpace(relayUrl)) return "";
        if (Uri.TryCreate(relayUrl.Trim(), UriKind.Absolute, out var u)) return u.Host;
        return "";
    }

    private void SyncAllServicesProxy(string? proxyUrl, string? username = null, string? password = null)
    {
        _cloudSync.ConfigureAppProxy(proxyUrl, username, password);
        _updateService.ConfigureAppProxy(proxyUrl, username, password);
        _relayClient.ConfigureAppProxy();
        _cdpInjector.ConfigureAppProxy();
        BrowserLauncher.ConfigureFaviconProxy();
    }

    private string ApplyAppProxy(AppSettings settings)
    {
        try
        {
            _appProxyBridge.StopBridge("app-proxy");
        }
        catch { }

        if (string.IsNullOrWhiteSpace(settings.AppProxyId))
        {
            SyncAllServicesProxy(null);
            _appProxyStatus = "Direct (no proxy)";
            return _appProxyStatus;
        }

        var px = _storage.LoadProxies().FirstOrDefault(p => p.Id == settings.AppProxyId);
        if (px == null)
        {
            SyncAllServicesProxy(null);
            _appProxyStatus = "Selected proxy not found — using Direct";
            return _appProxyStatus;
        }

        var proto = (px.Protocol ?? "http").ToLowerInvariant();
        if (proto == "wireguard")
        {
            if (string.IsNullOrWhiteSpace(px.WireGuardConfig))
            {
                SyncAllServicesProxy(null);
                _appProxyStatus = $"{px.Name}: missing .conf — using Direct";
                return _appProxyStatus;
            }
            var (ok, socksUrl, err) = _appProxyBridge.StartBridge("app-proxy", px.WireGuardConfig);
            if (!ok)
            {
                SyncAllServicesProxy(null);
                _appProxyStatus = $"App VPN failed: {err}";
                return _appProxyStatus;
            }
            SyncAllServicesProxy(socksUrl);
            _appProxyStatus = $"Routing ProfileVault via {px.Name} (WireGuard)";
            return _appProxyStatus;
        }

        var scheme = proto == "socks5" ? "socks5" : (proto == "https" ? "https" : "http");
        var proxyUrl = $"{scheme}://{px.Host.Trim()}:{px.Port}";
        SyncAllServicesProxy(proxyUrl, px.Username, px.Password);
        _appProxyStatus = $"Routing ProfileVault via {px.Name} ({scheme.ToUpperInvariant()})";
        return _appProxyStatus;
    }

    private void ApplyDarkTitleBar()
    {
        try
        {
            int useDarkMode = 1;
            DwmSetWindowAttribute(Handle, 20, ref useDarkMode, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows builds
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var webViewDataDir = Path.Combine(_storage.TempDir, "webview2");
            Directory.CreateDirectory(webViewDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, webViewDataDir);
            await _webView.EnsureCoreWebView2Async(env);

            var settings = _webView.CoreWebView2.Settings;
            settings.AreDefaultContextMenusEnabled = true;
            settings.IsStatusBarEnabled = false;
            settings.AreDevToolsEnabled = true;

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "app.local",
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow);

            _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            _webView.CoreWebView2.Navigate("https://app.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"WebView2 failed to initialize:\n{ex.Message}\n\nPlease make sure Microsoft Edge WebView2 Runtime is installed.",
                _brandService.Current.AppName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? requestId = null;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl))
                requestId = idEl.GetString();

            var action = root.GetProperty("action").GetString() ?? "";
            var payload = root.TryGetProperty("payload", out var pEl) ? pEl.Clone() : default;

            object? result = await HandleActionAsync(action, payload);
            PostResponse(requestId, true, result, null);
        }
        catch (Exception ex)
        {
            PostResponse(requestId, false, null, ex.Message);
        }
    }

    private async Task<object?> HandleActionAsync(string action, JsonElement payload)
    {
        switch (action)
        {
            case "getInitState":
                return BuildState();

            case "saveProfile":
            {
                var incoming = payload.Deserialize<BrowserProfile>(JsonOptions)
                               ?? throw new InvalidOperationException("Invalid profile payload.");
                var profiles = _storage.LoadProfiles();
                var idx = profiles.FindIndex(p => p.Id == incoming.Id);
                if (string.IsNullOrWhiteSpace(incoming.Id))
                    incoming.Id = Guid.NewGuid().ToString("N")[..12];
                if (incoming.Seed <= 0)
                    incoming.Seed = Random.Shared.Next(10000, 999999999);

                incoming.UpdatedAt = DateTime.UtcNow;
                incoming.PendingSync = true;

                if (idx >= 0)
                {
                    incoming.CreatedAt = profiles[idx].CreatedAt;
                    incoming.LastLaunchedAt = profiles[idx].LastLaunchedAt;
                    profiles[idx] = incoming;
                }
                else
                {
                    incoming.CreatedAt = DateTime.UtcNow;
                    profiles.Insert(0, incoming);
                }
                _storage.SaveProfiles(profiles);

                bool syncedToCloud = false;
                if (_cloudSync.IsAuthenticated)
                {
                    try
                    {
                        await _cloudSync.PushProfileAsync(incoming);
                        incoming.PendingSync = false;
                        _storage.SaveProfiles(profiles);
                        syncedToCloud = true;
                    }
                    catch (Exception ex) when (ex.Message.Contains("limit reached", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("Forbidden", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("suspended", StringComparison.OrdinalIgnoreCase))
                    {
                        if (idx < 0)
                        {
                            profiles.RemoveAll(p => p.Id == incoming.Id);
                            _storage.SaveProfiles(profiles);
                        }
                        throw;
                    }
                    catch
                    {
                        // Leave PendingSync = true so PullAll / Sync Now pushes it later without overwriting
                    }
                }
                return new { profile = incoming, profiles, syncedToCloud };
            }

            case "deleteProfile":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                _launcher.Stop(id);
                var profiles = _storage.LoadProfiles().Where(p => p.Id != id).ToList();
                _storage.SaveProfiles(profiles);
                _storage.DeleteProfileFolder(id);
                if (_cloudSync.IsAuthenticated)
                {
                    _ = Task.Run(async () => { try { await _cloudSync.DeleteProfileRemoteAsync(id); } catch { } });
                }
                return new { profiles };
            }

            case "bulkDeleteProfiles":
            {
                var ids = payload.GetProperty("ids").Deserialize<List<string>>() ?? new List<string>();
                var idSet = new HashSet<string>(ids);
                foreach (var id in ids)
                {
                    _launcher.Stop(id);
                    _storage.DeleteProfileFolder(id);
                }
                var profiles = _storage.LoadProfiles().Where(p => !idSet.Contains(p.Id)).ToList();
                _storage.SaveProfiles(profiles);
                return new { profiles };
            }

            case "duplicateProfile":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                var profiles = _storage.LoadProfiles();
                var src = profiles.FirstOrDefault(p => p.Id == id)
                          ?? throw new InvalidOperationException("Profile not found.");
                var copy = new BrowserProfile
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Name = $"{src.Name} (Copy)",
                    Notes = src.Notes,
                    Tags = new List<string>(src.Tags),
                    Folder = src.Folder,
                    Platform = src.Platform,
                    PlatformVersion = src.PlatformVersion,
                    BrowserBrand = src.BrowserBrand,
                    CpuCores = src.CpuCores,
                    Seed = Random.Shared.Next(10000, 999999999),
                    Timezone = src.Timezone,
                    Language = src.Language,
                    Country = src.Country,
                    StartUrl = src.StartUrl,
                    ProxyId = src.ProxyId,
                    ProxyOverride = src.ProxyOverride,
                    CreatedAt = DateTime.UtcNow
                };
                profiles.Insert(0, copy);
                _storage.SaveProfiles(profiles);
                return new { profile = copy, profiles };
            }

            case "launchProfile":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                var appSettings = _storage.LoadSettings();

                // Load local profile first so newly created local profiles are never lost on launch
                var profiles = _storage.LoadProfiles();
                var profile = profiles.FirstOrDefault(p => p.Id == id)
                              ?? throw new InvalidOperationException("Profile not found.");

                // Best-effort cloud sync for personal vault (never wipes local profiles or blocks offline launch)
                var globalBookmarks = new List<SharedBookmarkItem>();
                if (_cloudSync.IsAuthenticated)
                {
                    try
                    {
                        var (connOk, _) = await _cloudSync.TestConnectionAsync();
                        if (connOk)
                        {
                            // Push this local profile first so server has it before pulling
                            try { await _cloudSync.PushProfileAsync(profile); } catch { }

                            try { await _cloudSync.DownloadAndQueueCookiesAsync(profile.Id); } catch { }

                            try
                            {
                                appSettings = await _cloudSync.FetchAndApplyGlobalPoliciesAsync(appSettings);
                                _policyService.Apply(appSettings);
                            }
                            catch { }

                            try
                            {
                                globalBookmarks = await _cloudSync.ListBookmarksAsync();
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                // Re-read in case local state updated during sync
                profiles = _storage.LoadProfiles();
                profile = profiles.FirstOrDefault(p => p.Id == id) ?? profile;

                // Merge global bookmarks + this profile's own bookmarks (deduplicated by URL)
                try
                {
                    var mergedBookmarks = new List<SharedBookmarkItem>();
                    var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var gb in globalBookmarks)
                    {
                        if (!string.IsNullOrWhiteSpace(gb.Url) && seenUrls.Add(gb.Url.Trim()))
                            mergedBookmarks.Add(gb);
                    }
                    if (!string.IsNullOrWhiteSpace(profile.ProfileBookmarks))
                    {
                        foreach (var rawLine in profile.ProfileBookmarks.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var line = rawLine.Trim();
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            string title;
                            string url;
                            var sep = line.IndexOf('|');
                            if (sep >= 0)
                            {
                                title = line[..sep].Trim();
                                url = line[(sep + 1)..].Trim();
                            }
                            else
                            {
                                url = line;
                                title = line;
                            }
                            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            {
                                url = "https://" + url;
                            }
                            if (seenUrls.Add(url))
                                mergedBookmarks.Add(new SharedBookmarkItem { Title = string.IsNullOrWhiteSpace(title) ? url : title, Url = url });
                        }
                    }
                    // Always include BrowserLeaks bookmark on every profile for quick IP/fingerprint checks
                    var defaultBlUrl = "https://browserleaks.com/ip";
                    if (seenUrls.Add(defaultBlUrl))
                        mergedBookmarks.Add(new SharedBookmarkItem { Title = "BrowserLeaks", Url = defaultBlUrl });

                    if (mergedBookmarks.Count > 0)
                    {
                        var profileDataDir = _storage.GetProfileDataDir(profile.Id);
                        BrowserLauncher.ApplySharedBookmarks(profileDataDir, mergedBookmarks);
                        try
                        {
                            var favCacheDir = Path.Combine(_storage.TempDir, "favicons");
                            await BrowserLauncher.SeedBookmarkFaviconsAsync(profileDataDir, favCacheDir, mergedBookmarks);
                        }
                        catch { }
                    }
                }
                catch { }
                var proxies = _storage.LoadProxies();
                var proxy = string.IsNullOrWhiteSpace(profile.ProxyId)
                    ? null
                    : proxies.FirstOrDefault(p => p.Id == profile.ProxyId);

                var allowDirect = payload.TryGetProperty("allowDirectOnProxyFail", out var adEl) && adEl.ValueKind == JsonValueKind.True;
                var hasAssignedProxy = !string.IsNullOrWhiteSpace(profile.ProxyOverride) || proxy != null;

                // Strict Fail-Closed Proxy Check: if a proxy is assigned, verify it actually connects BEFORE launching!
                if (hasAssignedProxy && !allowDirect)
                {
                    var (pxOk, pxMsg) = await VerifyProxyBeforeLaunchAsync(proxy, profile.ProxyOverride);
                    if (!pxOk)
                    {
                        return new
                        {
                            ok = false,
                            proxyFailed = true,
                            running = false,
                            message = $"Proxy failed to connect: {pxMsg}"
                        };
                    }
                }
                else if (hasAssignedProxy && allowDirect)
                {
                    // User explicitly consented to open without proxy using real IP
                    proxy = null;
                    profile.ProxyOverride = "";
                }

                // Always apply local Chromium policies (Google default search engine, HTTPS-first) even offline
                try
                {
                    _policyService.Apply(appSettings);
                }
                catch { }

                // Pre-fetch VPS Relay info & ensure xray.exe asynchronously — with automatic fallback to local wireproxy.exe if VPS is blocked!
                (string host, int port, string uuid, string publicKey, string shortId, string sni)? vpsRelayInfo = null;
                var launchIsWg = string.IsNullOrWhiteSpace(profile.ProxyOverride) &&
                                 proxy != null &&
                                 string.Equals(proxy.Protocol, "wireguard", StringComparison.OrdinalIgnoreCase);
                if (launchIsWg && appSettings.UseVpsRelay && VpsRelayClient.IsConfigured(appSettings.VpsRelayUrl, appSettings.VpsRelayToken))
                {
                    var relayHost = ExtractRelayHost(appSettings.VpsRelayUrl);
                    var vpsDirectOk = !string.IsNullOrWhiteSpace(relayHost) && await IsDirectTcpReachableAsync(relayHost, 8443, 2500);
                    if (vpsDirectOk)
                    {
                        var xReady = await _launcher.EnsureXrayReadyAsync();
                        if (xReady.ok)
                        {
                            var syncRes = await _relayClient.SyncTunnelAsync(
                                appSettings.VpsRelayUrl, appSettings.VpsRelayToken,
                                proxy!.Id, proxy.WireGuardConfig, proxy.Name, proxy.Country);
                            if (syncRes.ok)
                            {
                                var st = await _relayClient.GetStatusAsync(appSettings.VpsRelayUrl, appSettings.VpsRelayToken);
                                if (st.Ok && await IsDirectTcpReachableAsync(st.Host, st.XrayPort, 2000))
                                {
                                    vpsRelayInfo = (st.Host, st.XrayPort, syncRes.uuid, st.RealityPublicKey, st.RealityShortId, st.RealitySni);
                                }
                            }
                        }
                    }
                    // If vpsRelayInfo is still null, BrowserLauncher automatically falls back to local wireproxy.exe (same .conf, same country!)
                }

                var (ok, message, debugPort) = _launcher.Launch(profile, proxy, appSettings, vpsRelayInfo);
                if (!ok)
                    throw new InvalidOperationException(message);

                profile.DebugPort = debugPort;
                profile.LastLaunchedAt = DateTime.UtcNow;
                _storage.SaveProfiles(profiles);
                return new { message, debugPort, running = true };
            }

            case "stopProfile":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                int syncedCookies = 0;
                // Sync encrypted cookies for this user's own profile to cloud
                if (_cloudSync.IsAuthenticated && _launcher.IsRunning(id))
                {
                    var profile = _storage.LoadProfiles().FirstOrDefault(p => p.Id == id);
                    if (profile != null && profile.DebugPort > 0)
                    {
                        PostEvent("syncStatus", new { profileId = id, state = "syncing", message = $"Syncing \"{profile.Name}\" cookies to cloud..." });
                        try
                        {
                            await _cloudSync.PushProfileAsync(profile);
                            var cookiesJson = await _cdpInjector.ExportCookiesAsync(profile.DebugPort);
                            syncedCookies = await _cloudSync.UploadCookiesEncryptedAsync(id, cookiesJson);
                            PostEvent("syncStatus", new { profileId = id, state = "done", message = $"Synced {syncedCookies} encrypted cookies for \"{profile.Name}\" to cloud!" });
                        }
                        catch (Exception ex)
                        {
                            PostEvent("syncStatus", new { profileId = id, state = "error", message = $"Cloud sync failed: {ex.Message}" });
                        }
                    }
                }
                _launcher.Stop(id);
                // Harvest & encrypt any passwords saved inside Chromium's Login Data to cloud
                try
                {
                    var pwSvc = new BrowserPasswordService();
                    var extracted = pwSvc.ExtractFromProfile(_storage.GetProfileDataDir(id));
                    if (extracted.Count > 0)
                    {
                        var allProfiles = _storage.LoadProfiles();
                        var pObj = allProfiles.FirstOrDefault(p => p.Id == id);
                        if (pObj != null)
                        {
                            pObj.SavedPasswords = BrowserPasswordService.Merge(pObj.SavedPasswords, extracted);
                            pObj.UpdatedAt = DateTime.UtcNow;
                            pObj.PendingSync = true;
                            _storage.SaveProfiles(allProfiles);
                            if (_cloudSync.IsAuthenticated)
                            {
                                try
                                {
                                    await _cloudSync.PushProfileAsync(pObj);
                                    pObj.PendingSync = false;
                                    _storage.SaveProfiles(allProfiles);
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch { }
                return new { running = false, syncedCookies };
            }

            case "getAllProxiesSubQr":
            {
                var appSettings = _storage.LoadSettings();
                if (!appSettings.UseVpsRelay || !VpsRelayClient.IsConfigured(appSettings.VpsRelayUrl, appSettings.VpsRelayToken))
                    throw new InvalidOperationException("Enable VPS Relay in Settings first.");

                var st = await _relayClient.GetStatusAsync(appSettings.VpsRelayUrl, appSettings.VpsRelayToken);
                if (!st.Ok || string.IsNullOrWhiteSpace(st.SubscriptionUrl))
                    throw new InvalidOperationException(st.Error ?? "Could not get subscription link from VPS.");

                using var generator = new QRCoder.QRCodeGenerator();
                using var data = generator.CreateQrCode(st.SubscriptionUrl, QRCoder.QRCodeGenerator.ECCLevel.M);
                using var qr = new QRCoder.PngByteQRCode(data);
                var qrDataUri = "data:image/png;base64," + Convert.ToBase64String(qr.GetGraphic(8));
                return new { ok = true, qrDataUri, vlessUri = st.SubscriptionUrl, count = st.TunnelsCount + 1 };
            }

            case "getProxyQr":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                var px = _storage.LoadProxies().FirstOrDefault(p => p.Id == id)
                         ?? throw new InvalidOperationException("Proxy not found.");
                var appSettings = _storage.LoadSettings();
                if (!appSettings.UseVpsRelay || !VpsRelayClient.IsConfigured(appSettings.VpsRelayUrl, appSettings.VpsRelayToken))
                    throw new InvalidOperationException("Enable VPS Relay in Settings first to generate mobile QR codes.");
                if (!string.Equals(px.Protocol, "wireguard", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Mobile QR code is available for Surfshark/WireGuard tunnels synced to VPS Relay.");

                var syncRes = await _relayClient.SyncTunnelAsync(
                    appSettings.VpsRelayUrl, appSettings.VpsRelayToken,
                    px.Id, px.WireGuardConfig, px.Name, px.Country);
                if (!syncRes.ok)
                    throw new InvalidOperationException($"VPS Relay sync failed: {syncRes.error}");

                var st = await _relayClient.GetStatusAsync(appSettings.VpsRelayUrl, appSettings.VpsRelayToken);
                if (!st.Ok)
                    throw new InvalidOperationException($"VPS Relay status failed: {st.Error}");

                var label = Uri.EscapeDataString($"PV-{(string.IsNullOrWhiteSpace(px.Name) ? px.Country : px.Name)}");
                var vlessUri = $"vless://{syncRes.uuid}@{st.Host}:{st.XrayPort}?encryption=none&flow=xtls-rprx-vision&security=reality&sni={st.RealitySni}&fp=chrome&pbk={st.RealityPublicKey}&sid={st.RealityShortId}&type=tcp#{label}";
                using var generator = new QRCoder.QRCodeGenerator();
                using var data = generator.CreateQrCode(vlessUri, QRCoder.QRCodeGenerator.ECCLevel.M);
                using var qr = new QRCoder.PngByteQRCode(data);
                var qrDataUri = "data:image/png;base64," + Convert.ToBase64String(qr.GetGraphic(8));
                return new { ok = true, qrDataUri, vlessUri, name = px.Name, country = px.Country };
            }

            case "testProxy":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                var proxies = _storage.LoadProxies();
                var px = proxies.FirstOrDefault(p => p.Id == id)
                         ?? throw new InvalidOperationException("Proxy not found.");

                var isWg = string.Equals(px.Protocol, "wireguard", StringComparison.OrdinalIgnoreCase);
                var appSettings = _storage.LoadSettings();
                var usedDirectFallback = false;
                if (isWg && appSettings.UseVpsRelay && VpsRelayClient.IsConfigured(appSettings.VpsRelayUrl, appSettings.VpsRelayToken))
                {
                    var relayHost = ExtractRelayHost(appSettings.VpsRelayUrl);
                    var vpsDirectOk = !string.IsNullOrWhiteSpace(relayHost) && await IsDirectTcpReachableAsync(relayHost, 8443, 2500);
                    if (vpsDirectOk)
                    {
                        // Test directly through VPS Relay (matches real browser path!)
                        var syncRes = await _relayClient.SyncTunnelAsync(
                            appSettings.VpsRelayUrl, appSettings.VpsRelayToken,
                            px.Id, px.WireGuardConfig, px.Name, px.Country);
                        if (syncRes.ok)
                        {
                            var tRes = await _relayClient.TestTunnelAsync(appSettings.VpsRelayUrl, appSettings.VpsRelayToken, px.Id);
                            if (tRes.ok)
                                return new { ok = true, ip = tRes.ip, country = tRes.country, city = tRes.city, message = tRes.message };
                        }
                    }
                    usedDirectFallback = true;
                }

                WireGuardBridgeService? tempBridge = null;
                var tempId = "test-" + Guid.NewGuid().ToString("N")[..8];
                try
                {
                    string curlProxyArg;
                    if (isWg)
                    {
                        tempBridge = new WireGuardBridgeService(_storage);
                        var (ok, socksUrl, err) = tempBridge.StartBridge(tempId, px.WireGuardConfig);
                        if (!ok)
                            return new { ok = false, message = err };
                        curlProxyArg = $"--socks5-hostname {socksUrl.Replace("socks5://", "")}";
                    }
                    else
                    {
                        var scheme = string.IsNullOrWhiteSpace(px.Protocol) ? "http" : px.Protocol.ToLowerInvariant();
                        var auth = !string.IsNullOrWhiteSpace(px.Username)
                            ? $"{px.Username}:{px.Password}@"
                            : "";
                        if (scheme == "socks5")
                            curlProxyArg = $"--socks5-hostname {auth}{px.Host}:{px.Port}";
                        else
                            curlProxyArg = $"-x {scheme}://{auth}{px.Host}:{px.Port}";
                    }

                    // Try fast primary + fallback IP lookup services so Surfshark rate-limits on one site don't show false failures
                    var endpoints = new[]
                    {
                        "http://ip-api.com/json/?fields=status,message,query,country,countryCode,city,isp",
                        "https://ipinfo.io/json",
                        "https://api.ipify.org?format=json"
                    };
                    string lastErr = "";
                    foreach (var ep in endpoints)
                    {
                        var psi = new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "curl.exe",
                            Arguments = $"-sS --max-time 12 {curlProxyArg} {ep}",
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        using var proc = System.Diagnostics.Process.Start(psi);
                        if (proc == null) continue;
                        var stdout = await proc.StandardOutput.ReadToEndAsync();
                        var stderr = await proc.StandardError.ReadToEndAsync();
                        await proc.WaitForExitAsync();

                        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                        {
                            lastErr = stderr;
                            continue;
                        }
                        try
                        {
                            using var doc = JsonDocument.Parse(stdout);
                            var r = doc.RootElement;
                            if (r.TryGetProperty("status", out var st) && st.GetString() == "success")
                            {
                                var ip = r.TryGetProperty("query", out var ipEl) ? ipEl.GetString() ?? "" : "";
                                var country = r.TryGetProperty("country", out var cEl) ? cEl.GetString() ?? "" : "";
                                var cc = r.TryGetProperty("countryCode", out var ccEl) ? ccEl.GetString() ?? "" : "";
                                var city = r.TryGetProperty("city", out var ctEl) ? ctEl.GetString() ?? "" : "";
                                var isp = r.TryGetProperty("isp", out var ispEl) ? ispEl.GetString() ?? "" : "";
                                return new { ok = true, ip, country, countryCode = cc, city, isp, message = $"{ip} · {country}{(string.IsNullOrWhiteSpace(city) ? "" : ", " + city)}{(usedDirectFallback ? " (Direct Fallback)" : "")}" };
                            }
                            if (r.TryGetProperty("ip", out var ipOnlyEl))
                            {
                                var ip = ipOnlyEl.GetString() ?? "";
                                var cc = r.TryGetProperty("country", out var ccEl) ? ccEl.GetString() ?? "" : "";
                                var city = r.TryGetProperty("city", out var ctEl) ? ctEl.GetString() ?? "" : "";
                                var loc = string.IsNullOrWhiteSpace(cc) ? "Connected" : (string.IsNullOrWhiteSpace(city) ? cc : $"{cc}, {city}");
                                return new { ok = true, ip, country = cc, countryCode = cc, city, isp = "", message = $"{ip} · {loc}" };
                            }
                        }
                        catch { }
                    }
                    var wgLog = isWg && tempBridge != null ? tempBridge.GetBridgeLog(tempId) : "";
                    return new { ok = false, message = BuildSpecificProxyFailureMessage(lastErr, wgLog) };
                }
                catch (Exception ex)
                {
                    return new { ok = false, message = ex.Message };
                }
                finally
                {
                    tempBridge?.StopBridge(tempId);
                }
            }

            case "saveProxy":
            {
                var incoming = payload.Deserialize<ProxyConfig>(JsonOptions)
                               ?? throw new InvalidOperationException("Invalid proxy payload.");
                if (string.IsNullOrWhiteSpace(incoming.Id))
                    incoming.Id = Guid.NewGuid().ToString("N")[..12];
                if (string.Equals(incoming.Protocol, "wireguard", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(incoming.WireGuardConfig))
                        throw new InvalidOperationException("Paste or load a Surfshark / WireGuard .conf file.");
                    if (string.IsNullOrWhiteSpace(incoming.Host))
                        incoming.Host = "WireGuard Tunnel";
                }
                var proxies = _storage.LoadProxies();
                var idx = proxies.FindIndex(p => p.Id == incoming.Id);
                if (idx >= 0)
                {
                    if (!proxies[idx].IsOwner && !_cloudSync.IsAdmin)
                        throw new InvalidOperationException("Shared admin proxies are read-only and cannot be edited.");
                    incoming.IsOwner = proxies[idx].IsOwner;
                    proxies[idx] = incoming;
                }
                else
                {
                    incoming.IsOwner = true;
                    proxies.Insert(0, incoming);
                }
                _storage.SaveProxies(proxies);
                var relaySettings = _storage.LoadSettings();
                if (string.Equals(incoming.Protocol, "wireguard", StringComparison.OrdinalIgnoreCase) &&
                    relaySettings.UseVpsRelay &&
                    VpsRelayClient.IsConfigured(relaySettings.VpsRelayUrl, relaySettings.VpsRelayToken) &&
                    !string.IsNullOrWhiteSpace(incoming.WireGuardConfig))
                {
                    try
                    {
                        await _relayClient.SyncTunnelAsync(
                            relaySettings.VpsRelayUrl, relaySettings.VpsRelayToken,
                            incoming.Id, incoming.WireGuardConfig, incoming.Name, incoming.Country);
                    }
                    catch { }
                }
                if (_cloudSync.IsAuthenticated)
                {
                    try { await _cloudSync.PushProxyAsync(incoming); } catch { }
                }
                return new { proxy = incoming, proxies };
            }

            case "deleteProxy":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                var currentProxies = _storage.LoadProxies();
                var target = currentProxies.FirstOrDefault(p => p.Id == id);
                if (target != null && !target.IsOwner && !_cloudSync.IsAdmin)
                    throw new InvalidOperationException("Shared admin proxies cannot be deleted.");
                var proxies = currentProxies.Where(p => p.Id != id).ToList();
                _storage.SaveProxies(proxies);
                var delRelaySettings = _storage.LoadSettings();
                if (delRelaySettings.UseVpsRelay && VpsRelayClient.IsConfigured(delRelaySettings.VpsRelayUrl, delRelaySettings.VpsRelayToken))
                {
                    try { await _relayClient.DeleteTunnelAsync(delRelaySettings.VpsRelayUrl, delRelaySettings.VpsRelayToken, id); } catch { }
                }
                if (_cloudSync.IsAuthenticated)
                {
                    try { await _cloudSync.DeleteProxyRemoteAsync(id); } catch { }
                }
                return new { proxies };
            }

            case "saveSettings":
            {
                var incoming = payload.Deserialize<AppSettings>(JsonOptions)
                               ?? throw new InvalidOperationException("Invalid settings payload.");
                var prev = _storage.LoadSettings();
                var proxyChanged = !string.Equals(prev.AppProxyId ?? "", incoming.AppProxyId ?? "", StringComparison.Ordinal);
                _storage.SaveSettings(incoming);
                var proxyStatus = proxyChanged ? ApplyAppProxy(incoming) : _appProxyStatus;
                return new
                {
                    settings = incoming,
                    engineAvailable = _launcher.IsEngineAvailable(incoming),
                    resolvedEnginePath = _launcher.ResolveEnginePath(incoming),
                    appProxyStatus = proxyStatus,
                    proxyChanged
                };
            }

            case "saveBrand":
            {
                var incoming = payload.Deserialize<BrandConfig>(JsonOptions)
                               ?? throw new InvalidOperationException("Invalid brand payload.");
                var saved = _brandService.SaveBrand(incoming);
                Text = $"{saved.AppName} — {saved.Tagline}";
                return new
                {
                    brand = saved,
                    logoDataUri = _brandService.LogoDataUri
                };
            }

            case "browseEngine":
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select Fingerprint-Chromium chrome.exe",
                    Filter = "Chrome Executable (chrome.exe)|chrome.exe|Executables (*.exe)|*.exe",
                    CheckFileExists = true
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    return new { path = dlg.FileName };
                return new { path = (string?)null };
            }

            case "openFolder":
            {
                var kind = payload.TryGetProperty("kind", out var kEl) ? kEl.GetString() : "root";
                string target = kind switch
                {
                    "profiles" => _storage.ProfilesDir,
                    "engine" => _storage.EngineDir,
                    "rules" => _storage.RulesDir,
                    "brand" => _brandService.BrandDirectory,
                    "profile" => _storage.GetProfileDataDir(payload.GetProperty("profileId").GetString() ?? ""),
                    _ => _storage.RootDir
                };
                Directory.CreateDirectory(target);
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                return new { opened = target };
            }

            case "openExternal":
            {
                var url = payload.GetProperty("url").GetString() ?? "";
                if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                }
                return new { ok = true };
            }

            case "applyPolicies":
            {
                var incoming = payload.Deserialize<AppSettings>(JsonOptions) ?? _storage.LoadSettings();
                var current = _storage.LoadSettings();
                current.LockDevTools = incoming.LockDevTools;
                current.BlockExtensions = incoming.BlockExtensions;
                current.BlockedUrls = incoming.BlockedUrls ?? new List<string>();
                current.AllowedUrls = incoming.AllowedUrls ?? new List<string>();
                if (!string.IsNullOrWhiteSpace(incoming.DefaultStartUrl))
                    current.DefaultStartUrl = incoming.DefaultStartUrl.Trim();
                _storage.SaveSettings(current);

                if (_cloudSync.IsAuthenticated && _cloudSync.IsAdmin)
                {
                    await _cloudSync.SaveGlobalPoliciesAsync(current);
                }

                var (ok, message) = _policyService.Apply(current);
                return new
                {
                    ok = true,
                    message = _cloudSync.IsAdmin
                        ? (ok ? "Global policies saved to server & applied locally!" : "Global policies saved to server! (Local HKCU restricted, URL blocking still enforced via CDP.)")
                        : message,
                    policyStatus = _policyService.GetStatus(),
                    settings = current
                };
            }

            case "adminListUsers":
            {
                var users = await _cloudSync.AdminListUsersAsync();
                return new { users };
            }

            case "adminCreateUser":
            {
                var email = payload.GetProperty("email").GetString() ?? "";
                var password = payload.GetProperty("password").GetString() ?? "";
                var displayName = payload.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
                var role = payload.TryGetProperty("role", out var rEl) ? rEl.GetString() ?? "user" : "user";
                int? planId = payload.TryGetProperty("planId", out var pidEl) && pidEl.ValueKind == JsonValueKind.Number ? pidEl.GetInt32() : null;
                var plan = payload.TryGetProperty("plan", out var plEl) ? plEl.GetString() ?? "Free" : "Free";
                var maxProfiles = payload.TryGetProperty("maxProfiles", out var mpEl) && mpEl.ValueKind == JsonValueKind.Number ? mpEl.GetInt32() : 3;
                var allowShared = payload.TryGetProperty("allowSharedProxies", out var aspEl) && aspEl.ValueKind == JsonValueKind.True;
                await _cloudSync.AdminCreateUserV2Async(email, password, displayName, role, planId, plan, maxProfiles, allowShared);
                var users = await _cloudSync.AdminListUsersAsync();
                return new { ok = true, users };
            }

            case "adminUpdateUser":
            {
                var userId = payload.GetProperty("userId").GetInt32();
                int? planId = payload.TryGetProperty("planId", out var pidEl) && pidEl.ValueKind == JsonValueKind.Number ? pidEl.GetInt32() : null;
                var plan = payload.TryGetProperty("plan", out var plEl) ? plEl.GetString() ?? "Free" : "Free";
                var maxProfiles = payload.TryGetProperty("maxProfiles", out var mpEl) && mpEl.ValueKind == JsonValueKind.Number ? mpEl.GetInt32() : 3;
                var allowShared = payload.TryGetProperty("allowSharedProxies", out var aspEl) && aspEl.ValueKind == JsonValueKind.True;
                var status = payload.TryGetProperty("status", out var stEl) ? stEl.GetString() ?? "active" : "active";
                await _cloudSync.AdminUpdateUserAsync(userId, planId, plan, maxProfiles, allowShared, status);
                var users = await _cloudSync.AdminListUsersAsync();
                return new { ok = true, users };
            }

            case "adminDeleteUser":
            {
                var userId = payload.GetProperty("userId").GetInt32();
                await _cloudSync.AdminDeleteUserAsync(userId);
                var users = await _cloudSync.AdminListUsersAsync();
                return new { ok = true, users };
            }

            case "adminListPlans":
            {
                var plans = await _cloudSync.AdminListPlansAsync();
                return new { plans };
            }

            case "adminCreatePlan":
            {
                var name = payload.GetProperty("name").GetString() ?? "";
                var desc = payload.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? "" : "";
                var maxProfiles = payload.TryGetProperty("maxProfiles", out var mpEl) ? mpEl.GetInt32() : 3;
                var allowShared = payload.TryGetProperty("allowSharedProxies", out var aspEl) && aspEl.ValueKind == JsonValueKind.True;
                var isDefault = payload.TryGetProperty("isDefaultSignup", out var defEl) && defEl.ValueKind == JsonValueKind.True;
                await _cloudSync.AdminCreatePlanAsync(name, desc, maxProfiles, allowShared, isDefault);
                var plans = await _cloudSync.AdminListPlansAsync();
                return new { ok = true, plans };
            }

            case "adminUpdatePlan":
            {
                var planId = payload.GetProperty("id").GetInt32();
                var name = payload.GetProperty("name").GetString() ?? "";
                var desc = payload.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? "" : "";
                var maxProfiles = payload.TryGetProperty("maxProfiles", out var mpEl) ? mpEl.GetInt32() : 3;
                var allowShared = payload.TryGetProperty("allowSharedProxies", out var aspEl) && aspEl.ValueKind == JsonValueKind.True;
                var isDefault = payload.TryGetProperty("isDefaultSignup", out var defEl) && defEl.ValueKind == JsonValueKind.True;
                await _cloudSync.AdminUpdatePlanAsync(planId, name, desc, maxProfiles, allowShared, isDefault);
                var plans = await _cloudSync.AdminListPlansAsync();
                return new { ok = true, plans };
            }

            case "adminSetDefaultPlan":
            {
                var planId = payload.GetProperty("id").GetInt32();
                await _cloudSync.AdminSetDefaultPlanAsync(planId);
                var plans = await _cloudSync.AdminListPlansAsync();
                return new { ok = true, plans };
            }

            case "adminDeletePlan":
            {
                var planId = payload.GetProperty("id").GetInt32();
                await _cloudSync.AdminDeletePlanAsync(planId);
                var plans = await _cloudSync.AdminListPlansAsync();
                return new { ok = true, plans };
            }

            case "adminGetSmtp":
            {
                var smtp = await _cloudSync.AdminGetSmtpAsync();
                return new { smtp };
            }

            case "adminSaveSmtp":
            {
                var host = payload.TryGetProperty("host", out var hEl) ? hEl.GetString() ?? "" : "";
                var port = payload.TryGetProperty("port", out var pEl) ? pEl.GetInt32() : 587;
                var enc = payload.TryGetProperty("encryption", out var eEl) ? eEl.GetString() ?? "tls" : "tls";
                var user = payload.TryGetProperty("username", out var uEl) ? uEl.GetString() ?? "" : "";
                var pass = payload.TryGetProperty("password", out var pwEl) ? pwEl.GetString() ?? "" : "";
                var fromEmail = payload.TryGetProperty("fromEmail", out var feEl) ? feEl.GetString() ?? "" : "";
                var fromName = payload.TryGetProperty("fromName", out var fnEl) ? fnEl.GetString() ?? "ProfileVault" : "ProfileVault";
                var signupEnabled = !payload.TryGetProperty("signupEnabled", out var seEl) || seEl.ValueKind != JsonValueKind.False;
                await _cloudSync.AdminSaveSmtpAsync(host, port, enc, user, pass, fromEmail, fromName, signupEnabled);
                return new { ok = true, message = "SMTP settings saved!" };
            }

            case "adminTestSmtp":
            {
                var toEmail = payload.TryGetProperty("toEmail", out var tEl) ? tEl.GetString() ?? "" : "";
                var msg = await _cloudSync.AdminTestSmtpAsync(toEmail);
                return new { ok = true, message = msg };
            }

            case "cloudSignupRequest":
            {
                var email = payload.GetProperty("email").GetString() ?? "";
                var password = payload.GetProperty("password").GetString() ?? "";
                var displayName = payload.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
                var apiUrl = payload.TryGetProperty("apiUrl", out var au) ? au.GetString() : null;
                var msg = await _cloudSync.SignupRequestAsync(email, password, displayName, apiUrl);
                return new { ok = true, message = msg };
            }

            case "cloudSignupVerify":
            {
                var email = payload.GetProperty("email").GetString() ?? "";
                var password = payload.GetProperty("password").GetString() ?? "";
                var code = payload.GetProperty("code").GetString() ?? "";
                var apiUrl = payload.TryGetProperty("apiUrl", out var au) ? au.GetString() : null;
                return await _cloudSync.SignupVerifyAsync(email, password, code, apiUrl);
            }

            case "cloudRefreshMe":
            {
                var auth = await _cloudSync.RefreshMeAsync();
                return new { auth };
            }

            case "adminUpdateCredits":
            {
                var userId = payload.GetProperty("userId").GetInt32();
                var credits = payload.GetProperty("credits").GetInt32();
                var genCost = payload.GetProperty("generationCost").GetInt32();
                await _cloudSync.AdminUpdateCreditsAsync(userId, credits, genCost);
                var users = await _cloudSync.AdminListUsersAsync();
                return new { ok = true, users };
            }

            case "adminGetSettings":
            {
                var flowVideoCost = await _cloudSync.AdminGetFlowVideoCostAsync();
                return new { flowVideoCost };
            }

            case "adminSaveSettings":
            {
                var cost = payload.GetProperty("flowVideoCost").GetInt32();
                var saved = await _cloudSync.AdminSaveFlowVideoCostAsync(cost);
                return new { ok = true, flowVideoCost = saved };
            }

            case "listBookmarks":
            {
                var bookmarks = await _cloudSync.ListBookmarksAsync();
                return new { bookmarks };
            }

            case "addBookmark":
            {
                var title = payload.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                var url = payload.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
                await _cloudSync.AddBookmarkAsync(title, url);
                var bookmarks = await _cloudSync.ListBookmarksAsync();
                return new { ok = true, bookmarks };
            }

            case "deleteBookmark":
            {
                var id = payload.GetProperty("id").GetInt32();
                await _cloudSync.DeleteBookmarkAsync(id);
                var bookmarks = await _cloudSync.ListBookmarksAsync();
                return new { ok = true, bookmarks };
            }

            case "testAppProxy":
            {
                var (ok, ipInfo, msg) = await _cloudSync.TestAppProxyLiveAsync();
                _appProxyStatus = ok ? msg : $"Failed: {msg}";
                return new { ok, ipInfo, message = _appProxyStatus };
            }

            case "testConnection":
            {
                var (ok, msg) = await _cloudSync.TestConnectionAsync();
                return new { ok, message = msg };
            }

            case "getMyCredits":
            {
                var (credits, cost, unlimited) = await _cloudSync.GetMyCreditsAsync();
                return new { credits, generationCost = cost, unlimited };
            }

            case "adminAssignProfiles":
            {
                var userId = payload.GetProperty("userId").GetInt32();
                var assigned = payload.TryGetProperty("assignedProfileIds", out var apEl)
                    ? apEl.Deserialize<List<string>>() ?? new List<string>()
                    : new List<string>();
                await _cloudSync.AdminAssignProfilesAsync(userId, assigned);
                var users = await _cloudSync.AdminListUsersAsync();
                return new { ok = true, users };
            }

            case "syncGlobalPolicies":
            {
                var current = _storage.LoadSettings();
                if (_cloudSync.IsAuthenticated)
                {
                    current = await _cloudSync.FetchAndApplyGlobalPoliciesAsync(current);
                    _policyService.Apply(current);
                }
                return new { settings = current, policyStatus = _policyService.GetStatus() };
            }

            case "checkUpdates":
            {
                var s = _storage.LoadSettings();
                return await _updateService.CheckAsync(s);
            }

            case "downloadEngine":
            {
                var s = _storage.LoadSettings();
                var (ok, message) = await _updateService.DownloadEngineAsync(s);
                if (!ok) throw new InvalidOperationException(message);
                return new
                {
                    ok = true,
                    message,
                    engineAvailable = _launcher.IsEngineAvailable(s),
                    resolvedEnginePath = _launcher.ResolveEnginePath(s),
                    engineVersion = _updateService.GetLocalEngineVersion()
                };
            }

            case "importCookies":
            {
                var profileId = payload.GetProperty("profileId").GetString() ?? "";
                var raw = payload.GetProperty("raw").GetString() ?? "";
                var cookies = _cookieService.Parse(raw);
                if (cookies.Count == 0)
                    throw new InvalidOperationException("No valid cookies found. Use JSON (Cookie-Editor/Dolphin) or Netscape format.");

                var profile = _storage.LoadProfiles().FirstOrDefault(p => p.Id == profileId);
                if (profile != null && _launcher.IsRunning(profileId) && profile.DebugPort > 0)
                {
                    var injected = await _cdpInjector.ImportCookiesLiveAsync(profile.DebugPort, cookies);
                    return new { count = injected, mode = "live", message = $"Imported {injected} cookies live into running browser!" };
                }

                var queued = _cookieService.SavePending(profileId, raw);
                return new { count = queued, mode = "queued", message = $"Saved {queued} cookies — they will load automatically when you start this profile." };
            }

            case "exportCookies":
            {
                var profileId = payload.GetProperty("profileId").GetString() ?? "";
                var profile = _storage.LoadProfiles().FirstOrDefault(p => p.Id == profileId)
                              ?? throw new InvalidOperationException("Profile not found.");
                if (!_launcher.IsRunning(profileId) || profile.DebugPort <= 0)
                    throw new InvalidOperationException("Start the profile first to export its live cookies.");

                var json = await _cdpInjector.ExportCookiesAsync(profile.DebugPort);
                return new { json };
            }

            case "listProfileExtensions":
            {
                var id = payload.GetProperty("profileId").GetString() ?? "";
                var pObj = _storage.LoadProfiles().FirstOrDefault(p => p.Id == id);
                var extSvc = new ExtensionService(_storage);
                var items = extSvc.GetInstalledInfos(pObj?.InstalledExtensionIds);
                return new { extensions = items };
            }

            case "installExtensionFromUrl":
            {
                var id = payload.GetProperty("profileId").GetString() ?? "";
                var urlOrId = payload.GetProperty("urlOrId").GetString() ?? "";
                var profiles = _storage.LoadProfiles();
                var pObj = profiles.FirstOrDefault(p => p.Id == id)
                           ?? throw new InvalidOperationException("Save the profile first before installing extensions.");
                var extSvc = new ExtensionService(_storage);
                var info = await extSvc.InstallFromWebStoreAsync(urlOrId);
                pObj.InstalledExtensionIds ??= new List<string>();
                if (!pObj.InstalledExtensionIds.Contains(info.Id, StringComparer.OrdinalIgnoreCase))
                    pObj.InstalledExtensionIds.Add(info.Id);
                _storage.SaveProfiles(profiles);
                var items = extSvc.GetInstalledInfos(pObj.InstalledExtensionIds);
                return new { ok = true, installed = info, extensions = items, profiles, message = $"Installed {info.Name} v{info.Version}! Restart browser if running." };
            }

            case "installExtensionFromFile":
            {
                var id = payload.GetProperty("profileId").GetString() ?? "";
                var profiles = _storage.LoadProfiles();
                var pObj = profiles.FirstOrDefault(p => p.Id == id)
                           ?? throw new InvalidOperationException("Save the profile first before installing extensions.");
                using var dlg = new OpenFileDialog
                {
                    Title = "Select Chrome Extension (.crx or .zip)",
                    Filter = "Chrome Extension (*.crx;*.zip)|*.crx;*.zip|All Files (*.*)|*.*",
                    CheckFileExists = true
                };
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return new { cancelled = true };
                var extSvc = new ExtensionService(_storage);
                var info = extSvc.InstallFromFile(dlg.FileName);
                pObj.InstalledExtensionIds ??= new List<string>();
                if (!pObj.InstalledExtensionIds.Contains(info.Id, StringComparer.OrdinalIgnoreCase))
                    pObj.InstalledExtensionIds.Add(info.Id);
                _storage.SaveProfiles(profiles);
                var items = extSvc.GetInstalledInfos(pObj.InstalledExtensionIds);
                return new { ok = true, installed = info, extensions = items, profiles, message = $"Installed {info.Name} v{info.Version}! Restart browser if running." };
            }

            case "removeProfileExtension":
            {
                var id = payload.GetProperty("profileId").GetString() ?? "";
                var extId = payload.GetProperty("extId").GetString() ?? "";
                var profiles = _storage.LoadProfiles();
                var pObj = profiles.FirstOrDefault(p => p.Id == id)
                           ?? throw new InvalidOperationException("Profile not found.");
                pObj.InstalledExtensionIds = (pObj.InstalledExtensionIds ?? new List<string>())
                    .Where(x => !string.Equals(x, extId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                _storage.SaveProfiles(profiles);
                var extSvc = new ExtensionService(_storage);
                return new { ok = true, extensions = extSvc.GetInstalledInfos(pObj.InstalledExtensionIds), profiles };
            }

            case "browseWireGuardConf":
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select Surfshark / WireGuard .conf File",
                    Filter = "WireGuard Config (*.conf)|*.conf|All Files (*.*)|*.*",
                    CheckFileExists = true
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    return new { content = File.ReadAllText(dlg.FileName), fileName = Path.GetFileName(dlg.FileName) };
                return new { content = (string?)null };
            }

            case "browseWireGuardConfsBulk":
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select Multiple Surfshark / WireGuard .conf Files",
                    Filter = "WireGuard Config (*.conf)|*.conf|All Files (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = true
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    var files = dlg.FileNames.Select(f => new
                    {
                        content = File.ReadAllText(f),
                        fileName = Path.GetFileName(f)
                    }).ToList();
                    return new { files };
                }
                return new { files = Array.Empty<object>() };
            }

            case "syncProfilePasswords":
            {
                var id = payload.GetProperty("id").GetString() ?? "";
                var pwSvc = new BrowserPasswordService();
                var extracted = pwSvc.ExtractFromProfile(_storage.GetProfileDataDir(id));
                var allProfiles = _storage.LoadProfiles();
                var pObj = allProfiles.FirstOrDefault(p => p.Id == id)
                           ?? throw new InvalidOperationException("Profile not found.");
                pObj.SavedPasswords = BrowserPasswordService.Merge(pObj.SavedPasswords, extracted);
                pObj.UpdatedAt = DateTime.UtcNow;
                pObj.PendingSync = true;
                _storage.SaveProfiles(allProfiles);
                bool synced = false;
                if (_cloudSync.IsAuthenticated)
                {
                    try
                    {
                        await _cloudSync.PushProfileAsync(pObj);
                        pObj.PendingSync = false;
                        _storage.SaveProfiles(allProfiles);
                        synced = true;
                    }
                    catch { }
                }
                return new
                {
                    ok = true,
                    found = extracted.Count,
                    savedPasswords = pObj.SavedPasswords,
                    profiles = allProfiles,
                    syncedToCloud = synced,
                    message = extracted.Count > 0
                        ? $"Synced {extracted.Count} browser password{(extracted.Count == 1 ? "" : "s")}{(synced ? " to cloud (encrypted)!" : " locally!")}"
                        : "No saved passwords found in this browser yet."
                };
            }

            case "browseCookiesFile":
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select Cookies File",
                    Filter = "Cookie Files (*.json;*.txt)|*.json;*.txt|All Files (*.*)|*.*",
                    CheckFileExists = true
                };
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    return new { content = File.ReadAllText(dlg.FileName), fileName = Path.GetFileName(dlg.FileName) };
                return new { content = (string?)null };
            }

            case "cloudRegister":
            {
                var email = payload.GetProperty("email").GetString() ?? "";
                var password = payload.GetProperty("password").GetString() ?? "";
                var displayName = payload.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
                var apiUrl = payload.TryGetProperty("apiUrl", out var au) ? au.GetString() : null;
                var auth = await _cloudSync.RegisterAsync(email, password, displayName, apiUrl);
                return new { auth };
            }

            case "cloudLogin":
            {
                var email = payload.GetProperty("email").GetString() ?? "";
                var password = payload.GetProperty("password").GetString() ?? "";
                var apiUrl = payload.TryGetProperty("apiUrl", out var au) ? au.GetString() : null;
                return await _cloudSync.LoginAsync(email, password, apiUrl);
            }

            case "cloudVerify2fa":
            {
                var challenge = payload.GetProperty("challengeToken").GetString() ?? "";
                var code = payload.GetProperty("code").GetString() ?? "";
                var email = payload.GetProperty("email").GetString() ?? "";
                var password = payload.GetProperty("password").GetString() ?? "";
                var apiUrl = payload.TryGetProperty("apiUrl", out var au) ? au.GetString() : null;
                return await _cloudSync.Verify2faLoginAsync(challenge, code, email, password, apiUrl);
            }

            case "cloudSetup2fa":
                return await _cloudSync.Setup2faAsync();

            case "cloudEnable2fa":
            {
                var code = payload.GetProperty("code").GetString() ?? "";
                return new { auth = await _cloudSync.Enable2faAsync(code) };
            }

            case "cloudDisable2fa":
            {
                var code = payload.GetProperty("code").GetString() ?? "";
                return new { auth = await _cloudSync.Disable2faAsync(code) };
            }

            case "cloudLogout":
            {
                _launcher.StopAll();
                _appProxyBridge.StopAll();
                _cloudSync.ConfigureAppProxy(null);
                _appProxyStatus = "Direct (no proxy)";
                await _cloudSync.LogoutAsync();
                _cloudSync.ClearLocalCache();
                return new { auth = _cloudSync.GetPublicStatus(), appProxyStatus = _appProxyStatus };
            }

            case "cloudSyncPull":
            {
                var (profiles, proxies, cookiesSynced) = await _cloudSync.PullAllAsync();
                var syncedSettings = _storage.LoadSettings();
                try
                {
                    syncedSettings = await _cloudSync.FetchAndApplyGlobalPoliciesAsync(syncedSettings);
                    _policyService.Apply(syncedSettings);
                }
                catch { }
                return new
                {
                    profiles,
                    proxies,
                    settings = syncedSettings,
                    policyStatus = _policyService.GetStatus(),
                    cookiesSynced,
                    message = $"Synced {profiles.Count} profiles, {proxies.Count} proxies, and {cookiesSynced} cookies!"
                };
            }

            case "cloudPushAll":
            {
                var profiles = _storage.LoadProfiles();
                var proxies = _storage.LoadProxies();
                foreach (var px in proxies) await _cloudSync.PushProxyAsync(px);
                foreach (var p in profiles) await _cloudSync.PushProfileAsync(p);
                return new { ok = true, message = $"Uploaded {profiles.Count} profiles and {proxies.Count} proxies to cloud!" };
            }

            case "applyAppUpdate":
            {
                var s = _storage.LoadSettings();
                var (ok, message) = await _updateService.StageAppUpdateAndRestartAsync(s);
                if (!ok) throw new InvalidOperationException(message);
                _launcher.StopAll();
                BeginInvoke(() => Application.Exit());
                return new { ok = true, message };
            }

            default:
                throw new InvalidOperationException($"Unknown action: {action}");
        }
    }

    private object BuildState()
    {
        var settings = _storage.LoadSettings();
        var cacheOwned = _cloudSync.IsLocalCacheOwnedByCurrentUser();
        var profiles = cacheOwned ? _storage.LoadProfiles() : new List<BrowserProfile>();
        var proxies = cacheOwned ? _storage.LoadProxies() : new List<ProxyConfig>();
        // Hydrate ProfileBookmarks from each profile's existing Chrome Default\Bookmarks if empty
        foreach (var p in profiles)
        {
            if (string.IsNullOrWhiteSpace(p.ProfileBookmarks))
            {
                try
                {
                    var bmPath = Path.Combine(_storage.GetProfileDataDir(p.Id), "Default", "Bookmarks");
                    if (File.Exists(bmPath))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(bmPath));
                        if (doc.RootElement.TryGetProperty("roots", out var roots) &&
                            roots.TryGetProperty("bookmark_bar", out var bar) &&
                            bar.TryGetProperty("children", out var children) &&
                            children.ValueKind == JsonValueKind.Array)
                        {
                            var lines = new List<string>();
                            foreach (var item in children.EnumerateArray())
                            {
                                var url = item.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                                var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(url))
                                    lines.Add(string.IsNullOrWhiteSpace(name) ? url : $"{name} | {url}");
                            }
                            if (lines.Count > 0)
                                p.ProfileBookmarks = string.Join("\n", lines);
                        }
                    }
                }
                catch { }
            }
        }
        return new
        {
            brand = _brandService.Current,
            logoDataUri = _brandService.LogoDataUri,
            settings,
            profiles,
            proxies,
            runningIds = _launcher.GetRunningProfileIds(),
            engineAvailable = _launcher.IsEngineAvailable(settings),
            resolvedEnginePath = _launcher.ResolveEnginePath(settings),
            storageRoot = _storage.RootDir,
            brandFilePath = _brandService.BrandFilePath,
            policyStatus = _policyService.GetStatus(),
            engineVersion = _updateService.GetLocalEngineVersion(),
            rulesVersion = _updateService.GetLocalRulesVersion(),
            appProxyStatus = _appProxyStatus,
            cloudAuth = _cloudSync.GetPublicStatus()
        };
    }

    private async Task<(bool ok, string message)> VerifyProxyBeforeLaunchAsync(ProxyConfig? px, string? proxyOverride)
    {
        var isWg = string.IsNullOrWhiteSpace(proxyOverride) &&
                   px != null &&
                   string.Equals(px.Protocol, "wireguard", StringComparison.OrdinalIgnoreCase);

        // When VPS Relay is active, verify the tunnel directly on the VPS (instant & DPI-proof!)
        var appSettings = _storage.LoadSettings();
        if (isWg && appSettings.UseVpsRelay && VpsRelayClient.IsConfigured(appSettings.VpsRelayUrl, appSettings.VpsRelayToken))
        {
            var relayHost = ExtractRelayHost(appSettings.VpsRelayUrl);
            var vpsDirectOk = !string.IsNullOrWhiteSpace(relayHost) && await IsDirectTcpReachableAsync(relayHost, 8443, 2500);
            if (vpsDirectOk)
            {
                var syncRes = await _relayClient.SyncTunnelAsync(
                    appSettings.VpsRelayUrl, appSettings.VpsRelayToken,
                    px!.Id, px.WireGuardConfig, px.Name, px.Country);
                if (syncRes.ok)
                {
                    var tRes = await _relayClient.TestTunnelAsync(appSettings.VpsRelayUrl, appSettings.VpsRelayToken, px.Id);
                    if (tRes.ok)
                        return (true, tRes.message);
                }
            }
            // Fall through cleanly to local wireproxy.exe check when VPS is blocked/unreachable
        }

        WireGuardBridgeService? tempBridge = null;
        var tempId = "pre-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            string curlProxyArg;
            if (isWg)
            {
                tempBridge = new WireGuardBridgeService(_storage);
                var (ok, socksUrl, err) = tempBridge.StartBridge(tempId, px!.WireGuardConfig);
                if (!ok)
                    return (false, err);
                curlProxyArg = $"--socks5-hostname {socksUrl.Replace("socks5://", "")}";
            }
            else if (!string.IsNullOrWhiteSpace(proxyOverride))
            {
                var ov = proxyOverride.Trim();
                if (ov.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase))
                    curlProxyArg = $"--socks5-hostname {ov.Substring(9)}";
                else
                    curlProxyArg = $"-x {ov}";
            }
            else if (px != null)
            {
                var scheme = string.IsNullOrWhiteSpace(px.Protocol) ? "http" : px.Protocol.ToLowerInvariant();
                var auth = !string.IsNullOrWhiteSpace(px.Username) ? $"{px.Username}:{px.Password}@" : "";
                if (scheme == "socks5")
                    curlProxyArg = $"--socks5-hostname {auth}{px.Host}:{px.Port}";
                else
                    curlProxyArg = $"-x {scheme}://{auth}{px.Host}:{px.Port}";
            }
            else
            {
                return (true, "Direct");
            }

            var endpoints = new[]
            {
                "http://ip-api.com/json/?fields=status,message,query,country",
                "https://ipinfo.io/json",
                "https://api.ipify.org?format=json"
            };
            string lastErr = "";
            foreach (var ep in endpoints)
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "curl.exe",
                    Arguments = $"-sS --max-time 12 {curlProxyArg} {ep}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = System.Diagnostics.Process.Start(psi);
                if (proc == null) continue;
                var stdout = await proc.StandardOutput.ReadToEndAsync();
                var stderr = await proc.StandardError.ReadToEndAsync();
                await proc.WaitForExitAsync();

                if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                {
                    lastErr = stderr;
                    continue;
                }
                try
                {
                    using var doc = JsonDocument.Parse(stdout);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("status", out var st) && st.GetString() == "success")
                    {
                        var ip = r.TryGetProperty("query", out var ipEl) ? ipEl.GetString() ?? "" : "";
                        var country = r.TryGetProperty("country", out var cEl) ? cEl.GetString() ?? "" : "";
                        return (true, $"{ip} · {country}");
                    }
                    if (r.TryGetProperty("ip", out var ipOnlyEl))
                    {
                        var ip = ipOnlyEl.GetString() ?? "";
                        var cc = r.TryGetProperty("country", out var ccEl) ? ccEl.GetString() ?? "" : "";
                        return (true, string.IsNullOrWhiteSpace(cc) ? ip : $"{ip} · {cc}");
                    }
                }
                catch { }
            }

            var wgLog = isWg && tempBridge != null ? tempBridge.GetBridgeLog(tempId) : "";
            return (false, BuildSpecificProxyFailureMessage(lastErr, wgLog));
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            tempBridge?.StopBridge(tempId);
        }
    }

    private static string BuildSpecificProxyFailureMessage(string stderr, string wgLog)
    {
        if (!string.IsNullOrWhiteSpace(wgLog))
        {
            var wl = wgLog.ToLowerInvariant();
            if (wl.Contains("insert_your_private_key_here") || wl.Contains("invalid base64"))
                return "WireGuard Key Pair Error: Invalid PrivateKey in .conf file.";
            if (wl.Contains("received handshake response"))
                return "WireGuard tunnel connected, but IP check timed out (slow server or rate limit). Try again.";
            if (wl.Contains("sending handshake initiation"))
                return "WireGuard handshake failed: wrong PrivateKey/PublicKey pair, expired key, or ISP blocking UDP 51820.";
            if (wl.Contains("no such host") || wl.Contains("lookup"))
                return "WireGuard server hostname could not be resolved (check internet/DNS).";
        }
        return string.IsNullOrWhiteSpace(stderr) ? "Proxy connection timed out." : stderr.Trim();
    }

    private void PostResponse(string? id, bool ok, object? data, string? error)
    {
        var json = JsonSerializer.Serialize(new { type = "response", id, ok, data, error }, JsonOptions);
        _webView.CoreWebView2?.PostWebMessageAsJson(json);
    }

    private void PostEvent(string eventName, object data)
    {
        var json = JsonSerializer.Serialize(new { type = "event", name = eventName, data }, JsonOptions);
        _webView.CoreWebView2?.PostWebMessageAsJson(json);
    }
}
