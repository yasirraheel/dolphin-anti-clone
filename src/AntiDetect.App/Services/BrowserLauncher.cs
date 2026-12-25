using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AntiDetect.App.Models;

namespace AntiDetect.App.Services;

public sealed class BrowserLauncher
{
    private readonly StorageService _storage;
    private readonly CdpInjectorService _cdpInjector;
    private readonly ConcurrentDictionary<string, Process> _running = new();

    public event Action<string, bool>? ProfileStateChanged;

    public BrowserLauncher(StorageService storage, CdpInjectorService cdpInjector)
    {
        _storage = storage;
        _cdpInjector = cdpInjector;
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

        var proxyServer = !string.IsNullOrWhiteSpace(profile.ProxyOverride)
            ? profile.ProxyOverride.Trim()
            : proxy?.ToServerArg() ?? "";

        if (!string.IsNullOrWhiteSpace(proxyServer))
            args.Add($"--proxy-server={proxyServer}");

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
            File.WriteAllText(prefsPath, prefsObj.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch { }
    }

    private static void EnsureProfileDefaults(string profileDir)
    {
        try
        {
            var defaultDir = Path.Combine(profileDir, "Default");
            Directory.CreateDirectory(defaultDir);

            // Standard ungoogled-chromium / fingerprint-chromium Google default search engine seed
            // (works without Administrator privileges, unlike HKCU\Software\Policies\Chromium)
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

            if (prefsObj["default_search_provider_data"] is not JsonObject dspd ||
                dspd["template_url_data"] is not JsonObject tud ||
                string.IsNullOrWhiteSpace(tud["url"]?.ToString()))
            {
                prefsObj["default_search_provider"] = new JsonObject
                {
                    ["enabled"] = true
                };
                prefsObj["default_search_provider_data"] = new JsonObject
                {
                    ["template_url_data"] = new JsonObject
                    {
                        ["alternate_urls"] = new JsonArray(),
                        ["created_by_policy"] = 0,
                        ["date_created"] = "0",
                        ["doodle_url"] = "",
                        ["favicon_url"] = "https://www.google.com/favicon.ico",
                        ["image_url"] = "https://www.google.com/searchbyimage/upload",
                        ["input_encodings"] = new JsonArray("UTF-8"),
                        ["is_active"] = 1,
                        ["keyword"] = "google.com",
                        ["last_modified"] = "0",
                        ["new_tab_url"] = "",
                        ["originating_url"] = "",
                        ["prepopulate_id"] = 1,
                        ["safe_for_autoreplace"] = true,
                        ["short_name"] = "Google",
                        ["suggestions_url"] = "https://www.google.com/complete/search?output=chrome&q={searchTerms}",
                        ["synced_guid"] = "485bf7d3-0215-45af-87dc-538868000001",
                        ["url"] = "https://www.google.com/search?q={searchTerms}"
                    }
                };
                File.WriteAllText(prefsPath, prefsObj.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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
