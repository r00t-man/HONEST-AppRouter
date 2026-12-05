# Проверка собранного установщика (пост-сборка и после публикации).

#   powershell -ExecutionPolicy Bypass -File scripts\verify-installer.ps1
#
# Проверяет: наличие артефактов, контрольные суммы, состав содержимого,
# отсутствие пользовательских секретов и подписи сторонних компонентов.
[CmdletBinding()]
param(
    [string]$RepositoryRoot,
    [string]$AppVersion = '0.2.0-alpha'
)

$ErrorActionPreference = 'Stop'
if (-not $RepositoryRoot) { $RepositoryRoot = Split-Path -Parent $PSScriptRoot }

$releaseDir = Join-Path $RepositoryRoot 'dist\windows-release'
$appDir = Join-Path $releaseDir 'app'
$setup = Join-Path $releaseDir "HONEST-AppRouter-Setup-v$AppVersion-x64.exe"
$zip = Join-Path $releaseDir "HONEST-AppRouter-Portable-v$AppVersion-x64.zip"
$sums = Join-Path $releaseDir 'SHA256SUMS.txt'

$problems = New-Object System.Collections.Generic.List[string]
$checks = 0

function Check {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    $script:checks++
    if ($Condition) { Write-Host ("[PASS] {0} {1}" -f $Name, $Detail) }
    else { Write-Host ("[FAIL] {0} {1}" -f $Name, $Detail); $script:problems.Add($Name) }
}

Write-Host '=== Артефакты ==='
Check 'setup.exe существует' (Test-Path $setup)
Check 'portable.zip существует' (Test-Path $zip)
Check 'SHA256SUMS.txt существует' (Test-Path $sums)
Check 'RELEASE-NOTES.md существует' (Test-Path (Join-Path $releaseDir 'RELEASE-NOTES.md'))
Check 'THIRD-PARTY-NOTICES.md существует' (Test-Path (Join-Path $releaseDir 'THIRD-PARTY-NOTICES.md'))

Write-Host ''
Write-Host '=== Контрольные суммы ==='
if ((Test-Path $sums) -and (Test-Path $setup)) {
    foreach ($line in Get-Content $sums) {
        if (-not $line.Trim()) { continue }
        $parts = $line -split '\s+', 2
        $expected = $parts[0]
        $file = Join-Path $releaseDir $parts[1].Trim()
        if (Test-Path $file) {
            $actual = (Get-FileHash $file -Algorithm SHA256).Hash.ToLower()
            Check ("SHA-256 " + (Split-Path $file -Leaf)) ($actual -eq $expected)
        }
        else { Check ("файл из SHA256SUMS: " + $parts[1]) $false }
    }
}

Write-Host ''
Write-Host '=== Состав приложения ==='
$exe = Join-Path $appDir 'Honest.AppRouter.exe'
Check 'приложение опубликовано' (Test-Path $exe)
if (Test-Path $exe) {
    $info = (Get-Item $exe).VersionInfo
    Check 'версия приложения 0.2.0' ($info.FileVersion -like '0.2.0.*') $info.FileVersion
}
Check 'Xray-core включён' (Test-Path (Join-Path $appDir 'xray\xray.exe'))
Check 'geoip/geosite включены' ((Test-Path (Join-Path $appDir 'xray\geoip.dat')) -and (Test-Path (Join-Path $appDir 'xray\geosite.dat')))
Check 'ProxyBridge CLI включён' (Test-Path (Join-Path $appDir 'proxybridge\ProxyBridge_CLI.exe'))
Check 'ProxyBridgeCore включён' (Test-Path (Join-Path $appDir 'proxybridge\ProxyBridgeCore.dll'))
Check 'WinDivert.dll включён' (Test-Path (Join-Path $appDir 'proxybridge\WinDivert.dll'))
Check 'WinDivert64.sys включён' (Test-Path (Join-Path $appDir 'proxybridge\WinDivert64.sys'))
Check 'runtime .NET включён (self-contained)' (Test-Path (Join-Path $appDir 'coreclr.dll'))

Write-Host ''
Write-Host '=== Отсутствие пользовательских данных ==='
$forbidden = @('approuter.json', 'state.json', 'approuter.log', '.pbprofile')
foreach ($pattern in $forbidden) {
    $found = Get-ChildItem $appDir -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue
    Check ("нет файла " + $pattern) (-not $found)
}
$secretHits = Get-ChildItem $appDir -Recurse -File -Include *.json,*.txt,*.log -ErrorAction SilentlyContinue |
    Select-String -Pattern 'vless://[0-9a-f]{8}-' -List -ErrorAction SilentlyContinue
Check 'нет VLESS-ссылок с UUID' (-not $secretHits)

Write-Host ''
Write-Host '=== Подписи сторонних компонентов ==='
foreach ($file in @('proxybridge\ProxyBridge_CLI.exe', 'proxybridge\WinDivert64.sys', 'xray\xray.exe', 'Honest.AppRouter.exe')) {
    $path = Join-Path $appDir $file
    if (Test-Path $path) {
        $sig = Get-AuthenticodeSignature $path
        Write-Host ("   {0}: {1}" -f $file, $sig.Status)
    }
}
$mainSig = Get-AuthenticodeSignature $setup
Write-Host ("   setup.exe: {0}" -f $mainSig.Status)

Write-Host ''
if ($problems.Count -eq 0) {
    Write-Host ("ИТОГ: успешно, проверок: {0}, проблем нет" -f $checks)
    exit 0
}
else {
    Write-Host ("ИТОГ: проблем {0} из {1} проверок:" -f $problems.Count, $checks)
    $problems | ForEach-Object { Write-Host ("  - " + $_) }
    exit 1
}
