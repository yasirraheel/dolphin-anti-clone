using System.Text.Json;
using AntiDetect.App.Models;

namespace AntiDetect.App.Services;

public sealed class BrandService
{
    public BrandConfig Current { get; private set; }
    public string BrandDirectory { get; }
    public string BrandFilePath { get; }
    public string LogoDataUri { get; private set; } = "";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public BrandService()
    {
        BrandDirectory = Path.Combine(AppContext.BaseDirectory, "brand");
        BrandFilePath = Path.Combine(BrandDirectory, "brand.json");
        Current = LoadBrand();
        LogoDataUri = LoadLogoDataUri();
    }

    public BrandConfig LoadBrand()
    {
        try
        {
            if (File.Exists(BrandFilePath))
            {
                var json = File.ReadAllText(BrandFilePath);
                var cfg = JsonSerializer.Deserialize<BrandConfig>(json, JsonOptions);
                if (cfg != null)
                {
                    cfg.DataFolderName = SanitizeFolderName(cfg.DataFolderName);
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to default branding if brand.json is invalid
        }
        return new BrandConfig();
    }

    public BrandConfig SaveBrand(BrandConfig updated)
    {
        updated.DataFolderName = SanitizeFolderName(string.IsNullOrWhiteSpace(updated.DataFolderName) ? updated.AppName : updated.DataFolderName);
        Directory.CreateDirectory(BrandDirectory);
        File.WriteAllText(BrandFilePath, JsonSerializer.Serialize(updated, JsonOptions));
        Current = updated;
        LogoDataUri = LoadLogoDataUri();
        return Current;
    }

    private string LoadLogoDataUri()
    {
        var svgPath = Path.Combine(BrandDirectory, "logo.svg");
        if (File.Exists(svgPath))
        {
            var bytes = File.ReadAllBytes(svgPath);
            return "data:image/svg+xml;base64," + Convert.ToBase64String(bytes);
        }

        var pngPath = Path.Combine(BrandDirectory, "logo.png");
        if (File.Exists(pngPath))
        {
            var bytes = File.ReadAllBytes(pngPath);
            return "data:image/png;base64," + Convert.ToBase64String(bytes);
        }

        return "";
    }

    private static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "AntiDetect" : cleaned;
    }
}
