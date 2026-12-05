# Захват скриншотов HONEST Cyber Installer (страницы мастера) и кадров анимации.
#   powershell -ExecutionPolicy Bypass -File scripts\capture-cyber.ps1
param(
    [string]$Exe = "C:\Users\William\honest-approuter\dist\windows-release\cyber\HONEST-AppRouter-Setup.exe",
    [string]$OutDir = "C:\Users\William\honest-approuter\reports\windows-installer-cyber\screenshots",
    [int]$AnimFrames = 0
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Win32Rect {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
}
"@

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$env:HAR_CYBER_TEST = '1'
$proc = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 6

if ($proc.HasExited) { throw "Процесс завершился с кодом $($proc.ExitCode)" }

function Get-Window($procId) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $procId)
    for ($i = 0; $i -lt 20; $i++) {
        $win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
        if ($win) { return $win }
        Start-Sleep -Milliseconds 400
    }
    return $null
}

function Save-Shot($name) {
    $win = Get-Window $proc.Id
    if (-not $win) { Write-Warning "окно не найдено для $name"; return }
    $r = New-Object Win32Rect+RECT
    [void][Win32Rect]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle)
    Start-Sleep -Milliseconds 350
    [void][Win32Rect]::GetWindowRect([IntPtr]$win.Current.NativeWindowHandle, [ref]$r)
    $w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $path = Join-Path $OutDir "$name.png"
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host "  saved $path ($w x $h)"
}

function Invoke-Next() {
    $win = Get-Window $proc.Id
    if (-not $win) { return $false }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $buttons = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    foreach ($b in $buttons) {
        if ($b.Current.Name -match 'Далее|Установить|Завершить') {
            $pattern = $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $pattern.Invoke()
            Start-Sleep -Milliseconds 700
            return $true
        }
    }
    return $false
}

function Invoke-Checkbox($namePattern) {
    $win = Get-Window $proc.Id
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
    $boxes = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    foreach ($b in $boxes) {
        if ($b.Current.Name -match $namePattern) {
            $p = $b.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
            if ($p.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { $p.Toggle() }
            Start-Sleep -Milliseconds 300
            return $true
        }
    }
    return $false
}

try {
    Save-Shot '01-welcome'

    [void](Invoke-Next)                    # -> лицензия
    Start-Sleep -Milliseconds 500
    Save-Shot '02-license'
    [void](Invoke-Checkbox 'принимаю')
    Start-Sleep -Milliseconds 300
    Save-Shot '02b-license-accepted'

    [void](Invoke-Next)                    # -> каталог
    Start-Sleep -Milliseconds 500
    Save-Shot '03-directory'

    [void](Invoke-Next)                    # -> компоненты
    Start-Sleep -Milliseconds 500
    Save-Shot '04-components'

    [void](Invoke-Next)                    # -> задачи
    Start-Sleep -Milliseconds 500
    Save-Shot '05-tasks'

    [void](Invoke-Next)                    # -> подтверждение
    Start-Sleep -Milliseconds 500
    Save-Shot '06-confirm'

    [void](Invoke-Next)                    # -> установка
    Start-Sleep -Seconds 1
    Save-Shot '07-install-start'

    if ($AnimFrames -gt 0) {
        for ($i = 1; $i -le $AnimFrames; $i++) {
            Start-Sleep -Milliseconds 220
            Save-Shot ("anim-" + $i.ToString('00'))
        }
    }

    Start-Sleep -Seconds 3
    Save-Shot '08-install-mid'
    Start-Sleep -Seconds 6
    Save-Shot '09-install-network'
    Start-Sleep -Seconds 8
    Save-Shot '10-finish'
}
finally {
    if (-not $proc.HasExited) {
        Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    }
    Remove-Item Env:\HAR_CYBER_TEST -ErrorAction SilentlyContinue
}
