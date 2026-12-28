using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AntiDetect.App.Services;

/// <summary>
/// Manages per-profile local Xray (VLESS + Reality) -> local SOCKS5 bridges on Windows.
/// Routes traffic as normal HTTPS (TCP 8443, Microsoft SNI, Chrome uTLS fingerprint)
/// to the ProfileVault VPS Relay, bypassing ISP UDP/WireGuard DPI completely.
/// </summary>
public sealed class XrayBridgeService
{
    private const string XrayWinDownloadUrl =
        "https://github.com/XTLS/Xray-core/releases/latest/download/Xray-windows-64.zip";

    private readonly StorageService _storage;
    private readonly ConcurrentDictionary<string, (Process Proc, string ConfPath, int Port, StringBuilder Log)> _bridges = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    public XrayBridgeService(StorageService storage)
    {
        _storage = storage;
    }

    public string XrayExePath => Path.Combine(_storage.EngineDir, "xray.exe");

    public bool IsXrayAvailable() => File.Exists(XrayExePath);

    public async Task<(bool ok, string message)> EnsureXrayAsync()
    {
        if (File.Exists(XrayExePath))
            return (true, "xray ready");

        try
        {
            Directory.CreateDirectory(_storage.EngineDir);
            Directory.CreateDirectory(_storage.TempDir);
            var zipPath = Path.Combine(_storage.TempDir, "xray-win64.zip");
            var extractDir = Path.Combine(_storage.TempDir, "xray_ext");

            var data = await Http.GetByteArrayAsync(XrayWinDownloadUrl);
            await File.WriteAllBytesAsync(zipPath, data);

            if (Directory.Exists(extractDir))
                Directory.Delete(extractDir, recursive: true);
            Directory.CreateDirectory(extractDir);

            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
            var extractedExe = Path.Combine(extractDir, "xray.exe");
            if (!File.Exists(extractedExe))
                return (false, "Downloaded archive did not contain xray.exe.");

            File.Copy(extractedExe, XrayExePath, overwrite: true);
            try { File.Delete(zipPath); } catch { }
            try { Directory.Delete(extractDir, recursive: true); } catch { }
            return (true, "xray installed");
        }
        catch (Exception ex)
        {
            return (false, $"Could not download xray.exe: {ex.Message}");
        }
    }

    public (bool ok, string socksUrl, string error) StartVlessBridge(
        string profileId,
        string host,
        int serverPort,
        string uuid,
        string realityPublicKey,
        string realityShortId,
        string realitySni = "www.microsoft.com")
    {
        StopBridge(profileId);

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(uuid) || string.IsNullOrWhiteSpace(realityPublicKey))
            return (false, "", "VPS Relay parameters (host/uuid/publicKey) are missing.");

        if (!File.Exists(XrayExePath))
        {
            var dl = EnsureXrayAsync().GetAwaiter().GetResult();
            if (!dl.ok)
                return (false, "", dl.message);
        }

        try
        {
            var localPort = AllocateFreePort();
            var cfg = new
            {
                log = new { loglevel = "warning" },
                inbounds = new[]
                {
                    new
                    {
                        tag = "socks-in",
                        listen = "127.0.0.1",
                        port = localPort,
                        protocol = "socks",
                        settings = new { udp = true }
                    }
                },
                outbounds = new[]
                {
                    new
                    {
                        tag = "vps-relay",
                        protocol = "vless",
                        settings = new
                        {
                            vnext = new[]
                            {
                                new
                                {
                                    address = host.Trim(),
                                    port = serverPort,
                                    users = new[]
                                    {
                                        new
                                        {
                                            id = uuid.Trim(),
                                            encryption = "none",
                                            flow = "xtls-rprx-vision"
                                        }
                                    }
                                }
                            }
                        },
                        streamSettings = new
                        {
                            network = "tcp",
                            security = "reality",
                            realitySettings = new
                            {
                                show = false,
                                fingerprint = "chrome",
                                serverName = string.IsNullOrWhiteSpace(realitySni) ? "www.microsoft.com" : realitySni.Trim(),
                                publicKey = realityPublicKey.Trim(),
                                shortId = realityShortId.Trim(),
                                spiderX = ""
                            }
                        }
                    }
                }
            };

            Directory.CreateDirectory(_storage.TempDir);
            var confPath = Path.Combine(_storage.TempDir, $"xray-{profileId}.json");
            File.WriteAllText(confPath, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            var logBuf = new StringBuilder();
            var psi = new ProcessStartInfo
            {
                FileName = XrayExePath,
                Arguments = $"run -c \"{confPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = _storage.TempDir
            };

            var proc = Process.Start(psi);
            if (proc == null)
                return (false, "", "Failed to start xray.exe.");

            proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (logBuf) { if (logBuf.Length < 8192) logBuf.AppendLine(e.Data); } };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (logBuf) { if (logBuf.Length < 8192) logBuf.AppendLine(e.Data); } };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            var ready = false;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 4000)
            {
                if (proc.HasExited)
                {
                    Thread.Sleep(150);
                    string rawLog;
                    lock (logBuf) rawLog = logBuf.ToString().Trim();
                    return (false, "", string.IsNullOrWhiteSpace(rawLog) ? "xray.exe exited immediately." : rawLog);
                }
                try
                {
                    using var tcp = new TcpClient();
                    var task = tcp.ConnectAsync(IPAddress.Loopback, localPort);
                    if (task.Wait(150) && tcp.Connected)
                    {
                        ready = true;
                        break;
                    }
                }
                catch { }
                Thread.Sleep(100);
            }

            if (!ready)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                TryDeleteFile(confPath);
                string rawLog;
                lock (logBuf) rawLog = logBuf.ToString().Trim();
                return (false, "", string.IsNullOrWhiteSpace(rawLog) ? "Local Xray SOCKS5 bridge did not open in time." : rawLog);
            }

            _bridges[profileId] = (proc, confPath, localPort, logBuf);
            return (true, $"socks5://127.0.0.1:{localPort}", "");
        }
        catch (Exception ex)
        {
            return (false, "", $"Xray bridge error: {ex.Message}");
        }
    }

    public string GetBridgeLog(string profileId)
    {
        if (!_bridges.TryGetValue(profileId, out var entry)) return "";
        lock (entry.Log) return entry.Log.ToString();
    }

    public void StopBridge(string profileId)
    {
        if (!_bridges.TryRemove(profileId, out var entry))
            return;

        try
        {
            if (!entry.Proc.HasExited)
                entry.Proc.Kill(entireProcessTree: true);
        }
        catch { }
        TryDeleteFile(entry.ConfPath);
    }

    public void StopAll()
    {
        foreach (var id in _bridges.Keys.ToList())
            StopBridge(id);
    }

    private static int AllocateFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
