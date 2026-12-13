# PowerShell Script for OneSPrometheusExporter Build, Test & Distribution
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::InputEncoding = [System.Text.Encoding]::UTF8
chcp 65001 | Out-Null
$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$publishDir = Join-Path $root "publish"
$publishServiceDir = Join-Path $publishDir "Service"
$publishGuiDir = Join-Path $publishDir "Gui"

Write-Host ""
Write-Host "  OneSPrometheusExporter Build Script" -ForegroundColor Cyan
Write-Host "  ===================================" -ForegroundColor Cyan
Write-Host ""

# --- [1/5] Cleanup ---
Write-Host "[1/5] Stopping running processes and cleaning publish directories..." -ForegroundColor Yellow

Get-Process | Where-Object Name -Match "OneSPrometheusExporter" | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

# Ensure publish directories exist
[System.IO.Directory]::CreateDirectory($publishServiceDir) | Out-Null
[System.IO.Directory]::CreateDirectory($publishGuiDir) | Out-Null
Write-Host "       OK" -ForegroundColor Green

# --- [2/5] Build Solution ---
Write-Host "[2/5] Building solution (Release)..." -ForegroundColor Yellow
$slnPath = Join-Path $root "OneSPrometheusExporter.slnx"
& dotnet build $slnPath -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host "[FATAL] Build failed with exit code $LASTEXITCODE." -ForegroundColor Red
    exit $LASTEXITCODE
}
Write-Host "       OK" -ForegroundColor Green

# --- [3/5] Unit Tests ---
Write-Host "[3/5] Running unit tests..." -ForegroundColor Yellow
$testProject = Join-Path $root "tests\OneSPrometheusExporter.Tests\OneSPrometheusExporter.Tests.csproj"
& dotnet test $testProject -c Release --no-build --nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host "[WARN] Unit tests encountered warnings or failures." -ForegroundColor Yellow
} else {
    Write-Host "       OK" -ForegroundColor Green
}

# --- [4/5] Publish Service & GUI Packages ---
Write-Host "[4/5] Publishing Service and GUI (win-x64 SingleFile via local staging)..." -ForegroundColor Yellow

$localStaging = "$env:LOCALAPPDATA\Temp\OneSPromBuild"
$localStagingService = Join-Path $localStaging "Service"
$localStagingGui = Join-Path $localStaging "Gui"

if ([System.IO.Directory]::Exists($localStagingService)) { [System.IO.Directory]::Delete($localStagingService, $true) }
if ([System.IO.Directory]::Exists($localStagingGui)) { [System.IO.Directory]::Delete($localStagingGui, $true) }
[System.IO.Directory]::CreateDirectory($localStagingService) | Out-Null
[System.IO.Directory]::CreateDirectory($localStagingGui) | Out-Null

$serviceProject = Join-Path $root "src\OneSPrometheusExporter.Service\OneSPrometheusExporter.Service.csproj"
$guiProject = Join-Path $root "src\OneSPrometheusExporter.Gui\OneSPrometheusExporter.Gui.csproj"

# Publish Service to local staging
& dotnet publish $serviceProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $localStagingService --nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host "[FATAL] Service Publish failed with exit code $LASTEXITCODE." -ForegroundColor Red
    exit $LASTEXITCODE
}

# Publish GUI to local staging
& dotnet publish $guiProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $localStagingGui --nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host "[FATAL] GUI Publish failed with exit code $LASTEXITCODE." -ForegroundColor Red
    exit $LASTEXITCODE
}

# Copy single-file binaries to publish
[System.IO.File]::Copy((Join-Path $localStagingService "OneSPrometheusExporter.Service.exe"), (Join-Path $publishServiceDir "OneSPrometheusExporter.Service.exe"), $true)
[System.IO.File]::Copy((Join-Path $localStagingGui "OneSPrometheusExporter.Gui.exe"), (Join-Path $publishGuiDir "OneSPrometheusExporter.Gui.exe"), $true)

Write-Host "       OK" -ForegroundColor Green

# --- [5/5] Finalizing Distribution Packages ---
Write-Host "[5/5] Packaging cleanly (removing PDBs, organizing scripts)..." -ForegroundColor Yellow

$scriptsDir = Join-Path $root "scripts"

Start-Sleep -Seconds 1
try {
    foreach ($dir in @($publishServiceDir, $publishGuiDir)) {
        if ([System.IO.Directory]::Exists($dir)) {
            foreach ($pattern in @("*.pdb", "*.endpoints.json", "appsettings.Development.json", "web.config")) {
                try {
                    [System.IO.Directory]::GetFiles($dir, $pattern) | ForEach-Object {
                        try { [System.IO.File]::Delete($_) } catch { }
                    }
                } catch { }
            }
        }
    }
} catch { }

# Helper for robust file copy on virtual drives
function Safe-Copy($src, $dstDir, $overwrite = $true) {
    $dst = Join-Path $dstDir ([System.IO.Path]::GetFileName($src))
    if ($overwrite -or -not (Test-Path $dst)) {
        [System.IO.File]::Copy($src, $dst, $true)
    }
}

# Service Package: scripts, config, icons, docs
Safe-Copy (Join-Path $scriptsDir "INSTALL_SERVICE.ps1") $publishServiceDir
Safe-Copy (Join-Path $scriptsDir "UNINSTALL_SERVICE.ps1") $publishServiceDir
Safe-Copy (Join-Path $scriptsDir "UPDATE_SERVICE.ps1") $publishServiceDir
Safe-Copy (Join-Path $root "icon.ico") $publishServiceDir
Safe-Copy (Join-Path $root "icon.png") $publishServiceDir
Safe-Copy (Join-Path $root "appsettings.json") $publishServiceDir $false
Safe-Copy (Join-Path $root "README.md") $publishServiceDir
Safe-Copy (Join-Path $root "DEPLOYMENT.md") $publishServiceDir

# GUI Package: ONLY exe, config, icons (NO service scripts!)
Safe-Copy (Join-Path $root "icon.ico") $publishGuiDir
Safe-Copy (Join-Path $root "icon.png") $publishGuiDir
Safe-Copy (Join-Path $root "appsettings.json") $publishGuiDir $false

Write-Host ""
Write-Host "  BUILD AND DISTRIBUTION COMPLETE!" -ForegroundColor Green
Write-Host "  ================================" -ForegroundColor Green
Write-Host "  - Service Package: .\publish\Service" -ForegroundColor Cyan
Write-Host "  - GUI App Package: .\publish\Gui" -ForegroundColor Cyan
Write-Host ""
