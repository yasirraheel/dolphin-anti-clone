using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AntiDetect.App.Models;
using Microsoft.Data.Sqlite;

namespace AntiDetect.App.Services;

public sealed class BrowserLauncher
{
    private readonly StorageService _storage;
    private readonly CdpInjectorService _cdpInjector;
    private readonly WireGuardBridgeService _wgBridge;
    private readonly XrayBridgeService _xrayBridge;
    private readonly VpsRelayClient _relayClient = new();
    private readonly ConcurrentDictionary<string, Process> _running = new();

    public event Action<string, bool>? ProfileStateChanged;

    public BrowserLauncher(StorageService storage, CdpInjectorService cdpInjector)
    {
        _storage = storage;
        _cdpInjector = cdpInjector;
        _wgBridge = new WireGuardBridgeService(storage);
        _xrayBridge = new XrayBridgeService(storage);
    }

    public string ResolveEnginePath(AppSettings settings)
    {
        var bundled = Path.Combine(_storage.EngineDir, "chrome.exe");
        if (File.Exists(bundled))
            return bundled;

        if (!string.IsNullOrWhiteSpace(settings.EnginePath) && File.Exists(settings.EnginePath))
            return settings.EnginePath;

        return bundled;
    }

    public bool IsEngineAvailable(AppSettings settings)
    {
        return File.Exists(ResolveEnginePath(settings));
    }

    public bool IsRunning(string profileId)
    {
        if (_running.TryGetValue(profileId, out var proc))
        {
            try
            {
                if (!proc.HasExited) return true;
            }
            catch
            {
                // Ignore disposed process check
            }
            _running.TryRemove(profileId, out _);
        }
        return false;
    }

    public IReadOnlyCollection<string> GetRunningProfileIds()
    {
        var active = new List<string>();
        foreach (var kvp in _running)
        {
            if (IsRunning(kvp.Key))
                active.Add(kvp.Key);
        }
        return active;
    }

