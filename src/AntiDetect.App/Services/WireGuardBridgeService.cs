using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AntiDetect.App.Services;

/// <summary>
/// Manages per-profile userspace WireGuard -> local SOCKS5 bridges using windtf/wireproxy.
/// Zero admin privileges, zero Windows network/TAP adapter changes, 100% isolated per profile.
/// </summary>
public sealed class WireGuardBridgeService
{
    private const string WireProxyDownloadUrl =
        "https://github.com/windtf/wireproxy/releases/download/v1.1.3/wireproxy_windows_amd64.tar.gz";

    private readonly StorageService _storage;
    private readonly ConcurrentDictionary<string, (Process Proc, string ConfPath, int Port, StringBuilder Log)> _bridges = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public WireGuardBridgeService(StorageService storage)
    {
        _storage = storage;
    }

    public string WireProxyExePath => Path.Combine(_storage.EngineDir, "wireproxy.exe");

    public bool IsWireProxyAvailable() => File.Exists(WireProxyExePath);

    public async Task<(bool ok, string message)> EnsureWireProxyAsync()
    {
        if (File.Exists(WireProxyExePath))
            return (true, "wireproxy ready");

        try
        {
            Directory.CreateDirectory(_storage.EngineDir);
            Directory.CreateDirectory(_storage.TempDir);
            var tgzPath = Path.Combine(_storage.TempDir, "wireproxy_windows_amd64.tar.gz");
            var extractDir = Path.Combine(_storage.TempDir, "wireproxy_ext");

            var data = await Http.GetByteArrayAsync(WireProxyDownloadUrl);
            await File.WriteAllBytesAsync(tgzPath, data);

            if (Directory.Exists(extractDir))
                Directory.Delete(extractDir, recursive: true);
            Directory.CreateDirectory(extractDir);

            using var tarProc = Process.Start(new ProcessStartInfo
            {
                FileName = "tar.exe",
                Arguments = $"-xzf \"{tgzPath}\" -C \"{extractDir}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (tarProc != null)
                await tarProc.WaitForExitAsync();

            var extractedExe = Path.Combine(extractDir, "wireproxy.exe");
            if (!File.Exists(extractedExe))
                return (false, "Downloaded archive did not contain wireproxy.exe.");

            File.Copy(extractedExe, WireProxyExePath, overwrite: true);

            try { File.Delete(tgzPath); } catch { }
            try { Directory.Delete(extractDir, recursive: true); } catch { }

            return (true, "wireproxy installed");
        }
        catch (Exception ex)
        {
            return (false, $"Could not download wireproxy.exe: {ex.Message}");
        }
    }

    public (bool ok, string socksUrl, string error) StartBridge(string profileId, string rawConf)
    {
        StopBridge(profileId);

        if (string.IsNullOrWhiteSpace(rawConf))
            return (false, "", "WireGuard .conf content is empty.");

        if (!File.Exists(WireProxyExePath))
        {
            var dl = EnsureWireProxyAsync().GetAwaiter().GetResult();
            if (!dl.ok)
                return (false, "", dl.message);
        }

        try
        {
            if (rawConf.Contains("<insert_your_private_key_here>", StringComparison.OrdinalIgnoreCase))
                return (false, "", "Invalid WireGuard PrivateKey (key pair error): replace <insert_your_private_key_here> with your real Surfshark PrivateKey.");

            var port = AllocateFreePort();
            var cleanedConf = StripSocks5Section(rawConf.Trim());
            var finalConf = cleanedConf + Environment.NewLine + Environment.NewLine +
                            "[Socks5]" + Environment.NewLine +
                            $"BindAddress = 127.0.0.1:{port}" + Environment.NewLine;

            Directory.CreateDirectory(_storage.TempDir);
            var confPath = Path.Combine(_storage.TempDir, $"wg-{profileId}.conf");
            File.WriteAllText(confPath, finalConf, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var logBuf = new StringBuilder();
            var psi = new ProcessStartInfo
            {
                FileName = WireProxyExePath,
                Arguments = $"-c \"{confPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = _storage.TempDir
            };

            var proc = Process.Start(psi);
            if (proc == null)
                return (false, "", "Failed to start wireproxy.exe.");

            proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (logBuf) { if (logBuf.Length < 8192) logBuf.AppendLine(e.Data); } };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (logBuf) { if (logBuf.Length < 8192) logBuf.AppendLine(e.Data); } };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            // Wait up to 4 seconds for the local SOCKS5 port to bind
            var ready = false;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 4000)
            {
                if (proc.HasExited)
                {
                    Thread.Sleep(150);
                    string rawLog;
                    lock (logBuf) rawLog = logBuf.ToString().Trim();
                    return (false, "", FormatWireProxyError(rawLog));
                }
                try
                {
                    using var tcp = new TcpClient();
                    var task = tcp.ConnectAsync(IPAddress.Loopback, port);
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
                return (false, "", string.IsNullOrWhiteSpace(rawLog) ? "Local WireGuard SOCKS5 bridge did not open in time." : FormatWireProxyError(rawLog));
            }

            _bridges[profileId] = (proc, confPath, port, logBuf);
            return (true, $"socks5://127.0.0.1:{port}", "");
        }
        catch (Exception ex)
        {
            return (false, "", $"WireGuard bridge error: {ex.Message}");
        }
    }

    public string GetBridgeLog(string profileId)
    {
        if (!_bridges.TryGetValue(profileId, out var entry)) return "";
        lock (entry.Log) return entry.Log.ToString();
    }

    private static string FormatWireProxyError(string rawLog)
    {
        if (string.IsNullOrWhiteSpace(rawLog))
            return "wireproxy exited immediately. Check your Surfshark/WireGuard .conf file.";
        var lower = rawLog.ToLowerInvariant();
        var lastLine = rawLog.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? rawLog;
        if (lower.Contains("insert_your_private_key_here") || lower.Contains("invalid base64"))
            return $"Key Pair Error (invalid PrivateKey): {lastLine}";
        if (lower.Contains("privatekey") || lower.Contains("publickey") || lower.Contains("presharedkey") || lower.Contains("key"))
            return $"WireGuard Key Pair Error: {lastLine}";
        if (lower.Contains("no such host") || lower.Contains("lookup") || lower.Contains("endpoint"))
            return $"WireGuard Endpoint Error: {lastLine}";
        return $"wireproxy error: {lastLine}";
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

    private static string StripSocks5Section(string conf)
    {
        var sb = new StringBuilder();
        var skip = false;
        foreach (var line in conf.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var t = line.Trim();
            if (t.StartsWith("[") && t.EndsWith("]"))
            {
                skip = t.Equals("[Socks5]", StringComparison.OrdinalIgnoreCase);
            }
            if (!skip)
                sb.AppendLine(line);
        }
        return sb.ToString().TrimEnd();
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
