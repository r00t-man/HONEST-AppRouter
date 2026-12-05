# Generates Inno Setup branding assets from the HONEST VPN logo sources.
# Usage: pwsh -File installer\assets\generate-assets.ps1
[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$brandingDir = Join-Path $RepositoryRoot 'assets\branding'
$iconsDir = Join-Path $RepositoryRoot 'assets\icons'
$outDir = $PSScriptRoot

$mark = Join-Path $brandingDir 'honest-logo-mark.png'
$full = Join-Path $brandingDir 'honest-logo-full.png'

foreach ($path in @($mark, $full, (Join-Path $iconsDir 'app.ico'))) {
    if (-not (Test-Path $path)) { throw "Missing source asset: $path" }
}

$colors = @{
    Indigo      = [System.Drawing.ColorTranslator]::FromHtml('#15152D')
    IndigoDeep  = [System.Drawing.ColorTranslator]::FromHtml('#252343')
    Violet      = [System.Drawing.ColorTranslator]::FromHtml('#51419A')
    Lilac       = [System.Drawing.ColorTranslator]::FromHtml('#8873DA')
    Lavender    = [System.Drawing.ColorTranslator]::FromHtml('#B8B4F4')
    Cyan        = [System.Drawing.ColorTranslator]::FromHtml('#00D9FF')
    Magenta     = [System.Drawing.ColorTranslator]::FromHtml('#FF36AD')
    Gold        = [System.Drawing.ColorTranslator]::FromHtml('#FFAD19')
}

function New-WizardBanner {
    param([int]$Width, [int]$Height, [string]$OutputPath, [bool]$ShowText)

    $bitmap = New-Object System.Drawing.Bitmap($Width, $Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit

    # Background: vertical indigo gradient.
    $rect = New-Object System.Drawing.Rectangle(0, 0, $Width, $Height)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect, $colors.Indigo, $colors.IndigoDeep, [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
    $graphics.FillRectangle($brush, $rect)

    # Diagonal violet glow band.
    $glow = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(60, $colors.Violet))
    $points = @(
        (New-Object System.Drawing.Point([int]($Width * 0.62), 0)),
        (New-Object System.Drawing.Point($Width, 0)),
        (New-Object System.Drawing.Point($Width, [int]($Height * 0.55))),
        (New-Object System.Drawing.Point([int]($Width * 0.30), $Height))
    )
    $graphics.FillPolygon($glow, $points)

    # Logo mark.
    $logo = [System.Drawing.Image]::FromFile($mark)
    $logoSize = [int]($Width * 0.55)
    $logoX = [int](($Width - $logoSize) / 2)
    $logoY = [int]($Height * 0.12)
    $graphics.DrawImage($logo, $logoX, $logoY, $logoSize, $logoSize)
    $logo.Dispose()

    if ($ShowText) {
        $center = New-Object System.Drawing.StringFormat
        $center.Alignment = [System.Drawing.StringAlignment]::Center
        $center.LineAlignment = [System.Drawing.StringAlignment]::Center

        # Product name.
        $titleFont = New-Object System.Drawing.Font('Segoe UI', 15, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $titleBrush = New-Object System.Drawing.SolidBrush($colors.Lavender)
        $y1 = [int]($Height * 0.50)
        $graphics.DrawString('HONEST', $titleFont, $titleBrush, [System.Drawing.RectangleF]::new(0, $y1, $Width, 24), $center)
        $titleFont.Dispose()

        $subFont = New-Object System.Drawing.Font('Segoe UI', 12, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $cyanBrush = New-Object System.Drawing.SolidBrush($colors.Cyan)
        $y2 = [int]($Height * 0.50) + 22
        $graphics.DrawString('AppRouter', $subFont, $cyanBrush, [System.Drawing.RectangleF]::new(0, $y2, $Width, 20), $center)
        $subFont.Dispose()

        # Accent divider.
        $pen = New-Object System.Drawing.Pen($colors.Magenta, 2)
        $graphics.DrawLine($pen, [int]($Width * 0.28), [int]($Height * 0.70), [int]($Width * 0.72), [int]($Height * 0.70))
        $pen.Dispose()

        # Slogan.
        $sloganFont = New-Object System.Drawing.Font('Segoe UI', 10, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $lilacBrush = New-Object System.Drawing.SolidBrush($colors.Lilac)
        foreach ($index in 0..2) {
            $line = @('One Device.', 'Multiple VPNs.', 'Full Control.')[$index]
            $y = [int]($Height * 0.72) + 6 + ($index * 13)
            $graphics.DrawString($line, $sloganFont, $lilacBrush, [System.Drawing.RectangleF]::new(0, $y, $Width, 14), $center)
        }
        $sloganFont.Dispose()

        # Footer.
        $footerFont = New-Object System.Drawing.Font('Segoe UI', 9, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $goldBrush = New-Object System.Drawing.SolidBrush($colors.Gold)
        $fy = $Height - 24
        $graphics.DrawString('HONEST VPN', $footerFont, $goldBrush, [System.Drawing.RectangleF]::new(0, $fy, $Width, 16), $center)
        $footerFont.Dispose()
        $goldBrush.Dispose()
        $cyanBrush.Dispose()
        $titleBrush.Dispose()
        $lilacBrush.Dispose()
    }

    $bitmap.Save($OutputPath, [System.Drawing.Imaging.ImageFormat]::Bmp)
    $graphics.Dispose()
    $bitmap.Dispose()
    Write-Host "Created $OutputPath"
}

New-WizardBanner -Width 164 -Height 314 -OutputPath (Join-Path $outDir 'wizard-large.bmp') -ShowText $true
New-WizardBanner -Width 328 -Height 628 -OutputPath (Join-Path $outDir 'wizard-large-2x.bmp') -ShowText $true
New-WizardBanner -Width 55 -Height 55 -OutputPath (Join-Path $outDir 'wizard-small.bmp') -ShowText $false
New-WizardBanner -Width 110 -Height 110 -OutputPath (Join-Path $outDir 'wizard-small-2x.bmp') -ShowText $false

Copy-Item (Join-Path $iconsDir 'app.ico') (Join-Path $outDir 'setup.ico') -Force
Write-Host "Created $(Join-Path $outDir 'setup.ico')"
