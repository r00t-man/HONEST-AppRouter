# Сборка EXE-установщика HONEST AppRouter (Inno Setup 6).
#
#   powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
#
# Версия берётся из метаданных опубликованного EXE (Major.Minor.Patch + канал).
# Результат: dist\windows-release\HONEST-AppRouter-Setup-v<версия>-x64.exe
[CmdletBinding()]
param(
    [string]$RepositoryRoot,
    [string]$Channel = 'alpha'
)

$ErrorActionPreference = 'Stop'
if (-not $RepositoryRoot) { $RepositoryRoot = Split-Path -Parent $PSScriptRoot }

$iss = Join-Path $RepositoryRoot 'installer\honest-approuter.iss'
$sourceExe = Join-Path $RepositoryRoot 'dist\windows-release\app\Honest.AppRouter.exe'
$outputDir = Join-Path $RepositoryRoot 'dist\windows-release'

if (-not (Test-Path $iss)) { throw "Installer script not found: $iss" }
if (-not (Test-Path $sourceExe)) { throw "Application not published: $sourceExe (run build-windows.ps1 first)" }

# --- Inno Setup ---
$isccCandidates = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw 'Inno Setup 6 not found. Install from https://jrsoftware.org/isdl.php (or run with /CURRENTUSER).'
}

# --- Версия ---
$fileVersion = (Get-Item $sourceExe).VersionInfo.FileVersion  # например 0.2.0.0
$parts = $fileVersion.Split('.')
$semver = ($parts[0..2] -join '.')
$appVersion = if ($Channel) { "$semver-$Channel" } else { $semver }

Write-Host "Inno Setup : $iscc"
Write-Host "Версия     : $appVersion (из $fileVersion)"

# --- Ресурсы оформления ---
$assets = Join-Path $RepositoryRoot 'installer\assets'
$required = @('wizard-large.bmp', 'wizard-small.bmp', 'setup.ico', 'EULA.txt', 'README-SETUP.txt')
$missing = $required | Where-Object { -not (Test-Path (Join-Path $assets $_)) }
if ($missing) {
    Write-Host 'Ресурсы оформления отсутствуют — генерирую...'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $assets 'generate-assets.ps1') -RepositoryRoot $RepositoryRoot
}

New-Item -ItemType Directory -Force -Path $outputDir | Out-Null

# --- Компиляция ---
$arguments = @("/DAppVersion=$appVersion", "/DAppVersionNumeric=$fileVersion", "/O$outputDir", $iss)
Write-Host "ISCC $($arguments -join ' ')"
& $iscc @arguments
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

$setup = Join-Path $outputDir "HONEST-AppRouter-Setup-v$appVersion-x64.exe"
if (-not (Test-Path $setup)) { throw "Setup not produced: $setup" }

$info = Get-Item $setup
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLower()
Write-Host ''
Write-Host '=== Готово ==='
Write-Host ("   файл   : {0}" -f $info.FullName)
Write-Host ("   размер : {0:N1} МБ ({1} байт)" -f ($info.Length / 1MB), $info.Length)
Write-Host ("   SHA-256: {0}" -f $hash)
Write-Host ("   версия : {0}" -f $appVersion)
