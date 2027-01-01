using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AntiDetect.App.Models;

namespace AntiDetect.App.Services;

public sealed class AuthSession
{
    [JsonPropertyName("apiBaseUrl")]
    public string ApiBaseUrl { get; set; } = "";

    [JsonPropertyName("token")]
    public string Token { get; set; } = "";

    [JsonPropertyName("email")]
    public string Email { get; set; } = "";

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("totpEnabled")]
    public bool TotpEnabled { get; set; }

    [JsonPropertyName("role")]
    public string Role { get; set; } = "user";

    [JsonPropertyName("plan")]
    public string Plan { get; set; } = "Free";

    [JsonPropertyName("planId")]
    public int? PlanId { get; set; }

    [JsonPropertyName("maxProfiles")]
    public int MaxProfiles { get; set; } = 3;

    [JsonPropertyName("allowSharedProxies")]
    public bool AllowSharedProxies { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "active";

    [JsonPropertyName("emailVerified")]
    public bool EmailVerified { get; set; } = true;

    [JsonPropertyName("encKeyB64")]
    public string EncKeyB64 { get; set; } = "";
}

/// <summary>
/// Connects AntiDetect desktop app to the PHP + MySQL cloud backend:
///  - Register / Login / 2FA (TOTP)
///  - Profile & Proxy sync
///  - Client-side AES-256-GCM encrypted cookie sync (server never sees plain cookies!)
/// </summary>
public sealed class CloudSyncService
{
    private HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly StorageService _storage;
    private readonly BrandService _brand;
    private readonly CookieService _cookies;

    private string SessionFile => Path.Combine(_storage.DataDir, "auth.json");
    private string CacheOwnerFile => Path.Combine(_storage.DataDir, "cache_owner.txt");
    public AuthSession? Session { get; private set; }

    public bool IsLocalCacheOwnedByCurrentUser()
    {
        if (!IsAuthenticated) return false;
        try
        {
            if (!File.Exists(CacheOwnerFile)) return false;
            var owner = File.ReadAllText(CacheOwnerFile).Trim().ToLowerInvariant();
            return owner == Session!.Email.Trim().ToLowerInvariant();
        }
        catch { return false; }
    }

    public void ClearLocalCache()
    {
        try { _storage.SaveProfiles(new List<BrowserProfile>()); } catch { }
        try { _storage.SaveProxies(new List<ProxyConfig>()); } catch { }
        try { if (File.Exists(CacheOwnerFile)) File.Delete(CacheOwnerFile); } catch { }
    }

    private void MarkLocalCacheOwner()
    {
        if (!IsAuthenticated) return;
        try
        {
            _storage.EnsureDirectories();
            File.WriteAllText(CacheOwnerFile, Session!.Email.Trim().ToLowerInvariant());
        }
        catch { }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public CloudSyncService(StorageService storage, BrandService brand, CookieService cookies)
    {
        _storage = storage;
        _brand = brand;
        _cookies = cookies;
        Session = LoadSession();
    }

    public string ActiveAppProxy { get; private set; } = "";

    public static string ActiveGlobalProxyUrl { get; private set; } = "";
    public static string? ActiveGlobalProxyUser { get; private set; }
    public static string? ActiveGlobalProxyPass { get; private set; }

    public static HttpClient CreateProxiedHttpClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        if (!string.IsNullOrWhiteSpace(ActiveGlobalProxyUrl))
        {
            var webProxy = new System.Net.WebProxy(ActiveGlobalProxyUrl);
            if (!string.IsNullOrWhiteSpace(ActiveGlobalProxyUser))
            {
                webProxy.Credentials = new System.Net.NetworkCredential(ActiveGlobalProxyUser, ActiveGlobalProxyPass ?? "");
            }
            handler.Proxy = webProxy;
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }
        return new HttpClient(handler) { Timeout = timeout };
    }

    public void ConfigureAppProxy(string? proxyUrl, string? username = null, string? password = null)
    {
        ActiveGlobalProxyUrl = string.IsNullOrWhiteSpace(proxyUrl) ? "" : proxyUrl.Trim();
        ActiveGlobalProxyUser = string.IsNullOrWhiteSpace(username) ? null : username;
        ActiveGlobalProxyPass = password;
        ActiveAppProxy = ActiveGlobalProxyUrl;

        var next = CreateProxiedHttpClient(TimeSpan.FromSeconds(25));
        var prev = _http;
        _http = next;
        try { prev.Dispose(); } catch { }
    }

    public string ApiBaseUrl =>
        (!string.IsNullOrWhiteSpace(Session?.ApiBaseUrl) ? Session.ApiBaseUrl : _brand.Current.ApiBaseUrl)
        .TrimEnd('/');

    public bool IsAuthenticated => Session != null && !string.IsNullOrWhiteSpace(Session.Token);

