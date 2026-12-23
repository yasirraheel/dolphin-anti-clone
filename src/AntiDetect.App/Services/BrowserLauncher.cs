using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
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
                _cdpInjector.StartWatching(profile.Id, debugPort);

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
    /// Configures Google as default search engine & HTTPS upgrades in the profile's own Preferences JSON
    /// (works in ungoogled-chromium without Administrator privileges or Registry policies).
    /// </summary>
    private static void EnsureProfileDefaults(string profileDir)
    {
        try
        {
            var defaultDir = Path.Combine(profileDir, "Default");
            Directory.CreateDirectory(defaultDir);
            var prefsPath = Path.Combine(defaultDir, "Preferences");

            var root = new System.Text.Json.Nodes.JsonObject();
            if (File.Exists(prefsPath))
            {
                try
                {
                    if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(prefsPath)) is System.Text.Json.Nodes.JsonObject existing)
                        root = existing;
                }
                catch { }
            }

            // Set Google as default search engine (prepopulate_id=0 prevents ungoogled-chromium overriding it to "No Search")
            root["default_search_provider_data"] = new System.Text.Json.Nodes.JsonObject
            {
                ["template_url_data"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["short_name"] = "Google",
                    ["keyword"] = "google.com",
                    ["url"] = "https://www.google.com/search?q={searchTerms}",
                    ["suggestions_url"] = "https://www.google.com/complete/search?output=chrome&q={searchTerms}",
                    ["favicon_url"] = "https://www.google.com/favicon.ico",
                    ["prepopulate_id"] = 0,
                    ["safe_for_autoreplace"] = false,
                    ["is_active"] = 1,
                    ["id"] = 2
                }
            };

            if (root["default_search_provider"] == null)
            {
                root["default_search_provider"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["enabled"] = true
                };
            }

            File.WriteAllText(prefsPath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = false }));

            // Fix ungoogled-chromium's built-in "No Search" (http://{searchTerms}) row in Default\Web Data
            PatchWebDataSearchEngine(defaultDir);
        }
        catch
        {
            // Do not block launch if preferences file is temporarily locked
        }
    }

    private static void PatchWebDataSearchEngine(string defaultDir)
    {
        var webDataPath = Path.Combine(defaultDir, "Web Data");
        if (!File.Exists(webDataPath)) return;

        try
        {
            using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={webDataPath};Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
UPDATE keywords
SET short_name = 'Google',
    keyword = 'google.com',
    url = 'https://www.google.com/search?q={searchTerms}',
    suggest_url = 'https://www.google.com/complete/search?output=chrome&q={searchTerms}',
    favicon_url = 'https://www.google.com/favicon.ico',
    prepopulate_id = 0,
    safe_for_autoreplace = 0,
    is_active = 1
WHERE keyword = 'nosearch' OR url = 'http://{searchTerms}' OR (id = 2 AND prepopulate_id = 1);";
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // Ignore if DB is locked by an already-running browser instance
        }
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
