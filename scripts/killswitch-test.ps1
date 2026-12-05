<#
.SYNOPSIS
    Испытание Kill Switch (fail-closed): защищённое приложение не должно уходить напрямую.

.DESCRIPTION
    Сценарий:
      D. Xray + ProxyBridge + Kill Switch  → приложение получает IP выбранной страны (loopback разрешён)
      E. Xray остановлен, KS активен       → приложение НЕ выходит напрямую (блокировка)
      F. ProxyBridge остановлен, KS активен→ приложение по-прежнему заблокировано
      G. KS снят                           → прямое соединение снова работает (правила удалены)
#>
param([string]$WorkDir = "")

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
if (-not $WorkDir) { $WorkDir = Join-Path $root 'reports\phase-09\work' }

$config = Join-Path $WorkDir 'xray-test.json'
$pbprofile = Join-Path $WorkDir 'routing-test.pbprofile'
$xray = Join-Path $root 'vendor\xray\xray.exe'
$appA = Join-Path $root 'tests\TestApps\bin\TestApp-A\TestApp-A.exe'
$dev = Join-Path $root 'tools\DevTools\bin\Debug\net8.0\honest-dev.exe'

$log = Join-Path $WorkDir 'killswitch-results.log'
$ksLog = Join-Path $WorkDir 'killswitch-elevated.log'
$pbLog = Join-Path $WorkDir 'killswitch-pb.log'
$ksStop = Join-Path $WorkDir 'ks-stop.flag'
$ksReady = Join-Path $WorkDir 'ks-ready.flag'
$pbStop = Join-Path $WorkDir 'pb-stop.flag'
$pbReady = Join-Path $WorkDir 'pb-ready.flag'

foreach ($f in @($log, $ksLog, $pbLog, $ksStop, $ksReady, $pbStop, $pbReady)) {
    Remove-Item $f -Force -ErrorAction SilentlyContinue
}

function Log($text) {
    $line = "{0} {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
    $line | Out-File -FilePath $log -Append -Encoding utf8
}

function Run-AppA {
    $output = & $appA "TestApp-A" "https://api.ipify.org" 2>&1
    $ip = ($output | Where-Object { $_ -match '^IP=' }) -replace '^IP=', ''
    $result = ($output | Where-Object { $_ -match '^RESULT=' }) -replace '^RESULT=', ''
    $errorText = ($output | Where-Object { $_ -match '^ERROR=' }) -replace '^ERROR=', ''
    return @{ Ip = $ip; Result = $result; Error = $errorText }
}

# ---------- A. Правила Kill Switch ----------
Log "=== A. включение Kill Switch для TestApp-A (UAC) ==="
$ksProcess = Start-Process -FilePath 'powershell.exe' -Verb RunAs -PassThru -ArgumentList @(
    '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'killswitch-test-elevated.ps1'),
    '-ExePath', $appA, '-RuleId', 'ph09test', '-LogPath', $ksLog, '-StopFlag', $ksStop, '-ReadyFlag', $ksReady)

for ($i = 0; $i -lt 60; $i++) { Start-Sleep -Milliseconds 500; if (Test-Path $ksReady) { break } }
Start-Sleep -Seconds 1
Get-Content $ksLog -ErrorAction SilentlyContinue | ForEach-Object { Log ("    " + $_) }

# ---------- B. Xray ----------
Log ""
Log "=== B. запуск Xray с реальными профилями ==="
$xrayProcess = Start-Process -FilePath $xray -ArgumentList @('run', '-c', $config) -PassThru -WindowStyle Hidden
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 300
    if (Test-NetConnection -ComputerName 127.0.0.1 -Port 10803 -InformationLevel Quiet -WarningAction SilentlyContinue) { break }
}
Log "  xray pid=$($xrayProcess.Id)"

# ---------- C. ProxyBridge ----------
Log ""
Log "=== C. запуск ProxyBridge (UAC) ==="
$pbProcess = Start-Process -FilePath 'powershell.exe' -Verb RunAs -PassThru -ArgumentList @(
    '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'routing-test-elevated.ps1'),
    '-Profile', $pbprofile, '-LogPath', $pbLog, '-StopFlag', $pbStop, '-ReadyFlag', $pbReady)

for ($i = 0; $i -lt 60; $i++) { Start-Sleep -Milliseconds 500; if (Test-Path $pbReady) { break } }
Start-Sleep -Seconds 4
Log "  ProxyBridge запущен"

# ---------- D. Всё включено ----------
Log ""
Log "=== D. Xray + ProxyBridge + Kill Switch ==="
$d = Run-AppA
Log ("  TestApp-A: IP={0} RESULT={1} {2}" -f $d.Ip, $d.Result, $d.Error)
$dOk = $d.Result -eq 'OK' -and $d.Ip -ne '77.239.200.71'

# ---------- E. Xray остановлен ----------
Log ""
Log "=== E. Xray остановлен, Kill Switch активен (ожидается блокировка, НЕ прямой выход) ==="
if (-not $xrayProcess.HasExited) { Stop-Process -Id $xrayProcess.Id -Force }
Start-Sleep -Seconds 2
$e = Run-AppA
Log ("  TestApp-A: IP={0} RESULT={1} {2}" -f $e.Ip, $e.Result, $e.Error)
$eOk = $e.Result -ne 'OK' -and $e.Ip -ne '77.239.200.71'

# ---------- F. ProxyBridge остановлен ----------
Log ""
Log "=== F. ProxyBridge остановлен, Kill Switch активен ==="
'stop' | Out-File -FilePath $pbStop -Encoding utf8
Start-Sleep -Seconds 4
$f = Run-AppA
Log ("  TestApp-A: IP={0} RESULT={1} {2}" -f $f.Ip, $f.Result, $f.Error)
$fOk = $f.Result -ne 'OK' -and $f.Ip -ne '77.239.200.71'

# ---------- G. Правила сняты ----------
Log ""
Log "=== G. снятие Kill Switch (ожидается возврат прямого доступа) ==="
'stop' | Out-File -FilePath $ksStop -Encoding utf8
for ($i = 0; $i -lt 40; $i++) { Start-Sleep -Milliseconds 500; if (-not $ksProcess.HasExited) { } else { break } }
Start-Sleep -Seconds 3
Get-Content $ksLog -Tail 6 -ErrorAction SilentlyContinue | ForEach-Object { Log ("    " + $_) }

$g = Run-AppA
Log ("  TestApp-A: IP={0} RESULT={1} {2}" -f $g.Ip, $g.Result, $g.Error)
$gOk = $g.Result -eq 'OK' -and $g.Ip -eq '77.239.200.71'

Log ""
Log "=== ИТОГ ==="
Log ("  D (работает через VPN при KS):   {0}" -f $(if ($dOk) { 'PASS' } else { 'FAIL' }))
Log ("  E (нет утечки при падении Xray): {0}" -f $(if ($eOk) { 'PASS' } else { 'FAIL' }))
Log ("  F (нет утечки без ProxyBridge):  {0}" -f $(if ($fOk) { 'PASS' } else { 'FAIL' }))
Log ("  G (правила сняты, доступ есть):  {0}" -f $(if ($gOk) { 'PASS' } else { 'FAIL' }))

# остаточная уборка
Get-Process xray -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*honest-approuter*' } | Stop-Process -Force
Log ("  процессы xray/ProxyBridge_CLI: " + ((Get-Process xray, ProxyBridge_CLI -ErrorAction SilentlyContinue | ForEach-Object { $_.ProcessName }) -join ', '))
Log "готово"
