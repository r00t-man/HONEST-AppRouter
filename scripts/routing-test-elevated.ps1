<#
.SYNOPSIS
    Запускает ProxyBridge_CLI с заданным .pbprofile и держит его до появления стоп-флага.

.DESCRIPTION
    Скрипт запускается с повышением прав (UAC) из основного сценария испытаний.
    Вывод CLI пишется в лог, чтобы основной сценарий мог его прочитать.

.PARAMETER Profile
    Путь к .pbprofile.

.PARAMETER LogPath
    Файл для stdout/stderr CLI.

.PARAMETER StopFlag
    Файл-флаг: как только он появляется, CLI останавливается.

.PARAMETER ReadyFlag
    Файл-флаг: создаётся, когда CLI запущен.
#>
param(
    [Parameter(Mandatory = $true)][string]$Profile,
    [Parameter(Mandatory = $true)][string]$LogPath,
    [Parameter(Mandatory = $true)][string]$StopFlag,
    [string]$ReadyFlag = ""
)

$ErrorActionPreference = 'Continue'
$cli = 'C:\Program Files\ProxyBridge\ProxyBridge_CLI.exe'

"[elevated] admin=" + ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) | Out-File -FilePath $LogPath -Encoding utf8
"[elevated] profile=$Profile" | Out-File -FilePath $LogPath -Append -Encoding utf8

if (-not (Test-Path $cli)) {
    "[elevated] CLI не найден" | Out-File -FilePath $LogPath -Append -Encoding utf8
    exit 2
}

Remove-Item $StopFlag -Force -ErrorAction SilentlyContinue

$process = Start-Process -FilePath $cli `
    -ArgumentList @('--profile', $Profile, '--verbose', '3') `
    -RedirectStandardOutput "$LogPath.stdout" `
    -RedirectStandardError "$LogPath.stderr" `
    -PassThru -WindowStyle Hidden

"[elevated] CLI pid=$($process.Id)" | Out-File -FilePath $LogPath -Append -Encoding utf8

if ($ReadyFlag) {
    'ready' | Out-File -FilePath $ReadyFlag -Encoding utf8
}

# Держим процесс, пока не появится стоп-флаг или CLI не завершится сам.
for ($i = 0; $i -lt 360; $i++) {
    Start-Sleep -Milliseconds 500

    if ($process.HasExited) {
        "[elevated] CLI завершился сам, код=$($process.ExitCode)" | Out-File -FilePath $LogPath -Append -Encoding utf8
        break
    }

    if (Test-Path $StopFlag) {
        "[elevated] получен стоп-флаг" | Out-File -FilePath $LogPath -Append -Encoding utf8
        break
    }
}

if (-not $process.HasExited) {
    try {
        Stop-Process -Id $process.Id -Force -ErrorAction Stop
        "[elevated] CLI остановлен" | Out-File -FilePath $LogPath -Append -Encoding utf8
    }
    catch {
        "[elevated] не удалось остановить CLI: $($_.Exception.Message)" | Out-File -FilePath $LogPath -Append -Encoding utf8
    }
}

"[elevated] done" | Out-File -FilePath $LogPath -Append -Encoding utf8
