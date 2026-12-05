<#
.SYNOPSIS
    Сборка и публикация HONEST AppRouter.

.DESCRIPTION
    Восстанавливает сторонние бинарники (Xray-core), собирает решение, запускает тесты
    и публикует портативную сборку в dist\HONEST-AppRouter.

.PARAMETER Configuration
    Debug или Release.

.PARAMETER RestoreVendor
    Скачать Xray-core указанной версии с проверкой SHA-256, если его нет в vendor\xray.

.PARAMETER SelfContained
    Публиковать со встроенным рантаймом .NET (~180 МБ), чтобы не требовать установки .NET.

.PARAMETER SkipTests
    Не запускать тесты.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Configuration Release -RestoreVendor
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$RestoreVendor,
    [switch]$SelfContained,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'Honest.AppRouter.sln'
$uiProject = Join-Path $root 'src\Honest.AppRouter.UI\Honest.AppRouter.UI.csproj'
$testsProject = Join-Path $root 'tests\UnitTests\Honest.AppRouter.Tests.csproj'
$dist = Join-Path $root 'dist\HONEST-AppRouter'

# --- Xray-core: версия и контрольная сумма ---
$xrayVersion = '26.11.9'
$xraySha256 = '1262522266337b824f07beb8e1375786b437683b3890105469088f8e17e0a69d'
$xrayUrl = "https://github.com/XTLS/Xray-core/releases/download/v$xrayVersion/Xray-windows-64.zip"
$xrayDir = Join-Path $root 'vendor\xray'

function Write-Step($text) {
    Write-Host ''
    Write-Host ">> $text" -ForegroundColor Cyan
}

function Get-DotNetPath {
    $candidates = @(
        (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'),
        (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source),
        'C:\Program Files\dotnet\dotnet.exe'
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -Unique

    foreach ($candidate in $candidates) {
        $sdks = & $candidate --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and $sdks) {
            return $candidate
        }
    }

    throw 'Не найден dotnet с установленным SDK. Установите .NET SDK 8: https://dotnet.microsoft.com/download'
}

$dotnet = Get-DotNetPath
Write-Host "HONEST AppRouter - сборка" -ForegroundColor Magenta
Write-Host "  dotnet: $dotnet"
Write-Host "  конфигурация: $Configuration"

if ($RestoreVendor -and -not (Test-Path (Join-Path $xrayDir 'xray.exe'))) {
    Write-Step "Загрузка Xray-core $xrayVersion"
    New-Item -ItemType Directory -Force -Path $xrayDir | Out-Null
    $zip = Join-Path $env:TEMP 'Xray-windows-64.zip'
    curl.exe -L --fail --retry 3 --silent --show-error -o $zip $xrayUrl

    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $xraySha256) {
        throw "SHA-256 не совпал: ожидалось $xraySha256, получено $hash"
    }

    Expand-Archive -Path $zip -DestinationPath $xrayDir -Force
    Write-Host '  xray.exe распакован, SHA-256 совпал' -ForegroundColor Green
}

if (-not (Test-Path (Join-Path $xrayDir 'xray.exe'))) {
    Write-Warning 'vendor\xray\xray.exe отсутствует. Приложение запустится, но VPN-ядро будет недоступно. Запустите с -RestoreVendor.'
}

Write-Step 'Сборка решения'
& $dotnet build $solution -c $Configuration --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Сборка не удалась' }

if (-not $SkipTests) {
    Write-Step 'Тесты'
    & $dotnet run --project $testsProject -c $Configuration --no-build -- all
    if ($LASTEXITCODE -ne 0) { throw 'Тесты не пройдены - публикация остановлена' }
}

Write-Step 'Публикация в dist\HONEST-AppRouter'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

$selfContainedArg = if ($SelfContained) { 'true' } else { 'false' }
& $dotnet publish $uiProject -c $Configuration -r win-x64 --self-contained $selfContainedArg `
    -o $dist --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Публикация не удалась' }

Write-Step 'Проверка результата'
$exe = Join-Path $dist 'Honest.AppRouter.exe'
if (-not (Test-Path $exe)) { throw "EXE не найден: $exe" }

$xrayBundled = Test-Path (Join-Path $dist 'xray\xray.exe')
$sizeMb = [math]::Round(((Get-ChildItem $dist -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
$xrayText = if ($xrayBundled) { 'в комплекте' } else { 'ОТСУТСТВУЕТ' }

Write-Host ''
Write-Host 'Готово.' -ForegroundColor Green
Write-Host "  EXE:      $exe"
Write-Host "  Xray:     $xrayText"
Write-Host "  Размер:   $sizeMb МБ"
Write-Host "  Запуск:   cd `"$dist`"; .\Honest.AppRouter.exe"
