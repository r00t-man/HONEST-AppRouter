# Сборка Windows-приложения (self-contained) и артефактов релиза.
#
#   powershell -ExecutionPolicy Bypass -File scripts\build-windows.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\build-windows.ps1 -SkipTests
#
# Результат:
#   dist\windows-release\app\            — self-contained сборка приложения
#   dist\windows-release\*.exe|*.zip     — установщик и portable-архив
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { throw 'dotnet SDK not found' }

$publishDir = Join-Path $repositoryRoot 'dist\windows-release\app'
$project = Join-Path $repositoryRoot 'src\Honest.AppRouter.UI\Honest.AppRouter.UI.csproj'

Write-Host '=== 1. Тесты ==='
if (-not $SkipTests) {
    & $dotnet run --project (Join-Path $repositoryRoot 'tests\UnitTests\Honest.AppRouter.Tests.csproj') -c $Configuration -- all
    if ($LASTEXITCODE -ne 0) { throw "Tests failed (exit $LASTEXITCODE)" }
}

Write-Host '=== 2. Публикация self-contained win-x64 ==='
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
& $dotnet publish $project -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:DebugType=none -o $publishDir -v minimal --nologo
if ($LASTEXITCODE -ne 0) { throw "Publish failed (exit $LASTEXITCODE)" }

Write-Host '=== 3. Копия ProxyBridge + WinDivert в приложение ==='
$proxyBridgeSource = Join-Path $repositoryRoot 'vendor\proxybridge'
$installedProxyBridge = Join-Path $env:ProgramFiles 'ProxyBridge'
$target = Join-Path $publishDir 'proxybridge'
New-Item -ItemType Directory -Force -Path $target | Out-Null

$proxyFiles = @('ProxyBridge_CLI.exe', 'ProxyBridgeCore.dll', 'WinDivert.dll', 'WinDivert64.sys')
$source = if (Test-Path $installedProxyBridge) { $installedProxyBridge } else { $null }

if ($source) {
    foreach ($file in $proxyFiles) {
        $from = Join-Path $source $file
        if (Test-Path $from) { Copy-Item $from (Join-Path $target $file) -Force }
    }
    Write-Host "   источник: $source"
}
else {
    Write-Warning "ProxyBridge не найден в $installedProxyBridge — компонент будет отсутствовать в установщике"
}

$missing = $proxyFiles | Where-Object { -not (Test-Path (Join-Path $target $_)) }
if ($missing) { Write-Warning ("Отсутствуют файлы ProxyBridge: " + ($missing -join ', ')) }

Write-Host '=== 4. Проверка сборки ==='
$exe = Join-Path $publishDir 'Honest.AppRouter.exe'
if (-not (Test-Path $exe)) { throw "EXE not found: $exe" }
$versionInfo = (Get-Item $exe).VersionInfo
Write-Host "   EXE: $exe"
Write-Host "   версия: $($versionInfo.FileVersion) (product $($versionInfo.ProductVersion))"
$total = (Get-ChildItem $publishDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("   объём: {0:N1} МБ" -f ($total / 1MB))

if (-not $SkipInstaller) {
    Write-Host '=== 5. Установщик ==='
    & (Join-Path $PSScriptRoot 'build-installer.ps1') -RepositoryRoot $repositoryRoot
}