    public (bool ok, string message, int debugPort) Launch(BrowserProfile profile, ProxyConfig? proxy, AppSettings settings)
    {
        if (IsRunning(profile.Id))
            return (true, "Profile is already running.", profile.DebugPort);

        var enginePath = ResolveEnginePath(settings);
        if (!File.Exists(enginePath))
        {
            return (false, $"Browser engine not found at: {enginePath}. Extract Fingerprint-Chromium portable ZIP to this path or configure it in Settings.", 0);
        }

        var profileDir = _storage.GetProfileDataDir(profile.Id);
        EnsureProfileDefaults(profileDir);
        var debugPort = settings.EnableCdpPort ? AllocateFreePort() : 0;

        var psi = new ProcessStartInfo
        {
            FileName = enginePath,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(enginePath) ?? _storage.EngineDir
        };

        var args = psi.ArgumentList;
        args.Add($"--user-data-dir={profileDir}");
        args.Add("--no-first-run");
        args.Add("--no-default-browser-check");
        args.Add("--enable-features=HttpsUpgrades,HttpsFirstBalancedMode");
        args.Add($"--fingerprint={profile.Seed}");

        if (!string.IsNullOrWhiteSpace(profile.Platform))
            args.Add($"--fingerprint-platform={profile.Platform}");

        if (!string.IsNullOrWhiteSpace(profile.PlatformVersion))
            args.Add($"--fingerprint-platform-version={profile.PlatformVersion}");

        if (!string.IsNullOrWhiteSpace(profile.BrowserBrand))
            args.Add($"--fingerprint-brand={profile.BrowserBrand}");

        if (profile.CpuCores > 0)
            args.Add($"--fingerprint-hardware-concurrency={profile.CpuCores}");

        if (!string.IsNullOrWhiteSpace(profile.Language))
            args.Add($"--lang={profile.Language}");

        if (!string.IsNullOrWhiteSpace(profile.Timezone))
            args.Add($"--timezone={profile.Timezone}");

        var isWireGuard = string.IsNullOrWhiteSpace(profile.ProxyOverride) &&
                          proxy != null &&
                          string.Equals(proxy.Protocol, "wireguard", StringComparison.OrdinalIgnoreCase) &&
                          !string.IsNullOrWhiteSpace(proxy.WireGuardConfig);

        var proxyServer = "";
        if (isWireGuard)
        {
            if (settings.UseVpsRelay && VpsRelayClient.IsConfigured(settings.VpsRelayUrl, settings.VpsRelayToken))
            {
                // 100% DPI-proof VPS Relay: sync .conf to VPS wireproxy, connect local Xray via VLESS+Reality (TCP 8443)
                var syncRes = _relayClient.SyncTunnelAsync(
                    settings.VpsRelayUrl, settings.VpsRelayToken,
                    proxy!.Id, proxy.WireGuardConfig, proxy.Name, proxy.Country).GetAwaiter().GetResult();
                if (!syncRes.ok)
                    return (false, $"VPS Relay sync failed: {syncRes.error}", 0);

                var st = _relayClient.GetStatusAsync(settings.VpsRelayUrl, settings.VpsRelayToken).GetAwaiter().GetResult();
                if (!st.Ok)
                    return (false, $"VPS Relay status failed: {st.Error}", 0);

                var (xOk, localSocksUrl, xErr) = _xrayBridge.StartVlessBridge(
                    profile.Id, st.Host, st.XrayPort, syncRes.uuid, st.RealityPublicKey, st.RealityShortId, st.RealitySni);
                if (!xOk)
                    return (false, xErr, 0);
                proxyServer = localSocksUrl;
            }
            else
            {
                var (wgOk, localSocksUrl, wgErr) = _wgBridge.StartBridge(profile.Id, proxy!.WireGuardConfig);
                if (!wgOk)
                    return (false, wgErr, 0);
                proxyServer = localSocksUrl;
            }
        }
        else
        {
            proxyServer = !string.IsNullOrWhiteSpace(profile.ProxyOverride)
                ? profile.ProxyOverride.Trim()
                : proxy?.ToServerArg() ?? "";
        }

        if (!string.IsNullOrWhiteSpace(proxyServer))
        {
            args.Add($"--proxy-server={proxyServer}");
        }

        // Auto-load any one-click installed Chrome extensions for this profile
        if (profile.InstalledExtensionIds != null && profile.InstalledExtensionIds.Count > 0)
        {
            var extSvc = new ExtensionService(_storage);
            var extPaths = extSvc.ResolveExtensionPaths(profile.InstalledExtensionIds);
            if (extPaths.Count > 0)
            {
                args.Add($"--load-extension={string.Join(",", extPaths)}");
            }
        }

        if (debugPort > 0)
            args.Add($"--remote-debugging-port={debugPort}");

        if (!string.IsNullOrWhiteSpace(profile.StartUrl))
            args.Add(profile.StartUrl.Trim());

        try
        {
            var process = Process.Start(psi);
            if (process == null)
                return (false, "Failed to start browser process.", 0);

            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                _cdpInjector.StopWatching(profile.Id);
                _running.TryRemove(profile.Id, out _);
                ProfileStateChanged?.Invoke(profile.Id, false);
            };

            _running[profile.Id] = process;
            profile.DebugPort = debugPort;
            profile.LastLaunchedAt = DateTime.UtcNow;

            if (debugPort > 0)
                _cdpInjector.StartWatching(profile.Id, debugPort, profile.AllowedUrls);

            ProfileStateChanged?.Invoke(profile.Id, true);

            return (true, "Launched", debugPort);
        }
        catch (Exception ex)
        {
            return (false, $"Launch error: {ex.Message}", 0);
        }
    }

    public bool Stop(string profileId)
    {
        _cdpInjector.StopWatching(profileId);
        _wgBridge.StopBridge(profileId);
        _xrayBridge.StopBridge(profileId);
        if (!_running.TryRemove(profileId, out var proc))
            return false;

        try
        {
            if (!proc.HasExited)
            {
                proc.CloseMainWindow();
                if (!proc.WaitForExit(2500))
                    proc.Kill(entireProcessTree: true);
            }
            ProfileStateChanged?.Invoke(profileId, false);
            return true;
        }
        catch
        {
            ProfileStateChanged?.Invoke(profileId, false);
            return false;
        }
    }

    public void StopAll()
    {
        foreach (var id in _running.Keys.ToList())
            Stop(id);
        _wgBridge.StopAll();
        _xrayBridge.StopAll();
    }

    /// <summary>
    /// Previously wrote default_search_provider_data into Preferences, which triggered Chromium's
    /// Secure Preferences tamper check ("Chrome reset these settings: Default Search Engine (DSE)").
    /// Default Search Engine should be set via Enterprise Policy (HKLM/HKCU\Software\Policies\Chromium)
    /// during installation (Phase 4) or in chrome://settings/searchEngines.
    /// </summary>
    public static void ApplySharedBookmarks(string profileDir, IReadOnlyList<SharedBookmarkItem> bookmarks)
    {
        try
        {
            var defaultDir = Path.Combine(profileDir, "Default");
            Directory.CreateDirectory(defaultDir);

            // 1. Write standard Chromium Default\Bookmarks JSON (no UTF-8 BOM)
            var nowWin = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 11644473600L) * 1000000L;
            var children = new List<object>();
            for (var i = 0; i < bookmarks.Count; i++)
            {
                var b = bookmarks[i];
                if (string.IsNullOrWhiteSpace(b.Url)) continue;
                children.Add(new
                {
                    date_added = nowWin.ToString(),
                    date_last_used = "0",
                    id = (10 + i).ToString(),
                    name = string.IsNullOrWhiteSpace(b.Title) ? b.Url : b.Title,
                    type = "url",
                    url = b.Url
                });
            }

            var doc = new
            {
                checksum = "",
                roots = new
                {
                    bookmark_bar = new
                    {
                        children,
                        date_added = nowWin.ToString(),
                        date_last_used = "0",
                        date_modified = nowWin.ToString(),
                        id = "1",
                        name = "Bookmarks bar",
                        type = "folder"
                    },
                    other = new
                    {
                        children = Array.Empty<object>(),
                        date_added = nowWin.ToString(),
                        date_last_used = "0",
                        date_modified = nowWin.ToString(),
                        id = "2",
                        name = "Other bookmarks",
                        type = "folder"
                    },
                    synced = new
                    {
                        children = Array.Empty<object>(),
                        date_added = nowWin.ToString(),
                        date_last_used = "0",
                        date_modified = nowWin.ToString(),
                        id = "3",
                        name = "Mobile bookmarks",
                        type = "folder"
                    }
                },
                version = 1
            };

            var bookmarksPath = Path.Combine(defaultDir, "Bookmarks");
            var json = JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(bookmarksPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            // 2. Enable bookmark bar visibility in Default\Preferences (non-HMAC key, never touches DSE)
            var prefsPath = Path.Combine(defaultDir, "Preferences");
            JsonObject prefsObj;
            if (File.Exists(prefsPath))
            {
                try { prefsObj = JsonNode.Parse(File.ReadAllText(prefsPath)) as JsonObject ?? new JsonObject(); }
                catch { prefsObj = new JsonObject(); }
            }
            else
            {
                prefsObj = new JsonObject();
            }
            var barObj = prefsObj["bookmark_bar"] as JsonObject ?? new JsonObject();
            barObj["show_on_all_tabs"] = true;
            prefsObj["bookmark_bar"] = barObj;

            // Enable Chromium's native "Save password?", autofill, & auto-signin preferences
            prefsObj["credentials_enable_service"] = true;
            prefsObj["credentials_enable_autosignin"] = true;
            var profileObj = prefsObj["profile"] as JsonObject ?? new JsonObject();
            profileObj["password_manager_enabled"] = true;
            prefsObj["profile"] = profileObj;

            var autofillObj = prefsObj["autofill"] as JsonObject ?? new JsonObject();
            autofillObj["enabled"] = true;
            autofillObj["profile_enabled"] = true;
            autofillObj["credit_card_enabled"] = true;
            prefsObj["autofill"] = autofillObj;

            File.WriteAllText(prefsPath, prefsObj.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch { }
    }

    private static readonly HttpClient FaviconHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>
    /// Pre-fetches 32x32 bookmark favicons (cached on disk) and seeds Chromium's Default\Favicons
    /// SQLite DB so bookmark bar icons appear immediately on first launch instead of gray globes.
    /// </summary>
    public static async Task SeedBookmarkFaviconsAsync(string profileDir, string cacheDir, IReadOnlyList<SharedBookmarkItem> bookmarks)
    {
        try
        {
            if (bookmarks.Count == 0) return;
            Directory.CreateDirectory(cacheDir);
            var defaultDir = Path.Combine(profileDir, "Default");
            Directory.CreateDirectory(defaultDir);
            var faviconsPath = Path.Combine(defaultDir, "Favicons");

            // Download & cache PNG bytes per domain first (outside SQLite lock)
            var items = new List<(string pageUrl, string iconUrl, byte[] png)>();
            foreach (var b in bookmarks)
            {
                if (string.IsNullOrWhiteSpace(b.Url)) continue;
                if (!Uri.TryCreate(b.Url.Trim(), UriKind.Absolute, out var uri)) continue;
                var host = uri.Host.ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(host)) continue;

                var safeHost = new string(host.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_').ToArray());
                var cacheFile = Path.Combine(cacheDir, safeHost + ".png");
                byte[]? png = null;
                if (File.Exists(cacheFile))
                {
                    try { png = await File.ReadAllBytesAsync(cacheFile); } catch { }
                }
                if (png == null || png.Length < 64)
                {
                    try
                    {
                        var fetchUrl = $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=32";
                        var downloaded = await FaviconHttp.GetByteArrayAsync(fetchUrl);
                        if (downloaded.Length >= 64)
                        {
                            png = downloaded;
                            await File.WriteAllBytesAsync(cacheFile, downloaded);
                        }
                    }
                    catch { }
                }
                if (png != null && png.Length >= 64)
                    items.Add((b.Url.Trim(), $"https://www.google.com/s2/favicons?domain={host}&sz=32", png));
            }

            if (items.Count == 0 || !File.Exists(faviconsPath)) return;

            var nowWin = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 11644473600L) * 1000000L;
            using var conn = new SqliteConnection($"Data Source={faviconsPath};Pooling=False");
            conn.Open();

            // Check that Chromium's tables exist before writing
            using (var check = conn.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('favicons','favicon_bitmaps','icon_mapping')";
                var cnt = Convert.ToInt32(check.ExecuteScalar());
                if (cnt < 3) return;
            }

            foreach (var (pageUrl, iconUrl, png) in items)
            {
                long iconId;
                using (var find = conn.CreateCommand())
                {
                    find.CommandText = "SELECT id FROM favicons WHERE url = $u LIMIT 1";
                    find.Parameters.AddWithValue("$u", iconUrl);
                    var existing = find.ExecuteScalar();
                    if (existing != null && existing != DBNull.Value)
                    {
                        iconId = Convert.ToInt64(existing);
                    }
                    else
                    {
                        using var ins = conn.CreateCommand();
                        ins.CommandText = "INSERT INTO favicons (url, icon_type) VALUES ($u, 1); SELECT last_insert_rowid();";
                        ins.Parameters.AddWithValue("$u", iconUrl);
                        iconId = Convert.ToInt64(ins.ExecuteScalar());
                    }
                }

                // Ensure 32x32 bitmap exists
                using (var findBmp = conn.CreateCommand())
                {
                    findBmp.CommandText = "SELECT COUNT(*) FROM favicon_bitmaps WHERE icon_id = $id";
                    findBmp.Parameters.AddWithValue("$id", iconId);
                    if (Convert.ToInt32(findBmp.ExecuteScalar()) == 0)
                    {
                        using var insBmp = conn.CreateCommand();
                        insBmp.CommandText = "INSERT INTO favicon_bitmaps (icon_id, last_updated, image_data, width, height, last_requested) VALUES ($id, $t, $d, 32, 32, $t)";
                        insBmp.Parameters.AddWithValue("$id", iconId);
                        insBmp.Parameters.AddWithValue("$t", nowWin);
                        insBmp.Parameters.AddWithValue("$d", png);
                        insBmp.ExecuteNonQuery();
                    }
                }

                // Map page URL -> icon_id
                using (var findMap = conn.CreateCommand())
                {
                    findMap.CommandText = "SELECT COUNT(*) FROM icon_mapping WHERE page_url = $p";
                    findMap.Parameters.AddWithValue("$p", pageUrl);
                    if (Convert.ToInt32(findMap.ExecuteScalar()) == 0)
                    {
                        using var insMap = conn.CreateCommand();
                        insMap.CommandText = "INSERT INTO icon_mapping (page_url, icon_id) VALUES ($p, $id)";
                        insMap.Parameters.AddWithValue("$p", pageUrl);
                        insMap.Parameters.AddWithValue("$id", iconId);
                        insMap.ExecuteNonQuery();
                    }
                }
            }
        }
        catch { }
    }

    private static void EnsureProfileDefaults(string profileDir)
    {
        try
        {
            var defaultDir = Path.Combine(profileDir, "Default");
            Directory.CreateDirectory(defaultDir);

            // ungoogled-chromium / fingerprint-chromium seeds Default\Web Data -> keywords table
            // with row id=2 ('No Search', 'nosearch', 'http://{searchTerms}'), causing typed search
            // keywords to open as http://<keyword>. Replace it with Google directly in Web Data
            // (no admin privileges required, no Secure Preferences tamper warning).
            var webDataPath = Path.Combine(defaultDir, "Web Data");
            if (File.Exists(webDataPath))
            {
                using var conn = new SqliteConnection($"Data Source={webDataPath};Pooling=False");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
UPDATE keywords
SET short_name = 'Google',
    keyword = 'google.com',
    favicon_url = 'https://www.google.com/favicon.ico',
    url = 'https://www.google.com/search?q={searchTerms}',
    suggest_url = 'https://www.google.com/complete/search?output=chrome&q={searchTerms}',
    image_url = 'https://www.google.com/searchbyimage/upload',
    safe_for_autoreplace = 0,
    prepopulate_id = 1,
    is_active = 1
WHERE keyword = 'nosearch' OR url = 'http://{searchTerms}';";
                cmd.ExecuteNonQuery();
            }
        }
        catch { }
    }

    private static int AllocateFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