    public object GetPublicStatus() => new
    {
        authenticated = IsAuthenticated,
        apiBaseUrl = ApiBaseUrl,
        email = Session?.Email ?? "",
        displayName = Session?.DisplayName ?? "",
        totpEnabled = Session?.TotpEnabled ?? false,
        role = Session?.Role ?? "user",
        plan = Session?.Plan ?? "Free",
        planId = Session?.PlanId,
        maxProfiles = Session?.MaxProfiles ?? 3,
        allowSharedProxies = Session?.AllowSharedProxies ?? false,
        status = Session?.Status ?? "active",
        emailVerified = Session?.EmailVerified ?? true
    };

    public bool IsAdmin => string.Equals(Session?.Role, "admin", StringComparison.OrdinalIgnoreCase);

    public async Task<AppSettings> FetchAndApplyGlobalPoliciesAsync(AppSettings current)
    {
        EnsureAuth();
        var res = await GetAsync(ApiBaseUrl, "/api/policies", Session!.Token);
        using var doc = JsonDocument.Parse(res);
        var root = doc.RootElement;
        if (root.TryGetProperty("lockDevTools", out var ld))
            current.LockDevTools = ld.GetBoolean();
        if (root.TryGetProperty("blockExtensions", out var be))
            current.BlockExtensions = be.GetBoolean();
        if (root.TryGetProperty("blockedUrls", out var bu) && bu.ValueKind == JsonValueKind.Array)
            current.BlockedUrls = bu.Deserialize<List<string>>() ?? new List<string>();
        if (root.TryGetProperty("allowedUrls", out var au) && au.ValueKind == JsonValueKind.Array)
            current.AllowedUrls = au.Deserialize<List<string>>() ?? new List<string>();
        if (root.TryGetProperty("defaultStartUrl", out var dsu) && dsu.ValueKind == JsonValueKind.String)
        {
            var val = dsu.GetString() ?? "";
            if (!string.IsNullOrWhiteSpace(val)) current.DefaultStartUrl = val;
        }
        _storage.SaveSettings(current);
        return current;
    }

    public async Task<object> SaveGlobalPoliciesAsync(AppSettings settings)
    {
        EnsureAuth();
        var res = await PostAsync(ApiBaseUrl, "/api/admin/policies", new
        {
            lockDevTools = settings.LockDevTools,
            blockExtensions = settings.BlockExtensions,
            blockedUrls = settings.BlockedUrls ?? new List<string>(),
            allowedUrls = settings.AllowedUrls ?? new List<string>(),
            defaultStartUrl = settings.DefaultStartUrl ?? ""
        }, Session!.Token);
        _storage.SaveSettings(settings);
        return JsonDocument.Parse(res).RootElement.Clone();
    }

    public async Task<object> RefreshMeAsync()
    {
        EnsureAuth();
        var res = await GetAsync(ApiBaseUrl, "/api/me", Session!.Token);
        using var doc = JsonDocument.Parse(res);
        var u = doc.RootElement.GetProperty("user");
        ApplyUserJsonToSession(Session, u);
        SaveSession(Session);
        return GetPublicStatus();
    }

    public async Task<string> SignupRequestAsync(string email, string password, string displayName, string? apiUrl = null)
    {
        var baseUrl = CleanUrl(apiUrl ?? ApiBaseUrl);
        var res = await PostAsync(baseUrl, "/api/signup/request", new
        {
            email,
            password,
            displayName
        });
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.TryGetProperty("message", out var m)
            ? m.GetString() ?? "Verification code sent."
            : "Verification code sent.";
    }

    public async Task<object> SignupVerifyAsync(string email, string password, string code, string? apiUrl = null)
    {
        var baseUrl = CleanUrl(apiUrl ?? ApiBaseUrl);
        var res = await PostAsync(baseUrl, "/api/signup/verify", new
        {
            email,
            code,
            deviceName = Environment.MachineName
        });
        using var doc = JsonDocument.Parse(res);
        var token = doc.RootElement.GetProperty("token").GetString() ?? "";
        var u = doc.RootElement.GetProperty("user");
        SaveSessionFromLogin(baseUrl, token, email, password, u);
        return new { auth = GetPublicStatus() };
    }

    public async Task<JsonElement> AdminListPlansAsync()
    {
        EnsureAuth();
        var res = await GetAsync(ApiBaseUrl, "/api/admin/plans", Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.GetProperty("plans").Clone();
    }

    public async Task<JsonElement> AdminCreatePlanAsync(string name, string description, int maxProfiles, bool allowSharedProxies, bool isDefaultSignup)
    {
        EnsureAuth();
        var res = await PostAsync(ApiBaseUrl, "/api/admin/plans", new
        {
            name,
            description,
            maxProfiles,
            allowSharedProxies,
            isDefaultSignup
        }, Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.GetProperty("plan").Clone();
    }

    public async Task AdminUpdatePlanAsync(int planId, string name, string description, int maxProfiles, bool allowSharedProxies, bool isDefaultSignup)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, $"/api/admin/plans/{planId}/update", new
        {
            name,
            description,
            maxProfiles,
            allowSharedProxies,
            isDefaultSignup
        }, Session!.Token);
    }

