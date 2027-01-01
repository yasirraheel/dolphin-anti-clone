using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using AntiDetect.App.Models;

namespace AntiDetect.App.Services;

/// <summary>
/// 3-Layer Online Auto-Updater:
///  - Layer 3 (rules): Silent instant update into %LOCALAPPDATA%\<Brand>\rules\
///  - Layer 1 (engine): Download + SHA256 verify + extract into %LOCALAPPDATA%\<Brand>\engine\
///  - Layer 2 (app): Download + SHA256 verify + helper script atomic swap & restart (preserves profiles/)
/// </summary>
public sealed class UpdateService
{
    private HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(15) };
    private readonly StorageService _storage;
    private readonly BrandService _brand;
    private UpdateManifest? _lastManifest;

    public void ConfigureAppProxy(string? proxyUrl, string? username = null, string? password = null)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            var webProxy = new System.Net.WebProxy(proxyUrl.Trim());
            if (!string.IsNullOrWhiteSpace(username))
            {
                webProxy.Credentials = new System.Net.NetworkCredential(username, password ?? "");
            }
            handler.Proxy = webProxy;
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }
        var next = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        var prev = _http;
        _http = next;
        try { prev.Dispose(); } catch { }
    }

    public event Action<string, int, string>? ProgressChanged; // layer, percent, status

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public UpdateService(StorageService storage, BrandService brand)
    {
        _storage = storage;
        _brand = brand;
    }

    public string GetLocalEngineVersion()
    {
        var verFile = Path.Combine(_storage.EngineDir, "version.txt");
        return File.Exists(verFile) ? File.ReadAllText(verFile).Trim() : "";
    }

    public string GetLocalRulesVersion()
    {
        var userRules = Path.Combine(_storage.RulesDir, "rules.json");
        var appRules = Path.Combine(AppContext.BaseDirectory, "rules", "rules.json");
        var target = File.Exists(userRules) ? userRules : appRules;
        if (!File.Exists(target)) return "0";
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(target));
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "0" : "0";
        }
        catch
        {
            return "0";
        }
    }

    public async Task<UpdateCheckResult> CheckAsync(AppSettings settings, CancellationToken ct = default)
    {
        var manifestUrl = !string.IsNullOrWhiteSpace(settings.ManifestUrl)
            ? settings.ManifestUrl.Trim()
            : _brand.Current.ManifestUrl?.Trim() ?? "";

        var result = new UpdateCheckResult
        {
            CurrentAppVersion = _brand.Current.AppVersion,
            CurrentEngineVersion = GetLocalEngineVersion(),
            CurrentRulesVersion = GetLocalRulesVersion()
        };

        if (string.IsNullOrWhiteSpace(manifestUrl))
        {
            result.ManifestConfigured = false;
            result.Message = "Set a remote manifest.json URL in Settings to enable server-driven updates.";
            return result;
        }

        result.ManifestConfigured = true;
        var json = await _http.GetStringAsync(manifestUrl, ct);
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions)
                       ?? throw new InvalidOperationException("Invalid manifest.json format.");

        _lastManifest = manifest;
        result.LatestAppVersion = manifest.AppVersion;
        result.LatestEngineVersion = manifest.EngineVersion;
        result.LatestRulesVersion = manifest.RulesVersion;
        result.ReleaseNotes = manifest.ReleaseNotes;

        // Layer 3: Silent rules auto-update
        if (!string.IsNullOrWhiteSpace(manifest.RulesUrl) &&
            !string.IsNullOrWhiteSpace(manifest.RulesVersion) &&
            manifest.RulesVersion != result.CurrentRulesVersion)
        {
            await ApplyRulesUpdateAsync(manifest, ct);
            result.RulesUpdated = true;
            result.CurrentRulesVersion = manifest.RulesVersion;
        }

        result.HasAppUpdate = IsNewer(manifest.AppVersion, result.CurrentAppVersion);
        result.HasEngineUpdate = !string.IsNullOrWhiteSpace(manifest.EngineUrl) &&
                                 (string.IsNullOrWhiteSpace(result.CurrentEngineVersion) ||
                                  IsNewer(manifest.EngineVersion, result.CurrentEngineVersion));

        if (result.HasAppUpdate || result.HasEngineUpdate)
            result.Message = $"Update available (App v{manifest.AppVersion}, Engine v{manifest.EngineVersion}).";
        else if (result.RulesUpdated)
            result.Message = $"Rules silently updated to v{manifest.RulesVersion}.";
        else
            result.Message = $"You are up to date (v{result.CurrentAppVersion}).";

        return result;
    }

    public async Task ApplyRulesUpdateAsync(UpdateManifest manifest, CancellationToken ct = default)
    {
        ProgressChanged?.Invoke("rules", 10, "Downloading rules update...");
        var zipPath = Path.Combine(_storage.TempDir, $"rules-{manifest.RulesVersion}.zip");
        await DownloadWithProgressAsync("rules", manifest.RulesUrl, zipPath, ct);

        if (!string.IsNullOrWhiteSpace(manifest.RulesSha256))
            VerifySha256(zipPath, manifest.RulesSha256);

        var extractDir = Path.Combine(_storage.TempDir, "rules-extract");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        Directory.CreateDirectory(_storage.RulesDir);
        foreach (var file in Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(extractDir, file);
            var dest = Path.Combine(_storage.RulesDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }

        TryDeleteFile(zipPath);
        TryDeleteDir(extractDir);
        ProgressChanged?.Invoke("rules", 100, $"Rules v{manifest.RulesVersion} applied.");
    }

    public async Task<(bool ok, string message)> DownloadEngineAsync(AppSettings settings, CancellationToken ct = default)
    {
        if (_lastManifest == null)
            await CheckAsync(settings, ct);

        var manifest = _lastManifest;
        if (manifest == null || string.IsNullOrWhiteSpace(manifest.EngineUrl))
            return (false, "No engineUrl configured in manifest.json.");

        var zipPath = Path.Combine(_storage.TempDir, $"engine-{manifest.EngineVersion}.zip");
        await DownloadWithProgressAsync("engine", manifest.EngineUrl, zipPath, ct);

        if (!string.IsNullOrWhiteSpace(manifest.EngineSha256))
        {
            ProgressChanged?.Invoke("engine", 92, "Verifying SHA256 checksum...");
            VerifySha256(zipPath, manifest.EngineSha256);
        }

        ProgressChanged?.Invoke("engine", 95, "Extracting browser engine...");
        var extractDir = Path.Combine(_storage.TempDir, "engine-extract");
        TryDeleteDir(extractDir);
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        var chromeExe = Directory.GetFiles(extractDir, "chrome.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (chromeExe == null)
            return (false, "chrome.exe was not found inside engine zip archive.");

        var sourceDir = Path.GetDirectoryName(chromeExe)!;
        TryDeleteDir(_storage.EngineDir);
        CopyDirectory(sourceDir, _storage.EngineDir);

        File.WriteAllText(Path.Combine(_storage.EngineDir, "version.txt"), manifest.EngineVersion ?? "unknown");
        TryDeleteFile(zipPath);
        TryDeleteDir(extractDir);

        ProgressChanged?.Invoke("engine", 100, "Engine installed and ready.");
        return (true, $"Engine v{manifest.EngineVersion} installed successfully.");
    }

    public async Task<(bool ok, string message)> StageAppUpdateAndRestartAsync(AppSettings settings, CancellationToken ct = default)
    {
        if (_lastManifest == null)
            await CheckAsync(settings, ct);

        var manifest = _lastManifest;
        if (manifest == null || string.IsNullOrWhiteSpace(manifest.AppUrl))
            return (false, "No appUrl configured in manifest.json.");

        var zipPath = Path.Combine(_storage.TempDir, $"app-{manifest.AppVersion}.zip");
        await DownloadWithProgressAsync("app", manifest.AppUrl, zipPath, ct);

        if (!string.IsNullOrWhiteSpace(manifest.AppSha256))
        {
            ProgressChanged?.Invoke("app", 92, "Verifying SHA256 checksum...");
            VerifySha256(zipPath, manifest.AppSha256);
        }

        ProgressChanged?.Invoke("app", 96, "Preparing restart...");
        var extractDir = Path.Combine(_storage.TempDir, "app-staging");
        TryDeleteDir(extractDir);
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        var currentExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AntiDetect.exe");
        var targetDir = AppContext.BaseDirectory.TrimEnd('\\');
        var pid = Environment.ProcessId;

        var helperPath = Path.Combine(_storage.TempDir, "apply-update.cmd");
        var script = $@"@echo off
timeout /t 1 /nobreak >nul
:waitloop
tasklist /FI ""PID eq {pid}"" 2>NUL | find /I ""{pid}"" >NUL
if ""%ERRORLEVEL%""==""0"" (
  timeout /t 1 /nobreak >nul
  goto waitloop
)
xcopy ""{extractDir}\*"" ""{targetDir}\"" /E /Y /I /Q >nul
start """" ""{currentExe}""
rmdir /S /Q ""{extractDir}"" >nul 2>&1
del /Q ""{zipPath}"" >nul 2>&1
";
        File.WriteAllText(helperPath, script);

        ProgressChanged?.Invoke("app", 100, "Restarting to finish update...");
        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/C \"{helperPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        });

        return (true, "Restarting app to apply update...");
    }

    private async Task DownloadWithProgressAsync(string layer, string url, string destPath, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        var partPath = destPath + ".part";
        const int maxRetries = 5;
        var stallTimeout = TimeSpan.FromSeconds(12);

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            long existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (existingBytes > 0)
                    req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existingBytes, null);

                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headerCts.CancelAfter(stallTimeout);
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);

                // 416 means already completely downloaded
                if (resp.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
                {
                    if (File.Exists(destPath)) File.Delete(destPath);
                    File.Move(partPath, destPath);
                    return;
                }

                resp.EnsureSuccessStatusCode();

                bool isResumed = resp.StatusCode == System.Net.HttpStatusCode.PartialContent && existingBytes > 0;
                if (!isResumed)
                    existingBytes = 0;

                long total = -1L;
                if (resp.Content.Headers.ContentRange?.Length is long crLen)
                    total = crLen;
                else if (resp.Content.Headers.ContentLength is long clLen)
                    total = existingBytes + clLen;

                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using (var dst = new FileStream(
                    partPath,
                    isResumed ? FileMode.Append : FileMode.Create,
                    FileAccess.Write,
                    FileShare.None))
                {
                    var buffer = new byte[81920];
                    long read = existingBytes;
                    int lastPct = -1;

                    while (true)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readCts.CancelAfter(stallTimeout);
                        int n = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token);
                        if (n == 0) break;

                        await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                        read += n;

                        if (total > 0)
                        {
                            var pct = (int)Math.Min(90, (read * 90) / total);
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                var mbRead = read / (1024d * 1024d);
                                var mbTotal = total / (1024d * 1024d);
                                ProgressChanged?.Invoke(layer, pct, $"Downloading {layer}... {mbRead:F1} / {mbTotal:F1} MB");
                            }
                        }
                    }
                }

                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(partPath, destPath);
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && attempt < maxRetries)
            {
                long saved = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;
                var savedMb = saved / (1024d * 1024d);
                ProgressChanged?.Invoke(
                    layer,
                    -1,
                    $"Connection lost ({ex.GetType().Name}). Resuming from {savedMb:F1} MB... (retry {attempt}/{maxRetries})");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
        }

        long finalBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;
        var finalMb = finalBytes / (1024d * 1024d);
        throw new IOException($"Download paused at {finalMb:F1} MB after {maxRetries} retries. Click Resume / Update Now to continue.");
    }

    private static void VerifySha256(string filePath, string expectedHex)
    {
        using var stream = File.OpenRead(filePath);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actual, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SHA256 verification failed! Expected {expectedHex}, got {actual}");
    }

    private static bool IsNewer(string remote, string local)
    {
        if (string.IsNullOrWhiteSpace(remote)) return false;
        if (Version.TryParse(remote, out var rv) && Version.TryParse(local, out var lv))
            return rv > lv;
        return !string.Equals(remote.Trim(), local.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }

    private static void TryDeleteFile(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    private static void TryDeleteDir(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }
}
