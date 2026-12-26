using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AntiDetect.App.Models;
using Microsoft.Data.Sqlite;

namespace AntiDetect.App.Services;

/// <summary>
/// Reads and decrypts Chromium's local Default\Login Data (DPAPI + AES-256-GCM v10/v11)
/// using native crypt32.dll (zero extra NuGet dependencies) so saved browser passwords
/// can be re-encrypted with ProfileVault's AES-256-GCM key and synced to the cloud.
/// </summary>
public sealed class BrowserPasswordService
{
    public List<SavedPasswordItem> ExtractFromProfile(string profileDir)
    {
        var result = new List<SavedPasswordItem>();
        var loginDataPath = Path.Combine(profileDir, "Default", "Login Data");
        var localStatePath = Path.Combine(profileDir, "Local State");
        if (!File.Exists(loginDataPath))
            return result;

        var masterKey = TryGetChromiumMasterKey(localStatePath);
        var tempDb = Path.Combine(Path.GetTempPath(), $"pv-ld-{Guid.NewGuid():N}.db");

        try
        {
            File.Copy(loginDataPath, tempDb, overwrite: true);
            using var conn = new SqliteConnection($"Data Source={tempDb};Mode=ReadOnly;Pooling=False");
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT origin_url, username_value, password_value FROM logins WHERE blacklisted_by_user = 0";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var url = reader.IsDBNull(0) ? "" : reader.GetString(0);
                var user = reader.IsDBNull(1) ? "" : reader.GetString(1);
                if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(user))
                    continue;

                var blob = reader.IsDBNull(2) ? Array.Empty<byte>() : (byte[])reader[2];
                var password = DecryptPasswordBlob(blob, masterKey);
                if (string.IsNullOrEmpty(password))
                    continue;

                result.Add(new SavedPasswordItem
                {
                    Url = url.Trim(),
                    Username = user.Trim(),
                    Password = password
                });
            }
        }
        catch { }
        finally
        {
            try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
        }

        return result;
    }

    public static List<SavedPasswordItem> Merge(List<SavedPasswordItem>? existing, List<SavedPasswordItem> incoming)
    {
        var merged = new List<SavedPasswordItem>(existing ?? new List<SavedPasswordItem>());
        var indexMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < merged.Count; i++)
        {
            var k = $"{merged[i].Url.Trim()}|{merged[i].Username.Trim()}";
            indexMap[k] = i;
        }
        foreach (var item in incoming)
        {
            if (string.IsNullOrWhiteSpace(item.Url) && string.IsNullOrWhiteSpace(item.Username)) continue;
            var k = $"{item.Url.Trim()}|{item.Username.Trim()}";
            if (indexMap.TryGetValue(k, out var idx))
                merged[idx] = item;
            else
            {
                indexMap[k] = merged.Count;
                merged.Add(item);
            }
        }
        return merged;
    }

    private static byte[]? TryGetChromiumMasterKey(string localStatePath)
    {
        try
        {
            if (!File.Exists(localStatePath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(localStatePath));
            if (!doc.RootElement.TryGetProperty("os_crypt", out var oc) ||
                !oc.TryGetProperty("encrypted_key", out var ekEl))
                return null;

            var b64 = ekEl.GetString();
            if (string.IsNullOrWhiteSpace(b64)) return null;
            var raw = Convert.FromBase64String(b64);
            // Strip leading "DPAPI" (5 bytes)
            if (raw.Length <= 5 || Encoding.ASCII.GetString(raw, 0, 5) != "DPAPI")
                return null;

            var enc = new byte[raw.Length - 5];
            Buffer.BlockCopy(raw, 5, enc, 0, enc.Length);
            return DpapiUnprotect(enc);
        }
        catch
        {
            return null;
        }
    }

    private static string DecryptPasswordBlob(byte[] blob, byte[]? masterKey)
    {
        if (blob == null || blob.Length == 0) return "";
        try
        {
            // Chromium AES-256-GCM format: "v10" or "v11" (3 bytes) + nonce (12 bytes) + ciphertext + tag (16 bytes)
            if (blob.Length > 31 && masterKey is { Length: 32 })
            {
                var prefix = Encoding.ASCII.GetString(blob, 0, 3);
                if (prefix == "v10" || prefix == "v11")
                {
                    var nonce = new byte[12];
                    Buffer.BlockCopy(blob, 3, nonce, 0, 12);
                    var tagOffset = blob.Length - 16;
                    var cipherLen = tagOffset - 15;
                    var cipher = new byte[cipherLen];
                    var tag = new byte[16];
                    Buffer.BlockCopy(blob, 15, cipher, 0, cipherLen);
                    Buffer.BlockCopy(blob, tagOffset, tag, 0, 16);

                    var plain = new byte[cipherLen];
                    using var aes = new AesGcm(masterKey, 16);
                    aes.Decrypt(nonce, cipher, tag, plain);
                    return Encoding.UTF8.GetString(plain);
                }
            }

            // Fallback: legacy raw DPAPI blob
            var dpapiPlain = DpapiUnprotect(blob);
            return dpapiPlain != null ? Encoding.UTF8.GetString(dpapiPlain) : "";
        }
        catch
        {
            return "";
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[]? DpapiUnprotect(byte[] encrypted)
    {
        var inBlob = new DATA_BLOB();
        var outBlob = new DATA_BLOB();
        try
        {
            inBlob.cbData = encrypted.Length;
            inBlob.pbData = Marshal.AllocHGlobal(encrypted.Length);
            Marshal.Copy(encrypted, 0, inBlob.pbData, encrypted.Length);

            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out outBlob))
                return null;

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }
}
