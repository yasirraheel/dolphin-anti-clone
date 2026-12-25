using System.Text.Json;
using AntiDetect.App.Models;

namespace AntiDetect.App.Services;

public sealed class StorageService
{
    public string RootDir { get; }
    public string AppDir => Path.Combine(RootDir, "app");
    public string EngineDir => Path.Combine(RootDir, "engine");
    public string ProfilesDir => Path.Combine(RootDir, "profiles");
    public string RulesDir => Path.Combine(RootDir, "rules");
    public string TempDir => Path.Combine(RootDir, "temp");
    public string DataDir => Path.Combine(RootDir, "data");

    private string ProfilesFile => Path.Combine(DataDir, "profiles.json");
    private string ProxiesFile => Path.Combine(DataDir, "proxies.json");
    private string SettingsFile => Path.Combine(DataDir, "settings.json");

    private readonly object _lock = new();
    private readonly BrandConfig _brand;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public StorageService(BrandConfig brand)
    {
        _brand = brand;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        RootDir = Path.Combine(localAppData, brand.DataFolderName);
        EnsureDirectories();
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(AppDir);
        Directory.CreateDirectory(EngineDir);
        Directory.CreateDirectory(ProfilesDir);
        Directory.CreateDirectory(RulesDir);
        Directory.CreateDirectory(TempDir);
        Directory.CreateDirectory(DataDir);
    }

    public string GetProfileDataDir(string profileId)
    {
        var dir = Path.Combine(ProfilesDir, profileId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public List<BrowserProfile> LoadProfiles()
    {
        lock (_lock)
        {
            if (!File.Exists(ProfilesFile))
                return new List<BrowserProfile>();
            try
            {
                return JsonSerializer.Deserialize<List<BrowserProfile>>(File.ReadAllText(ProfilesFile), JsonOptions)
                       ?? new List<BrowserProfile>();
            }
            catch
            {
                return new List<BrowserProfile>();
            }
        }
    }

    public void SaveProfiles(List<BrowserProfile> profiles)
    {
        lock (_lock)
        {
            EnsureDirectories();
            File.WriteAllText(ProfilesFile, JsonSerializer.Serialize(profiles, JsonOptions));
        }
    }

    public List<ProxyConfig> LoadProxies()
    {
        lock (_lock)
        {
            if (!File.Exists(ProxiesFile))
                return new List<ProxyConfig>();
            try
            {
                return JsonSerializer.Deserialize<List<ProxyConfig>>(File.ReadAllText(ProxiesFile), JsonOptions)
                       ?? new List<ProxyConfig>();
            }
            catch
            {
                return new List<ProxyConfig>();
            }
        }
    }

    public void SaveProxies(List<ProxyConfig> proxies)
    {
        lock (_lock)
        {
            EnsureDirectories();
            File.WriteAllText(ProxiesFile, JsonSerializer.Serialize(proxies, JsonOptions));
        }
    }

    public AppSettings LoadSettings()
    {
        lock (_lock)
        {
            if (!File.Exists(SettingsFile))
            {
                var defaults = new AppSettings
                {
                    EnginePath = _brand.DefaultEnginePath,
                    ManifestUrl = _brand.ManifestUrl
                };
                SaveSettings(defaults);
                return defaults;
            }
            try
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), JsonOptions)
                             ?? new AppSettings();
                if (string.IsNullOrWhiteSpace(loaded.EnginePath))
                    loaded.EnginePath = _brand.DefaultEnginePath;
                if (string.IsNullOrWhiteSpace(loaded.ManifestUrl))
                    loaded.ManifestUrl = _brand.ManifestUrl;
                return loaded;
            }
            catch
            {
                return new AppSettings { EnginePath = _brand.DefaultEnginePath, ManifestUrl = _brand.ManifestUrl };
            }
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            EnsureDirectories();
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
        }
    }

    public void DeleteProfileFolder(string profileId)
    {
        try
        {
            var dir = Path.Combine(ProfilesDir, profileId);
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch
        {
            // Folder may still be locked by a closing browser instance
        }
    }
}
