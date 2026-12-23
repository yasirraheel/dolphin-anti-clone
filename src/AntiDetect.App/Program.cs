using AntiDetect.App.Services;

namespace AntiDetect.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        var brandService = new BrandService();
        var storageService = new StorageService(brandService.Current);
        var cookieService = new CookieService(storageService);
        var policyService = new PolicyService();
        var updateService = new UpdateService(storageService, brandService);
        var cloudSync = new CloudSyncService(storageService, brandService, cookieService);
        var cdpInjector = new CdpInjectorService(storageService, brandService, cookieService);
        var launcher = new BrowserLauncher(storageService, cdpInjector);

        Application.ApplicationExit += (_, _) =>
        {
            cdpInjector.StopAll();
            launcher.StopAll();
        };
        Application.Run(new MainForm(brandService, storageService, launcher, policyService, updateService, cookieService, cdpInjector, cloudSync));
    }
}
