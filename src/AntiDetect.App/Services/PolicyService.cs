using AntiDetect.App.Models;
using Microsoft.Win32;

namespace AntiDetect.App.Services;

/// <summary>
/// Manages Chromium Enterprise Policies under HKCU\Software\Policies\Chromium.
/// Scoped to Chromium only (does NOT affect Google Chrome or require Administrator privileges).
/// </summary>
public sealed class PolicyService
{
    private const string ChromiumPolicyKey = @"Software\Policies\Chromium";
    private const string ExtBlocklistKey = @"Software\Policies\Chromium\ExtensionInstallBlocklist";
    private const string UrlBlocklistKey = @"Software\Policies\Chromium\URLBlocklist";

    public (bool ok, string message) Apply(AppSettings settings)
    {
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(ChromiumPolicyKey, writable: true)
                             ?? throw new InvalidOperationException("Could not open HKCU Chromium policy key.");

            if (settings.LockDevTools)
                root.SetValue("DeveloperToolsAvailability", 2, RegistryValueKind.DWord);
            else
                root.DeleteValue("DeveloperToolsAvailability", throwOnMissingValue: false);

            // ExtensionInstallBlocklist
            Registry.CurrentUser.DeleteSubKeyTree(ExtBlocklistKey, throwOnMissingSubKey: false);
            if (settings.BlockExtensions)
            {
                using var extKey = Registry.CurrentUser.CreateSubKey(ExtBlocklistKey, writable: true);
                extKey?.SetValue("1", "*", RegistryValueKind.String);
            }

            // URLBlocklist
            Registry.CurrentUser.DeleteSubKeyTree(UrlBlocklistKey, throwOnMissingSubKey: false);
            var blockedUrls = (settings.BlockedUrls ?? new List<string>())
                .Select(u => u.Trim())
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (blockedUrls.Count > 0)
            {
                using var urlKey = Registry.CurrentUser.CreateSubKey(UrlBlocklistKey, writable: true);
                for (int i = 0; i < blockedUrls.Count; i++)
                    urlKey?.SetValue((i + 1).ToString(), blockedUrls[i], RegistryValueKind.String);
            }

            return (true, "Chromium enterprise policies updated.");
        }
        catch (Exception ex)
        {
            return (false, $"Policy error: {ex.Message}");
        }
    }

    public object GetStatus()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(ChromiumPolicyKey, writable: false);
            var devToolsVal = root?.GetValue("DeveloperToolsAvailability");
            bool devToolsLocked = devToolsVal is int i && i == 2;

            using var extKey = Registry.CurrentUser.OpenSubKey(ExtBlocklistKey, writable: false);
            bool extBlocked = extKey?.GetValue("1")?.ToString() == "*";

            var urls = new List<string>();
            using var urlKey = Registry.CurrentUser.OpenSubKey(UrlBlocklistKey, writable: false);
            if (urlKey != null)
            {
                foreach (var name in urlKey.GetValueNames())
                {
                    var val = urlKey.GetValue(name)?.ToString();
                    if (!string.IsNullOrWhiteSpace(val)) urls.Add(val);
                }
            }

            return new
            {
                registryScope = @"HKCU\Software\Policies\Chromium",
                devToolsLocked,
                extensionsBlocked = extBlocked,
                blockedUrls = urls
            };
        }
        catch
        {
            return new
            {
                registryScope = @"HKCU\Software\Policies\Chromium",
                devToolsLocked = false,
                extensionsBlocked = false,
                blockedUrls = new List<string>()
            };
        }
    }
}
