<#
  White-Label Self-Contained Installer Build Script
  Reads brand/brand.json dynamically, publishes self-contained win-x64 app (NO .NET required on client PC!),
  builds single Setup.exe via Inno Setup, and generates app-<version>.zip + SHA256 for online auto-updates.
#>
$ErrorActionPreference = "Stop"

$RepoRoot   = Split-Path -Parent $PSScriptRoot
$BrandPath  = Join-Path $RepoRoot "brand\brand.json"
$CsprojPath = Join-Path $RepoRoot "src\AntiDetect.App\AntiDetect.App.csproj"
$IssPath    = Join-Path $PSScriptRoot "AntiDetect.iss"

$BuildRoot  = "G:\ProfileVault-Build"
$PublishDir = "$BuildRoot\publish"
$OutDir     = "$BuildRoot\installer"

$DotnetExe  = if (Test-Path "G:\dotnet\dotnet.exe") { "G:\dotnet\dotnet.exe" } else { "dotnet" }
$IsccExe    = @(
    "G:\InnoSetup6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $IsccExe) {
    throw "Inno Setup (ISCC.exe) not found. Install Inno Setup 6 first."
}

$brand = Get-Content $BrandPath -Raw | ConvertFrom-Json
$appName        = $brand.appName
$appVersion     = $brand.appVersion
$dataFolderName = $brand.dataFolderName
$appUrl         = if ($brand.websiteUrl) { $brand.websiteUrl } else { "https://antidetect.previewforge.online" }

Write-Host "=== Building $appName v$appVersion (self-contained win-x64) ==="
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:NUGET_PACKAGES = "G:\nuget-packages"
$env:DOTNET_ROOT = "G:\dotnet"

if (Test-Path $PublishDir) { Remove-Item -Recurse -Force $PublishDir }
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

& $DotnetExe publish $CsprojPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $PublishDir `
    -p:PublishSingleFile=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed!"
}

# Remove PDB/XML bloat if any
Get-ChildItem $PublishDir -Include "*.pdb","*.xml" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "=== Compiling Installer with Inno Setup ==="
& $IsccExe `
    "/DAppName=$appName" `
    "/DAppVersion=$appVersion" `
    "/DDataFolderName=$dataFolderName" `
    "/DAppURL=$appUrl" `
    "/DPublishDir=$PublishDir" `
    "/DOutputDir=$OutDir" `
    $IssPath

if ($LASTEXITCODE -ne 0) {
    throw "ISCC installer build failed!"
}

$setupFile = Join-Path $OutDir "$dataFolderName-Setup-v$appVersion.exe"
$setupSize = [math]::Round((Get-Item $setupFile).Length / 1MB, 1)

# Also create app-<version>.zip for Layer 2 online auto-updater
$appZip = Join-Path $OutDir "app-$appVersion.zip"
if (Test-Path $appZip) { Remove-Item -Force $appZip }
Write-Host "=== Creating Auto-Update Archive: $appZip ==="
Compress-Archive -Path "$PublishDir\*" -DestinationPath $appZip -CompressionLevel Optimal
$appZipSize = [math]::Round((Get-Item $appZip).Length / 1MB, 1)
$appSha256  = (Get-FileHash -Path $appZip -Algorithm SHA256).Hash

Write-Host ""
Write-Host "=============================================="
Write-Host "INSTALLER READY : $setupFile ($setupSize MB)"
Write-Host "UPDATE ZIP      : $appZip ($appZipSize MB)"
Write-Host "UPDATE SHA256   : $appSha256"
Write-Host "=============================================="
