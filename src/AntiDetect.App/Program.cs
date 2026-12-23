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
        var launcher = new BrowserLauncher(storageService);

        Application.ApplicationExit += (_, _) => launcher.StopAll();
        Application.Run(new MainForm(brandService, storageService, launcher));
    }
}
