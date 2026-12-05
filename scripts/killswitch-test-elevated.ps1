<#
.SYNOPSIS
    Возводит временные правила Kill Switch для тестового приложения и снимает их по стоп-флагу.

.DESCRIPTION
    Использует HONEST.AppRouter.Security.KillSwitchService — тот же код, что и приложение
    (правила Windows Firewall с префиксом HONEST-AppRouter-KS). Скрипт обязан запускаться
    с повышением прав (UAC). Снятие правил гарантировано блоком finally.

.PARAMETER ExePath
    Полный путь к тестовому приложению.

.PARAMETER RuleId
    Идентификатор набора правил (используется в имени правил).

.PARAMETER LogPath
    Файл журнала испытания.

.PARAMETER StopFlag
    Файл-флаг завершения испытания.
#>
param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [Parameter(Mandatory = $true)][string]$RuleId,
    [Parameter(Mandatory = $true)][string]$LogPath,
    [Parameter(Mandatory = $true)][string]$StopFlag,
    [string]$ReadyFlag = ""
)

$ErrorActionPreference = 'Continue'
$dev = 'C:\Users\William\honest-approuter\tools\DevTools\bin\Debug\net8.0\honest-dev.exe'

function Log($text) {
    $line = "{0} {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    $line | Out-File -FilePath $LogPath -Append -Encoding utf8
}

Log "[elevated] admin=$(([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))"
Log "[elevated] exe=$ExePath rule=$RuleId"

Remove-Item $StopFlag -Force -ErrorAction SilentlyContinue

try {
    $engage = & $dev ks-engage $RuleId $ExePath 2>&1
    foreach ($line in $engage) { Log "[elevated] $line" }

    if ($ReadyFlag) { 'ready' | Out-File -FilePath $ReadyFlag -Encoding utf8 }

    for ($i = 0; $i -lt 240; $i++) {
        Start-Sleep -Milliseconds 500
        if (Test-Path $StopFlag) { break }
    }

    Log "[elevated] снятие правил"
}
finally {
    $release = & $dev ks-release $RuleId $ExePath 2>&1
    foreach ($line in $release) { Log "[elevated] $line" }

    # Контрольная проверка: правил с нашим префиксом остаться не должно.
    $left = netsh advfirewall firewall show rule name=all 2>$null | Select-String "HONEST-AppRouter-KS"
    if ($left) { Log "[elevated] ВНИМАНИЕ: остались правила: $($left -join '; ')" } else { Log "[elevated] правила удалены" }
}

Log "[elevated] done"
