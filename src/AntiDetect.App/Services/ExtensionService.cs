using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AntiDetect.App.Services;

public sealed class InstalledExtensionInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string FolderPath { get; set; } = "";
}

/// <summary>
/// Downloads Chrome extensions directly from Google's official CRX update endpoint
/// (or accepts local .crx / .zip files), strips CRX2/CRX3 headers, extracts them cleanly
/// into %LOCALAPPDATA%\ProfileVault\extensions\{id}, and returns paths for --load-extension.
/// </summary>
public sealed class ExtensionService
{
    private readonly StorageService _storage;
    private readonly HttpClient _http = CloudSyncService.CreateProxiedHttpClient(TimeSpan.FromSeconds(45));

    public string ExtensionsDir => Path.Combine(_storage.RootDir, "extensions");

    public ExtensionService(StorageService storage)
    {
        _storage = storage;
        Directory.CreateDirectory(ExtensionsDir);
    }

    public static string? ExtractExtensionId(string urlOrId)
    {
        var raw = (urlOrId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (Regex.IsMatch(raw, "^[a-p]{32}$", RegexOptions.IgnoreCase))
            return raw.ToLowerInvariant();
        var m = Regex.Match(raw, @"([a-p]{32})(?:[/?#]|$)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    public async Task<InstalledExtensionInfo> InstallFromWebStoreAsync(string urlOrId)
    {
        var extId = ExtractExtensionId(urlOrId)
                    ?? throw new InvalidOperationException("Invalid Chrome Web Store URL or extension ID (expected 32-character ID).");

        var crxUrl = $"https://clients2.google.com/service/update2/crx?response=redirect&os=win&arch=x64&os_arch=x86_64&nacl_arch=x86-64&prod=chromecrx&prodchannel=stable&prodversion=145.0.0.0&acceptformat=crx2,crx3&x=id%3D{extId}%26uc";
        using var req = new HttpRequestMessage(HttpMethod.Get, crxUrl);
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36");
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Google Web Store returned HTTP {(int)resp.StatusCode}. Try loading the .crx / .zip file manually.");

        var bytes = await resp.Content.ReadAsByteArrayAsync();
        if (bytes.Length < 100)
            throw new InvalidOperationException("Downloaded extension package was empty. Please check the URL/ID.");

        return ExtractPackageBytes(extId, bytes);
    }

    public InstalledExtensionInfo InstallFromFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Extension file not found.", filePath);

        var bytes = File.ReadAllBytes(filePath);
        var extId = ExtractExtensionId(Path.GetFileNameWithoutExtension(filePath))
                    ?? ("local-" + Guid.NewGuid().ToString("N")[..10]);
        return ExtractPackageBytes(extId, bytes);
    }

    private InstalledExtensionInfo ExtractPackageBytes(string extId, byte[] bytes)
    {
        Directory.CreateDirectory(ExtensionsDir);
        var zipBytes = StripCrxHeader(bytes);
        var targetDir = Path.Combine(ExtensionsDir, extId);
        if (Directory.Exists(targetDir))
        {
            try { Directory.Delete(targetDir, true); } catch { }
        }
        Directory.CreateDirectory(targetDir);

        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        archive.ExtractToDirectory(targetDir, overwriteFiles: true);

        // If archive had a single wrapper folder containing manifest.json, unwrap path safely
        var resolvedDir = targetDir;
        if (!File.Exists(Path.Combine(resolvedDir, "manifest.json")))
        {
            var sub = Directory.GetDirectories(targetDir)
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "manifest.json")));
            if (sub != null) resolvedDir = sub;
        }

        if (!File.Exists(Path.Combine(resolvedDir, "manifest.json")))
            throw new InvalidOperationException("Extracted package does not contain a valid manifest.json.");

        return ReadManifestInfo(extId, resolvedDir);
    }

    public List<InstalledExtensionInfo> GetInstalledInfos(IEnumerable<string>? ids)
    {
        var list = new List<InstalledExtensionInfo>();
        if (ids == null) return list;
        foreach (var rawId in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var id = rawId.Trim();
            if (string.IsNullOrWhiteSpace(id)) continue;
            var dir = ResolveExtensionDir(id);
            if (dir != null)
                list.Add(ReadManifestInfo(id, dir));
        }
        return list;
    }

    public List<string> ResolveExtensionPaths(IEnumerable<string>? ids)
    {
        var paths = new List<string>();
        if (ids == null) return paths;
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dir = ResolveExtensionDir(id);
            if (dir != null) paths.Add(dir);
        }
        return paths;
    }

    private string? ResolveExtensionDir(string id)
    {
        var baseDir = Path.Combine(ExtensionsDir, id);
        if (!Directory.Exists(baseDir)) return null;
        if (File.Exists(Path.Combine(baseDir, "manifest.json"))) return baseDir;
        return Directory.GetDirectories(baseDir)
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "manifest.json")));
    }

    private static InstalledExtensionInfo ReadManifestInfo(string id, string dir)
    {
        var info = new InstalledExtensionInfo { Id = id, Name = id, Version = "", FolderPath = dir };
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")));
            var r = doc.RootElement;
            if (r.TryGetProperty("name", out var nEl))
            {
                var n = nEl.GetString() ?? id;
                if (!n.StartsWith("__MSG_", StringComparison.Ordinal))
                    info.Name = n;
            }
            if (r.TryGetProperty("version", out var vEl))
                info.Version = vEl.GetString() ?? "";
        }
        catch { }
        return info;
    }

    /// <summary>
    /// Strips CRX2 or CRX3 header to expose the embedded standard ZIP archive.
    /// </summary>
    private static byte[] StripCrxHeader(byte[] data)
    {
        // Already a plain ZIP ("PK\x03\x04")
        if (data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4B && data[2] == 0x03 && data[3] == 0x04)
            return data;

        // CRX magic "Cr24"
        if (data.Length >= 16 && data[0] == 0x43 && data[1] == 0x72 && data[2] == 0x32 && data[3] == 0x34)
        {
            var version = BitConverter.ToUInt32(data, 4);
            if (version == 2)
            {
                var pubLen = BitConverter.ToUInt32(data, 8);
                var sigLen = BitConverter.ToUInt32(data, 12);
                var offset = (int)(16 + pubLen + sigLen);
                if (offset < data.Length)
                    return data[offset..];
            }
            else if (version == 3)
            {
                var headerLen = BitConverter.ToUInt32(data, 8);
                var offset = (int)(12 + headerLen);
                if (offset < data.Length)
                    return data[offset..];
            }
        }

        // Fallback: locate first ZIP local file header ("PK\x03\x04")
        for (int i = 0; i < data.Length - 4; i++)
        {
            if (data[i] == 0x50 && data[i + 1] == 0x4B && data[i + 2] == 0x03 && data[i + 3] == 0x04)
                return data[i..];
        }

        throw new InvalidOperationException("Unsupported extension file format (expected .crx or .zip).");
    }
}
