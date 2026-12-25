# AntiDetect Branded Browser — Project Plan & Architecture

## Goal
Build a lightweight, branded, Windows desktop antidetect browser manager/launcher (Dolphin Anty-style) **without recompiling Chromium**, suitable for keeping client accounts completely isolated, locked down, and remotely updatable.

## Machine Constraints (Dev PC)
- CPU: Intel Core i3-1115G4 (2 cores / 4 threads)
- RAM: 20 GB (~7.6 GB free)
- Disk: `C:` ~5 GB free, `D:` ~6.5 GB free, `E:` ~44 GB free, `G:` ~85 GB free
- **Rule:** Never compile Chromium locally. Keep extracted `Fingerprint-Chromium` engine binaries and heavy temp/build artifacts on `G:\` (e.g. `G:\FingerprintChromium`), while source code lives in `D:\Git Work\Web\AntiDetect`.

## Core Stack (No Chromium Recompile)
1. **Browser Engine:** Prebuilt `adryfish/fingerprint-chromium` (Chrome 148 Windows portable `ZIP`, extracted to `G:\FingerprintChromium`).
2. **Launcher / Manager App:** Lightweight desktop app (Electron/Tauri or C#/WinForms — choose lightest/fastest for Windows smart installer ~15–25 MB).
3. **Locking & Control:** Chromium **Enterprise Policies**
   - `DeveloperToolsAvailability: 2` (fully disable F12 / Inspect / DevTools so users cannot re-enable hidden UI).
   - `ExtensionInstallBlocklist: ["*"]` (block all unauthorized extensions).
   - `ExtensionInstallForcelist` / `ExtensionInstallAllowlist` (lock required extensions if any).
   - `URLBlocklist` (optional: block `chrome://extensions`, settings pages if needed).
4. **DOM / UI Manipulation & Custom Overlays (No Extension Required):**
   - **CDP Injection (`--remote-debugging-port`)** using `Page.addScriptToEvaluateOnNewDocument` + `MutationObserver` + Shadow DOM.
   - Supports hiding/locking specific UI controls (e.g. model selectors), injecting custom branding/banners/credits/logs overlays, and blocking disallowed API requests via `Fetch.enable`.
5. **Per-Profile Isolation:**
   - Separate `--user-data-dir` per profile inside `%LOCALAPPDATA%\<Brand>\profiles\<id>\`
   - Separate proxy (`--proxy-server=...`), fingerprint seed, timezone, language, and country metadata.

## 3-Layer Smart Online Auto-Update Architecture
Users install a single small `.exe` (**~15–25 MB**). On first launch it downloads the engine once; after that, **no re-installation is ever required**.

```text
%LOCALAPPDATA%\<Brand>\
├── app\          <-- Layer 2: Launcher app (app.zip, ~15–25 MB)
├── engine\       <-- Layer 1: Fingerprint-Chromium (engine.zip, ~150–180 MB; rare updates)
├── profiles\     <-- User sessions/cookies/data (NEVER overwritten on update)
├── rules\        <-- Layer 3: rules.json + inject.js (~50 KB; instant updates)
└── temp\         <-- Download + SHA256 verification before atomic swap
```

### Remote `manifest.json`
Hosted on your own server or free CDN (**GitHub Releases** / **Cloudflare R2**):
```json
{
  "appVersion": "1.0.0",
  "appUrl": "https://.../app-1.0.0.zip",
  "appSha256": "...",
  "engineVersion": "148.0.7778.215",
  "engineUrl": "https://.../engine-148.zip",
  "engineSha256": "...",
  "rulesVersion": "1",
  "rulesUrl": "https://.../rules-1.zip"
}
```

### Update Flow
- **First Launch:** If `engine/` is missing, show setup progress screen → download `engine.zip` → verify SHA256 → extract → ready.
- **Every Launch:** Check `manifest.json`:
  - `rulesVersion` changed → download & apply silently in ~1 second.
  - `appVersion` or `engineVersion` changed → show **"Update Available — [Update Now]"** → download to `temp/` → verify SHA256 → close running app → updater helper swaps files (preserving `profiles/`) → auto-restart app.

## Platform Scope
- **Supported:** Desktop (Windows first; macOS/Linux later).
- **Not supported with same engine/locking:** Mobile (Android/iOS).

## Phases
- **Phase 1:** Scaffold `D:\Git Work\Web\AntiDetect` project, wire up launching local `G:\FingerprintChromium` with isolated `--user-data-dir`, fingerprint flags, and proxy support.
- **Phase 2:** Add Enterprise Policy lockdown (`DeveloperToolsAvailability: 2`, extension blocklist) and CDP injection (`rules.json` + `inject.js` with Shadow DOM overlay & element hiding).
- **Phase 3:** Build `manifest.json` 3-layer auto-updater (first-run engine downloader + SHA256 verification + app update helper with auto-restart).
- **Phase 4:** Package lightweight branded Windows installer (`Setup.exe`, ~15–25 MB) and host `manifest.json` + release artifacts on server / GitHub Releases / Cloudflare R2.
