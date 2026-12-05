<#
.SYNOPSIS
    Сквозное испытание Per-App Routing: Xray + ProxyBridge + тестовые приложения.

.DESCRIPTION
    1. Поднимает Xray с реальными профилями (порты 10801+).
    2. Проверяет каждый SOCKS5 прямым HTTPS-запросом через прокси (реальный внешний IP).
    3. Снимает базовую линию: тестовые приложения без ProxyBridge (все должны видеть свой IP).
    4. Запускает ProxyBridge_CLI с .pbprofile (UAC) и повторяет запуск приложений.
    5. Останавливает всё, чистит временные файлы.

    Правила затрагивают ТОЛЬКО процессы TestApp-A..E, поэтому остальной трафик
    (включая рабочие приложения) не перехватывается.
#>
param(
    [string]$WorkDir = "",
    [switch]$SkipBaseline
)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
if (-not $WorkDir) { $WorkDir = Join-Path $root 'reports\phase-09\work' }

$config = Join-Path $WorkDir 'xray-test.json'
$pbprofile = Join-Path $WorkDir 'routing-test.pbprofile'
$xray = Join-Path $root 'vendor\xray\xray.exe'
$appDir = Join-Path $root 'tests\TestApps\bin'
$elevated = Join-Path $PSScriptRoot 'routing-test-elevated.ps1'

$resultLog = Join-Path $WorkDir 'routing-results.log'
$pbLog = Join-Path $WorkDir 'proxybridge-cli.log'
$stopFlag = Join-Path $WorkDir 'stop.flag'
$readyFlag = Join-Path $WorkDir 'ready.flag'

foreach ($f in @($resultLog, $pbLog, $stopFlag, $readyFlag)) {
    Remove-Item $f -Force -ErrorAction SilentlyContinue
}

function Log($text) {
    $line = "{0} {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
    $line | Out-File -FilePath $resultLog -Append -Encoding utf8
}

function Run-App([string]$name) {
    $exe = Join-Path $appDir "$name\$name.exe"
    if (-not (Test-Path $exe)) { return @{ App = $name; Result = 'NOT FOUND' } }

    $output = & $exe $name "https://api.ipify.org" 2>&1
    $parsed = @{ App = $name }
    foreach ($line in $output) {
        if ($line -match '^IP=(.+)$') { $parsed.Ip = $Matches[1] }
        if ($line -match '^CC=(.*)$') { $parsed.Cc = $Matches[1] }
        if ($line -match '^COUNTRY=(.+)$') { $parsed.Country = $Matches[1] }
        if ($line -match '^MS=(.+)$') { $parsed.Ms = $Matches[1] }
        if ($line -match '^RESULT=(.+)$') { $parsed.Result = $Matches[1] }
        if ($line -match '^ERROR=(.+)$') { $parsed.Error = $Matches[1] }
    }
    return $parsed
}

# ---------- 1. Xray ----------
Log "=== старт Xray с реальными профилями ==="
Get-Process xray -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "*honest-approuter*" } | Stop-Process -Force
Start-Sleep -Milliseconds 400

$xrayProcess = Start-Process -FilePath $xray -ArgumentList @('run', '-c', $config) -PassThru -WindowStyle Hidden
Log "xray pid=$($xrayProcess.Id)"

$ready = $false
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 250
    $open = @(10801..10806 | Where-Object { (Test-NetConnection -ComputerName 127.0.0.1 -Port $_ -InformationLevel Quiet -WarningAction SilentlyContinue) })
    if ($open.Count -ge 6) { $ready = $true; break }
    if ($xrayProcess.HasExited) { Log "xray завершился, код=$($xrayProcess.ExitCode)"; break }
}

if (-not $ready) {
    Log "ВНИМАНИЕ: не все порты открылись"
}

# ---------- 2. Проверка каждого SOCKS5 ----------
Log ""
Log "=== внешний IP через каждый локальный SOCKS5 ==="
$socksMap = @{ 10801 = 'Глобальный'; 10802 = 'Эстония'; 10803 = 'Нидерланды'; 10804 = 'Каскад'; 10805 = 'Швеция'; 10806 = 'Финляндия' }

foreach ($port in 10801..10806) {
    $body = $null
    try {
        $body = & curl.exe -s --max-time 20 --socks5-hostname "127.0.0.1:$port" "http://ip-api.com/json/?fields=status,query,countryCode" 2>$null
    } catch { }

    if ($body -match '"query":"([^"]+)"') {
        $ip = $Matches[1]
        $cc = if ($body -match '"countryCode":"([^"]+)"') { $Matches[1] } else { '?' }
        Log ("  :{0,-6} {1,-12} {2,-3} {3}" -f $port, $ip, $cc, $socksMap[$port])
    }
    else {
        $text = (($body | Out-String) -replace '\s+', ' ').Trim()
        if ($text.Length -gt 70) { $text = $text.Substring(0, 70) }
        Log ("  :{0,-6} НЕТ ОТВЕТА ({1})" -f $port, $text)
    }
}

# ---------- 3. Базовая линия ----------
$apps = @('TestApp-A', 'TestApp-B', 'TestApp-C', 'TestApp-D', 'TestApp-E')

if (-not $SkipBaseline) {
    Log ""
    Log "=== базовая линия: приложения БЕЗ ProxyBridge ==="
    foreach ($app in $apps) {
        $r = Run-App $app
        Log ("  {0}: IP={1} CC={2} RESULT={3}" -f $app, $r.Ip, $r.Cc, $r.Result)
    }
}

# ---------- 4. ProxyBridge ----------
Log ""
Log "=== запуск ProxyBridge_CLI с повышением прав ==="
$elevatedProcess = Start-Process -FilePath 'powershell.exe' `
    -ArgumentList @('-ExecutionPolicy', 'Bypass', '-File', $elevated, '-Profile', $pbprofile, '-LogPath', $pbLog, '-StopFlag', $stopFlag, '-ReadyFlag', $readyFlag) `
    -Verb RunAs -PassThru

for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 500
    if (Test-Path $readyFlag) { break }
}
Start-Sleep -Seconds 3

Log "лог CLI:"
if (Test-Path "$pbLog.stdout") {
    Get-Content "$pbLog.stdout" -Tail 15 | ForEach-Object { Log ("    " + $_) }
}
if (Test-Path "$pbLog.stderr") {
    Get-Content "$pbLog.stderr" -Tail 10 | ForEach-Object { Log ("    ERR " + $_) }
}

# ---------- 5. Приложения через ProxyBridge ----------
Log ""
Log "=== приложения С включённым ProxyBridge ==="
foreach ($app in $apps) {
    $r = Run-App $app
    Log ("  {0}: IP={1} CC={2} MS={3} RESULT={4} {5}" -f $app, $r.Ip, $r.Cc, $r.Ms, $r.Result, $r.Error)
}

# ---------- 6. Остановка ----------
Log ""
Log "=== остановка ==="
'stop' | Out-File -FilePath $stopFlag -Encoding utf8
Start-Sleep -Seconds 3
if (-not $xrayProcess.HasExited) {
    Stop-Process -Id $xrayProcess.Id -Force
    Log "xray остановлен"
}
Start-Sleep -Seconds 1

$remaining = Get-Process xray, ProxyBridge_CLI -ErrorAction SilentlyContinue
if ($remaining) {
    Log ("остались процессы: " + (($remaining | ForEach-Object { $_.ProcessName + ':' + $_.Id }) -join ', '))
} else {
    Log "процессы не остались"
}

Log ""
Log "готово: $resultLog"
