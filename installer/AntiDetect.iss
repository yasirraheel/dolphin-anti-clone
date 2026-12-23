; White-Label Inno Setup Installer Script
; Build using installer\build-installer.ps1 (reads brand\brand.json dynamically!)

#ifndef AppName
  #define AppName "AntiDetect"
#endif
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef DataFolderName
  #define DataFolderName "AntiDetect"
#endif
#ifndef AppURL
  #define AppURL "https://antidetect.previewforge.online"
#endif
#ifndef PublishDir
  #define PublishDir "G:\AntiDetect-Build\publish"
#endif
#ifndef OutputDir
  #define OutputDir "G:\AntiDetect-Build\installer"
#endif

[Setup]
AppId={{8E3C1F92-4A2B-4D7E-9B11-7C02F1A45E01}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}
DefaultDirName={localappdata}\{#DataFolderName}\app
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename={#DataFolderName}-Setup-v{#AppVersion}
SetupIconFile={#SourcePath}\..\brand\app.ico
UninstallDisplayIcon={app}\AntiDetect.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName={#AppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\AntiDetect.exe"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\AntiDetect.exe"; Tasks: desktopicon

[Registry]
; Official Chromium Enterprise Policies (zero "Chrome reset these settings" popup, permanent Google Search + HTTPS)
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium"; ValueType: dword; ValueName: "DefaultSearchProviderEnabled"; ValueData: "1"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium"; ValueType: string; ValueName: "DefaultSearchProviderName"; ValueData: "Google"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium"; ValueType: string; ValueName: "DefaultSearchProviderKeyword"; ValueData: "google.com"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium"; ValueType: string; ValueName: "DefaultSearchProviderSearchURL"; ValueData: "https://www.google.com/search?q={{searchTerms}"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium"; ValueType: string; ValueName: "DefaultSearchProviderSuggestURL"; ValueData: "https://www.google.com/complete/search?output=chrome&q={{searchTerms}"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium"; ValueType: dword; ValueName: "HttpsUpgradesEnabled"; ValueData: "1"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
; Block all unauthorized extensions & direct access to chrome://extensions
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium\ExtensionInstallBlocklist"; ValueType: string; ValueName: "1"; ValueData: "*"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium\URLBlocklist"; ValueType: string; ValueName: "1"; ValueData: "chrome://extensions"; Flags: uninsdeletevalue; Check: IsAdminInstallMode
Root: HKLM; Subkey: "SOFTWARE\Policies\Chromium\URLBlocklist"; ValueType: string; ValueName: "2"; ValueData: "chrome://extensions/*"; Flags: uninsdeletevalue; Check: IsAdminInstallMode

[Run]
Filename: "{app}\AntiDetect.exe"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
