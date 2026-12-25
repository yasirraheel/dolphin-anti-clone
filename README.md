# AntiDetect — White-Label Browser Manager (C# .NET 8 + WebView2)

A lightweight, branded Windows desktop browser profile manager inspired by Dolphin Anty — built **without recompiling Chromium** and designed for **instant dynamic white-label rebranding**.

## Features (Phase 1)
- **Native Windows Desktop Shell (C# .NET 8 + WebView2):** Small footprint (~5–15 MB installer target) using Windows' built-in WebView2 runtime.
- **Dolphin Anty-Style Dark UI:** Left sidebar navigation, profile table with status pills, proxy assignment, tags, notes, bulk actions, slide-over Create/Edit Profile drawer, and Proxy Manager.
- **100% Dynamic White-Label Rebranding:** Change app name, logo, accent/theme colors, data folder, version, and manifest URL directly via [`brand/brand.json`](brand/brand.json) or the in-app **White-Label** editor — no code changes required.
- **Isolated Per-Profile Storage:** Each profile runs with its own `--user-data-dir` inside `%LOCALAPPDATA%\<dataFolderName>\profiles\<id>\`.
- **Fingerprint-Chromium Integration:** Launches prebuilt `adryfish/fingerprint-chromium` with deterministic `--fingerprint` seed, platform, brand, CPU cores, timezone, language, proxy, and optional CDP port.

## Instant White-Label Rebranding
Edit `brand/brand.json` (and optionally replace `brand/logo.svg`):
```json
{
  "appName": "YourBrand",
  "shortName": "YB",
  "tagline": "Isolated Browser Manager",
  "dataFolderName": "YourBrand",
  "accentColor": "#8b5cf6",
  "accentHover": "#7c3aed",
  "manifestUrl": "https://your-server.com/manifest.json"
}
```
Restart the app (or click **Save & Apply** in the **White-Label** tab).

## Project Structure
```text
AntiDetect/
├── brand/
│   ├── brand.json               # Single-file white-label config
│   └── logo.svg                 # Replaceable brand logo
├── src/AntiDetect.App/
│   ├── Models/                  # BrandConfig, BrowserProfile, ProxyConfig, AppSettings
│   ├── Services/                # BrandService, StorageService, BrowserLauncher
│   ├── wwwroot/                 # Dynamic Dolphin Anty-style HTML/CSS/JS UI
│   ├── MainForm.cs              # WebView2 host + C# JS bridge
│   └── Program.cs
└── PLAN.md                      # 4-phase roadmap & 3-layer auto-update design
```

## Build & Run (Dev PC)
Using portable .NET 8 SDK installed on `G:\dotnet`:
```powershell
$env:NUGET_PACKAGES = "G:\nuget-packages"
G:\dotnet\dotnet.exe build src/AntiDetect.App/AntiDetect.App.csproj
G:\dotnet\dotnet.exe run --project src/AntiDetect.App/AntiDetect.App.csproj
```

## Roadmap
- **Phase 1 (Done):** C# .NET 8 + WebView2 shell, dynamic white-label system, Dolphin Anty-style UI, profile/proxy CRUD, isolated Fingerprint-Chromium launcher.
- **Phase 2:** Enterprise Policy lockdown (`DeveloperToolsAvailability: 2`, extension blocklist) and CDP injection (`rules.json` + `inject.js`).
- **Phase 3:** 3-layer online auto-updater via `manifest.json` (silent rules update, in-app app/engine download + SHA256 verification + auto-restart).
- **Phase 4:** Single double-click branded Windows `Setup.exe` installer (~15–25 MB) + release hosting.