    public async Task AdminSetDefaultPlanAsync(int planId)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, $"/api/admin/plans/{planId}/set-default", new { }, Session!.Token);
    }

    public async Task AdminDeletePlanAsync(int planId)
    {
        EnsureAuth();
        await DeleteAsync(ApiBaseUrl, $"/api/admin/plans/{planId}", Session!.Token);
    }

    public async Task<JsonElement> AdminGetSmtpAsync()
    {
        EnsureAuth();
        var res = await GetAsync(ApiBaseUrl, "/api/admin/smtp", Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.Clone();
    }

    public async Task AdminSaveSmtpAsync(string host, int port, string encryption, string username, string password, string fromEmail, string fromName, bool signupEnabled)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, "/api/admin/smtp", new
        {
            host,
            port,
            encryption,
            username,
            password,
            fromEmail,
            fromName,
            signupEnabled
        }, Session!.Token);
    }

    public async Task<string> AdminTestSmtpAsync(string toEmail)
    {
        EnsureAuth();
        var res = await PostAsync(ApiBaseUrl, "/api/admin/smtp/test", new { toEmail }, Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.TryGetProperty("message", out var m)
            ? m.GetString() ?? "Test email sent."
            : "Test email sent.";
    }

    public async Task<JsonElement> AdminCreateUserV2Async(string email, string password, string displayName, string role, int? planId, string plan, int maxProfiles, bool allowSharedProxies)
    {
        EnsureAuth();
        var res = await PostAsync(ApiBaseUrl, "/api/admin/users", new
        {
            email,
            password,
            displayName,
            role,
            planId,
            plan,
            maxProfiles,
            allowSharedProxies
        }, Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.Clone();
    }

    public async Task AdminUpdateUserAsync(int userId, int? planId, string plan, int maxProfiles, bool allowSharedProxies, string status)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, $"/api/admin/users/{userId}/update", new
        {
            planId,
            plan,
            maxProfiles,
            allowSharedProxies,
            status
        }, Session!.Token);
    }

    public async Task AdminDeleteUserAsync(int userId)
    {
        EnsureAuth();
        await DeleteAsync(ApiBaseUrl, $"/api/admin/users/{userId}", Session!.Token);
    }

    public async Task<JsonElement> AdminListUsersAsync()
    {
        EnsureAuth();
        var res = await GetAsync(ApiBaseUrl, "/api/admin/users", Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.GetProperty("users").Clone();
    }

    public async Task<JsonElement> AdminCreateUserAsync(string email, string password, string displayName, string role, List<string>? assignedProfileIds = null, int credits = 100, int generationCost = 10)
    {
        EnsureAuth();
        var res = await PostAsync(ApiBaseUrl, "/api/admin/users", new
        {
            email,
            password,
            displayName,
            role,
            credits,
            generationCost,
            assignedProfileIds = assignedProfileIds ?? new List<string>()
        }, Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.GetProperty("user").Clone();
    }

    public async Task AdminUpdateCreditsAsync(int userId, int credits, int generationCost)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, $"/api/admin/users/{userId}/credits", new
        {
            credits,
            generationCost
        }, Session!.Token);
    }

    public async Task<int> AdminGetFlowVideoCostAsync()
    {
        EnsureAuth();
        var json = await GetAsync(ApiBaseUrl, "/api/admin/settings", Session!.Token);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("flowVideoCost", out var el) ? el.GetInt32() : 10;
    }

    public async Task<int> AdminSaveFlowVideoCostAsync(int flowVideoCost)
    {
        EnsureAuth();
        var json = await PostAsync(ApiBaseUrl, "/api/admin/settings", new { flowVideoCost }, Session!.Token);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("flowVideoCost", out var el) ? el.GetInt32() : flowVideoCost;
    }

    public async Task<List<SharedBookmarkItem>> ListBookmarksAsync()
    {
        EnsureAuth();
        var json = await GetAsync(ApiBaseUrl, "/api/bookmarks", Session!.Token);
        using var doc = JsonDocument.Parse(json);
        var list = new List<SharedBookmarkItem>();
        if (doc.RootElement.TryGetProperty("bookmarks", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                list.Add(new SharedBookmarkItem
                {
                    Id = item.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : 0,
                    Title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "",
                    Url = item.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : ""
                });
            }
        }
        return list;
    }

    public async Task AddBookmarkAsync(string title, string url)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, "/api/bookmarks", new { title, url }, Session!.Token);
    }

    public async Task DeleteBookmarkAsync(int id)
    {
        EnsureAuth();
        await DeleteAsync(ApiBaseUrl, $"/api/bookmarks/{id}", Session!.Token);
    }

    public async Task<(bool Ok, string IpInfo, string Message)> TestAppProxyLiveAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
            var json = await _http.GetStringAsync("http://ip-api.com/json/?fields=status,message,query,country", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("status", out var st) && st.GetString() == "success")
            {
                var ip = r.TryGetProperty("query", out var ipEl) ? ipEl.GetString() ?? "" : "";
                var country = r.TryGetProperty("country", out var cEl) ? cEl.GetString() ?? "" : "";
                var mode = string.IsNullOrWhiteSpace(ActiveAppProxy) ? "Direct" : "Proxy";
                // Verify HTTPS to our actual vault API works over this proxy too
                try
                {
                    using var apiCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    using var apiResp = await _http.GetAsync($"{ApiBaseUrl}/api/health", apiCts.Token);
                    if (!apiResp.IsSuccessStatusCode)
                        return (false, $"{ip} · {country}", $"IP OK ({country}), but Vault API returned HTTP {(int)apiResp.StatusCode}");
                }
                catch (Exception apiEx)
                {
                    var detail = apiEx.InnerException?.Message ?? apiEx.Message;
                    return (false, $"{ip} · {country}", $"IP OK ({country}), but Vault HTTPS failed: {detail}");
                }
                return (true, $"{ip} · {country}", $"Connected ({mode}): {ip} · {country}");
            }
            var errMsg = r.TryGetProperty("message", out var mEl) ? mEl.GetString() ?? "IP lookup failed" : "IP lookup failed";
            return (false, "", errMsg);
        }
        catch (Exception ex)
        {
            return (false, "", ex.InnerException?.Message ?? ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync()
    {
        try
        {
            var url = $"{ApiBaseUrl.TrimEnd('/')}/api/health";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var resp = await _http.SendAsync(req, cts.Token);
            if (resp.IsSuccessStatusCode)
                return (true, "Server connection is working properly.");
            if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 429)
                return (false, "Your IP address seems blocked or suspicious. Please turn your router off and back on, change your IP, or connect a VPN and try again.");
            return (false, $"Server responded with error ({(int)resp.StatusCode}). Please check your internet or try changing your IP.");
        }
        catch
        {
            return (false, "Could not reach the server. Your IP address may be blocked or suspicious. Please turn your router off and back on, change your IP, or connect a VPN and try again.");
        }
    }

    public async Task<(int Credits, int GenerationCost, bool Unlimited)> GetMyCreditsAsync()
    {
        EnsureAuth();
        var json = await GetAsync(ApiBaseUrl, "/api/credits", Session!.Token);
        using var doc = JsonDocument.Parse(json);
        var credits = doc.RootElement.TryGetProperty("credits", out var cEl) ? cEl.GetInt32() : 0;
        var cost = doc.RootElement.TryGetProperty("generationCost", out var gEl) ? gEl.GetInt32() : 10;
        var unlimited = doc.RootElement.TryGetProperty("unlimited", out var uEl) && uEl.GetBoolean();
        return (credits, cost, unlimited);
    }

    public async Task AdminAssignProfilesAsync(int userId, List<string> assignedProfileIds)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, $"/api/admin/users/{userId}/profiles", new
        {
            assignedProfileIds
        }, Session!.Token);
    }

    public async Task<List<BrowserProfile>> AdminListProfilesForUserAsync(int userId)
    {
        EnsureAuth();
        var res = await GetAsync(ApiBaseUrl, $"/api/profiles?userId={userId}", Session!.Token);
        using var doc = JsonDocument.Parse(res);
        return doc.RootElement.GetProperty("profiles").Deserialize<List<BrowserProfile>>(JsonOptions)
               ?? new List<BrowserProfile>();
    }

    public async Task AdminSaveProfileForUserAsync(BrowserProfile profile, int ownerUserId)
    {
        EnsureAuth();
        var payload = new
        {
            id = profile.Id,
            ownerUserId,
            name = profile.Name,
            notes = profile.Notes,
            tags = profile.Tags,
            folder = profile.Folder,
            platform = profile.Platform,
            platformVersion = profile.PlatformVersion,
            browserBrand = profile.BrowserBrand,
            cpuCores = profile.CpuCores,
            seed = profile.Seed,
            timezone = profile.Timezone,
            language = profile.Language,
            country = profile.Country,
            startUrl = profile.StartUrl,
            proxyId = profile.ProxyId,
            proxyOverride = profile.ProxyOverride,
            lastLaunchedAt = profile.LastLaunchedAt
        };
        await PostAsync(ApiBaseUrl, "/api/profiles/save", payload, Session!.Token);
    }

    public async Task<object> RegisterAsync(string email, string password, string displayName, string? apiUrl = null)
    {
        var baseUrl = CleanUrl(apiUrl ?? ApiBaseUrl);
        var res = await PostAsync(baseUrl, "/api/register", new
        {
            email,
            password,
            displayName,
            deviceName = Environment.MachineName
        });

        using var doc = JsonDocument.Parse(res);
        var token = doc.RootElement.GetProperty("token").GetString() ?? "";
        var u = doc.RootElement.GetProperty("user");
        SaveSessionFromLogin(baseUrl, token, email, password, u);
        return GetPublicStatus();
    }

    public async Task<object> LoginAsync(string email, string password, string? apiUrl = null)
    {
        var baseUrl = CleanUrl(apiUrl ?? ApiBaseUrl);
        var res = await PostAsync(baseUrl, "/api/login", new
        {
            email,
            password,
            deviceName = Environment.MachineName
        });

        using var doc = JsonDocument.Parse(res);
        if (doc.RootElement.TryGetProperty("requires2fa", out var req) && req.GetBoolean())
        {
            return new
            {
                requires2fa = true,
                challengeToken = doc.RootElement.GetProperty("challengeToken").GetString() ?? "",
                apiBaseUrl = baseUrl,
                email
            };
        }

        var token = doc.RootElement.GetProperty("token").GetString() ?? "";
        var u = doc.RootElement.GetProperty("user");
        SaveSessionFromLogin(baseUrl, token, email, password, u);
        return new { requires2fa = false, auth = GetPublicStatus() };
    }

    public async Task<object> Verify2faLoginAsync(string challengeToken, string code, string email, string password, string? apiUrl = null)
    {
        var baseUrl = CleanUrl(apiUrl ?? ApiBaseUrl);
        var res = await PostAsync(baseUrl, "/api/2fa/verify-login", new
        {
            challengeToken,
            code,
            deviceName = Environment.MachineName
        });

        using var doc = JsonDocument.Parse(res);
        var token = doc.RootElement.GetProperty("token").GetString() ?? "";
        var u = doc.RootElement.GetProperty("user");
        SaveSessionFromLogin(baseUrl, token, email, password, u);
        return new { auth = GetPublicStatus() };
    }

    public async Task<object> Setup2faAsync()
    {
        EnsureAuth();
        var res = await PostAsync(ApiBaseUrl, "/api/2fa/setup", new { }, Session!.Token);
        using var doc = JsonDocument.Parse(res);
        var secret = doc.RootElement.GetProperty("secret").GetString() ?? "";
        var otpAuthUri = doc.RootElement.GetProperty("otpAuthUri").GetString() ?? "";
        var qrDataUri = GenerateQrDataUri(otpAuthUri);
        return new
        {
            secret,
            otpAuthUri,
            qrDataUri
        };
    }

    private static string GenerateQrDataUri(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.Q);
        using var qr = new QRCoder.PngByteQRCode(data);
        var pngBytes = qr.GetGraphic(8);
        return "data:image/png;base64," + Convert.ToBase64String(pngBytes);
    }

    public async Task<object> Enable2faAsync(string code)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, "/api/2fa/enable", new { code }, Session!.Token);
        Session.TotpEnabled = true;
        SaveSession(Session);
        return GetPublicStatus();
    }

    public async Task<object> Disable2faAsync(string code)
    {
        EnsureAuth();
        await PostAsync(ApiBaseUrl, "/api/2fa/disable", new { code }, Session!.Token);
        Session.TotpEnabled = false;
        SaveSession(Session);
        return GetPublicStatus();
    }

    public async Task LogoutAsync()
    {
        if (IsAuthenticated)
        {
            try { await PostAsync(ApiBaseUrl, "/api/logout", new { }, Session!.Token); } catch { }
        }
        Session = null;
        try { if (File.Exists(SessionFile)) File.Delete(SessionFile); } catch { }
    }

    public async Task PushProfileAsync(BrowserProfile profile)
    {
        if (!IsAuthenticated) return;
        var encryptedCreds = EncryptVaultCredentials(profile);
        var wire = new
        {
            id = profile.Id,
            name = profile.Name,
            status = profile.Status,
            notes = profile.Notes,
            tags = profile.Tags,
            folder = profile.Folder,
            platform = profile.Platform,
            platformVersion = profile.PlatformVersion,
            browserBrand = profile.BrowserBrand,
            cpuCores = profile.CpuCores,
            seed = profile.Seed,
            timezone = profile.Timezone,
            language = profile.Language,
            country = profile.Country,
            startUrl = profile.StartUrl,
            proxyId = profile.ProxyId,
            proxyOverride = profile.ProxyOverride,
            allowedUrls = profile.AllowedUrls,
            debugPort = profile.DebugPort,
            lastLaunchedAt = profile.LastLaunchedAt,
            createdAt = profile.CreatedAt,
            vaultCredsEncrypted = encryptedCreds
            // Plaintext accountUsername / accountPassword / totpSecret / backupCodes are NEVER sent to server
        };
        await PostAsync(ApiBaseUrl, "/api/profiles/save", wire, Session!.Token);
    }

    public string EncryptVaultCredentials(BrowserProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.AccountUsername) &&
            string.IsNullOrWhiteSpace(profile.AccountPassword) &&
            string.IsNullOrWhiteSpace(profile.TotpSecret) &&
            string.IsNullOrWhiteSpace(profile.BackupCodes) &&
            string.IsNullOrWhiteSpace(profile.ProfileBookmarks) &&
            string.IsNullOrWhiteSpace(profile.Purpose) &&
            (profile.SavedPasswords == null || profile.SavedPasswords.Count == 0))
        {
            return "";
        }
        var payload = JsonSerializer.Serialize(new
        {
            u = profile.AccountUsername ?? "",
            p = profile.AccountPassword ?? "",
            t = profile.TotpSecret ?? "",
            b = profile.BackupCodes ?? "",
            bk = profile.ProfileBookmarks ?? "",
            pr = profile.Purpose ?? "",
            sp = profile.SavedPasswords ?? new List<SavedPasswordItem>()
        });
        var key = DeriveProfileSyncKey(ApiBaseUrl, profile.Id);
        return EncryptAesGcm(payload, key);
    }

    public void DecryptVaultCredentialsInto(BrowserProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.VaultCredsEncrypted)) return;
        try
        {
            var key = DeriveProfileSyncKey(ApiBaseUrl, profile.Id);
            var plain = DecryptAesGcm(profile.VaultCredsEncrypted, key);
            using var doc = JsonDocument.Parse(plain);
            var r = doc.RootElement;
            if (r.TryGetProperty("u", out var uEl)) profile.AccountUsername = uEl.GetString() ?? "";
            if (r.TryGetProperty("p", out var pEl)) profile.AccountPassword = pEl.GetString() ?? "";
            if (r.TryGetProperty("t", out var tEl)) profile.TotpSecret = tEl.GetString() ?? "";
            if (r.TryGetProperty("b", out var bEl)) profile.BackupCodes = bEl.GetString() ?? "";
            if (r.TryGetProperty("bk", out var bkEl)) profile.ProfileBookmarks = bkEl.GetString() ?? "";
            if (r.TryGetProperty("pr", out var prEl)) profile.Purpose = prEl.GetString() ?? "";
            if (r.TryGetProperty("sp", out var spEl) && spEl.ValueKind == JsonValueKind.Array)
            {
                profile.SavedPasswords = spEl.Deserialize<List<SavedPasswordItem>>(JsonOptions) ?? new List<SavedPasswordItem>();
            }
        }
        catch { }
    }

    public async Task DeleteProfileRemoteAsync(string profileId)
    {
        if (!IsAuthenticated) return;
        await DeleteAsync(ApiBaseUrl, $"/api/profiles/{Uri.EscapeDataString(profileId)}", Session!.Token);
    }

    public async Task PushProxyAsync(ProxyConfig proxy)
    {
        if (!IsAuthenticated) return;
        var wgEnc = "";
        if (!string.IsNullOrWhiteSpace(proxy.WireGuardConfig))
        {
            var key = DeriveProfileSyncKey(ApiBaseUrl, "proxy:" + proxy.Id);
            wgEnc = EncryptAesGcm(proxy.WireGuardConfig, key);
        }
        var wire = new
        {
            id = proxy.Id,
            name = proxy.Name,
            protocol = proxy.Protocol,
            host = proxy.Host,
            port = proxy.Port,
            username = proxy.Username,
            password = proxy.Password,
            country = proxy.Country,
            changeIpUrl = proxy.ChangeIpUrl,
            wireguardEncrypted = wgEnc,
            isShared = proxy.IsShared
            // Plaintext wireGuardConfig (PrivateKey) is NEVER sent to server
        };
        await PostAsync(ApiBaseUrl, "/api/proxies/save", wire, Session!.Token);
    }

    public void DecryptWireGuardInto(ProxyConfig proxy)
    {
        if (string.IsNullOrWhiteSpace(proxy.WireGuardEncrypted)) return;
        try
        {
            var key = DeriveProfileSyncKey(ApiBaseUrl, "proxy:" + proxy.Id);
            proxy.WireGuardConfig = DecryptAesGcm(proxy.WireGuardEncrypted, key);
        }
        catch { }
    }

    public async Task DeleteProxyRemoteAsync(string proxyId)
    {
        if (!IsAuthenticated) return;
        await DeleteAsync(ApiBaseUrl, $"/api/proxies/{Uri.EscapeDataString(proxyId)}", Session!.Token);
    }

    public async Task<int> UploadCookiesEncryptedAsync(string profileId, string plainCookiesJson)
    {
        if (!IsAuthenticated) return 0;
        var parsed = _cookies.Parse(plainCookiesJson);
        if (parsed.Count == 0) return 0;

        var key = DeriveProfileSyncKey(ApiBaseUrl, profileId);
        var encrypted = EncryptAesGcm(plainCookiesJson, key);
        await PostAsync(ApiBaseUrl, $"/api/profiles/{Uri.EscapeDataString(profileId)}/cookies", new
        {
            encryptedPayload = encrypted,
            cookieCount = parsed.Count
        }, Session!.Token);
        return parsed.Count;
    }

    public async Task<int> DownloadAndQueueCookiesAsync(string profileId)
    {
        if (!IsAuthenticated) return 0;
        var res = await GetAsync(ApiBaseUrl, $"/api/profiles/{Uri.EscapeDataString(profileId)}/cookies", Session!.Token);
        using var doc = JsonDocument.Parse(res);
        if (!doc.RootElement.TryGetProperty("encryptedPayload", out var encEl) || encEl.ValueKind != JsonValueKind.String)
            return 0;

        var enc = encEl.GetString();
        if (string.IsNullOrWhiteSpace(enc)) return 0;

        string? plain = null;
        // 1. Try shared per-profile key (works seamlessly across Admin + assigned Users!)
        try
        {
            plain = DecryptAesGcm(enc, DeriveProfileSyncKey(ApiBaseUrl, profileId));
        }
        catch
        {
            // 2. Backwards compatibility for cookies encrypted with old per-user key
            if (!string.IsNullOrWhiteSpace(Session?.EncKeyB64))
            {
                plain = DecryptAesGcm(enc, Convert.FromBase64String(Session.EncKeyB64));
            }
        }
        if (string.IsNullOrWhiteSpace(plain)) return 0;
        return _cookies.SavePending(profileId, plain);
    }

    private static byte[] DeriveProfileSyncKey(string apiBaseUrl, string profileId)
    {
        var input = Encoding.UTF8.GetBytes($"profilevault-personal-v1:{apiBaseUrl.TrimEnd('/').ToLowerInvariant()}:{profileId}");
        var salt = Encoding.UTF8.GetBytes("profilevault-personal-salt-v1");
        return Rfc2898DeriveBytes.Pbkdf2(input, salt, 100_000, HashAlgorithmName.SHA256, 32);
    }

    public async Task<(List<BrowserProfile> profiles, List<ProxyConfig> proxies, int cookiesSynced)> PullAllAsync()
    {
        EnsureAuth();

        var sameOwner = IsLocalCacheOwnedByCurrentUser();
        var localProfilesBefore = sameOwner ? _storage.LoadProfiles() : new List<BrowserProfile>();
        var dirtyLocalProfiles = new Dictionary<string, BrowserProfile>(StringComparer.Ordinal);

        // 1. ONLY push locally edited/unsynced profiles if local cache belongs to THIS exact logged-in user!
        if (sameOwner)
        {
            foreach (var lp in localProfilesBefore.Where(p => p.PendingSync))
            {
                try
                {
                    await PushProfileAsync(lp);
                    lp.PendingSync = false;
                }
                catch
                {
                    dirtyLocalProfiles[lp.Id] = lp;
                }
            }
            _storage.SaveProfiles(localProfilesBefore);
        }

        var pRes = await GetAsync(ApiBaseUrl, "/api/profiles", Session!.Token);
        using var pDoc = JsonDocument.Parse(pRes);
        var remoteProfiles = pDoc.RootElement.GetProperty("profiles").Deserialize<List<BrowserProfile>>(JsonOptions)
                       ?? new List<BrowserProfile>();

        foreach (var rp in remoteProfiles)
            DecryptVaultCredentialsInto(rp);

        var pxRes = await GetAsync(ApiBaseUrl, "/api/proxies", Session.Token);
        using var pxDoc = JsonDocument.Parse(pxRes);
        var remoteProxies = pxDoc.RootElement.GetProperty("proxies").Deserialize<List<ProxyConfig>>(JsonOptions)
                      ?? new List<ProxyConfig>();

        foreach (var rx in remoteProxies)
            DecryptWireGuardInto(rx);

        List<BrowserProfile> profiles;
        List<ProxyConfig> proxies;

        if (sameOwner)
        {
            // Preserve local-only drafts & dirty edits for the SAME user only
            var remoteProfileIds = new HashSet<string>(remoteProfiles.Select(p => p.Id));
            var localOnlyProfiles = localProfilesBefore.Where(p => !remoteProfileIds.Contains(p.Id)).ToList();
            var mergedRemote = remoteProfiles
                .Select(rp => dirtyLocalProfiles.TryGetValue(rp.Id, out var dirtyLocal) ? dirtyLocal : rp)
                .ToList();
            profiles = new List<BrowserProfile>(localOnlyProfiles);
            profiles.AddRange(mergedRemote);

            var remoteProxyIds = new HashSet<string>(remoteProxies.Select(p => p.Id));
            var localOnlyProxies = _storage.LoadProxies().Where(p => !remoteProxyIds.Contains(p.Id) && p.IsOwner).ToList();
            foreach (var lpx in localOnlyProxies)
            {
                try { await PushProxyAsync(lpx); } catch { }
            }
            proxies = new List<ProxyConfig>(localOnlyProxies);
            proxies.AddRange(remoteProxies);
        }
        else
        {
            // DIFFERENT user (or first login on this PC): NEVER leak or merge previous user's local cache!
            profiles = remoteProfiles;
            proxies = remoteProxies;
        }

        _storage.SaveProfiles(profiles);
        _storage.SaveProxies(proxies);
        MarkLocalCacheOwner();

        int cookiesSynced = 0;
        foreach (var profile in remoteProfiles)
        {
            try
            {
                var c = await DownloadAndQueueCookiesAsync(profile.Id);
                cookiesSynced += c;
            }
            catch { }
        }

        return (profiles, proxies, cookiesSynced);
    }

    private static void ApplyUserJsonToSession(AuthSession s, JsonElement user)
    {
        if (user.TryGetProperty("email", out var em)) s.Email = em.GetString() ?? s.Email;
        if (user.TryGetProperty("displayName", out var dn)) s.DisplayName = dn.GetString() ?? "";
        if (user.TryGetProperty("totpEnabled", out var te)) s.TotpEnabled = te.GetBoolean();
        if (user.TryGetProperty("role", out var rl)) s.Role = rl.GetString() ?? "user";
        if (user.TryGetProperty("plan", out var pl)) s.Plan = pl.GetString() ?? "Free";
        if (user.TryGetProperty("planId", out var pid))
            s.PlanId = pid.ValueKind == JsonValueKind.Number ? pid.GetInt32() : null;
        if (user.TryGetProperty("maxProfiles", out var mp) && mp.ValueKind == JsonValueKind.Number)
            s.MaxProfiles = mp.GetInt32();
        if (user.TryGetProperty("allowSharedProxies", out var asp))
            s.AllowSharedProxies = asp.GetBoolean();
        if (user.TryGetProperty("status", out var st)) s.Status = st.GetString() ?? "active";
        if (user.TryGetProperty("emailVerified", out var ev)) s.EmailVerified = ev.GetBoolean();
    }

    private void SaveSessionFromLogin(string baseUrl, string token, string email, string password, JsonElement user)
    {
        var key = DeriveEncryptionKey(email.Trim().ToLowerInvariant(), password);
        Session = new AuthSession
        {
            ApiBaseUrl = baseUrl,
            Token = token,
            Email = email,
            EncKeyB64 = Convert.ToBase64String(key)
        };
        ApplyUserJsonToSession(Session, user);
        SaveSession(Session);
    }

    private static byte[] DeriveEncryptionKey(string email, string password)
    {
        var salt = Encoding.UTF8.GetBytes($"antidetect-e2ee:{email}");
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            100_000,
            HashAlgorithmName.SHA256,
            32);
    }

    private static string EncryptAesGcm(string plaintext, byte[] key)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        var combined = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, combined, nonce.Length + tag.Length, cipher.Length);
        return Convert.ToBase64String(combined);
    }

    private static string DecryptAesGcm(string base64, byte[] key)
    {
        var combined = Convert.FromBase64String(base64);
        var nonce = combined[..12];
        var tag = combined[12..28];
        var cipher = combined[28..];
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    private void EnsureAuth()
    {
        if (!IsAuthenticated)
            throw new InvalidOperationException("Please sign in to your cloud account first.");
    }

    private static string CleanUrl(string url)
    {
        var u = url.Trim().TrimEnd('/');
        if (!u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !u.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            u = "https://" + u;
        return u;
    }

    private async Task<HttpResponseMessage> SendSafeAsync(HttpRequestMessage req)
    {
        try
        {
            return await _http.SendAsync(req);
        }
        catch (HttpRequestException ex)
        {
            var inner = ex.InnerException?.Message;
            var msg = string.IsNullOrWhiteSpace(inner) ? ex.Message : $"{ex.Message} ({inner})";
            if (!string.IsNullOrWhiteSpace(ActiveAppProxy) &&
                (msg.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("EOF", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("reset", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"App Proxy SSL/Connection failed — try Direct or another country in Settings. Detail: {msg}", ex);
            }
            throw new InvalidOperationException(msg, ex);
        }
    }

    private async Task<string> GetAsync(string baseUrl, string path, string? token = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await SendSafeAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ExtractError(body, resp.StatusCode));
        return body;
    }

    private async Task<string> PostAsync(string baseUrl, string path, object payload, string? token = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + path)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await SendSafeAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ExtractError(body, resp.StatusCode));
        return body;
    }

    private async Task DeleteAsync(string baseUrl, string path, string? token = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, baseUrl + path);
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await SendSafeAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ExtractError(body, resp.StatusCode));
    }

    private static string ExtractError(string body, System.Net.HttpStatusCode status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e))
                return e.GetString() ?? $"HTTP {(int)status}";
        }
        catch { }
        return $"HTTP {(int)status}: {body}";
    }

    private AuthSession? LoadSession()
    {
        try
        {
            if (File.Exists(SessionFile))
                return JsonSerializer.Deserialize<AuthSession>(File.ReadAllText(SessionFile), JsonOptions);
        }
        catch { }
        return null;
    }

    private void SaveSession(AuthSession session)
    {
        _storage.EnsureDirectories();
        File.WriteAllText(SessionFile, JsonSerializer.Serialize(session, JsonOptions));
    }
}

public sealed class SharedBookmarkItem
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}
