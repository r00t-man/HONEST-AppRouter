# Генерирует атмосферный растровый фон левой панели установщика (data center / VPN tunnel).
#   powershell -ExecutionPolicy Bypass -File installer\assets\generate-scene.ps1
[CmdletBinding()]
param(
    [string]$RepositoryRoot,
    [int]$Width = 760,
    [int]$Height = 1280
)

$ErrorActionPreference = 'Stop'
if (-not $RepositoryRoot) { $RepositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot 'scene-left.png'

function C([int]$r, [int]$g, [int]$b, [int]$a = 255) {
    return [System.Drawing.Color]::FromArgb($a, $r, $g, $b)
}

$indigo = C 16 16 31
$deep = C 21 21 45
$violet = C 81 65 154
$neonViolet = C 168 85 247
$magenta = C 255 54 173
$cyan = C 0 217 255
$lavender = C 184 180 244

$bmp = New-Object System.Drawing.Bitmap($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

# --- фон: вертикальный градиент ---
$bgRect = New-Object System.Drawing.Rectangle(0, 0, $Width, $Height)
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($bgRect, (C 10 10 20), (C 27 16 48), [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
$blend = New-Object System.Drawing.Drawing2D.ColorBlend(4)
$blend.Colors = @((C 10 10 20), (C 21 21 45), (C 26 18 48), (C 12 10 24))
$blend.Positions = @(0.0, 0.42, 0.72, 1.0)
$bg.InterpolationColors = $blend
$g.FillRectangle($bg, $bgRect)

# --- мягкое свечение сверху (за логотипом) ---
function Add-Glow([int]$cx, [int]$cy, [int]$radius, [System.Drawing.Color]$color, [int]$alpha) {
    for ($i = 6; $i -ge 1; $i--) {
        $r = [int]($radius * ($i / 6))
        $a = [int]($alpha * (1 - $i / 7))
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $path.AddEllipse($cx - $r, $cy - $r, $r * 2, $r * 2)
        $brush = New-Object System.Drawing.Drawing2D.PathGradientBrush($path)
        $brush.CenterColor = C $color.R $color.G $color.B $a
        $brush.SurroundColors = @((C $color.R $color.G $color.B 0))
        $g.FillPath($brush, $path)
        $brush.Dispose()
        $path.Dispose()
    }
}

Add-Glow ([int]($Width * 0.5)) ([int]($Height * 0.13)) 300 $violet 110
Add-Glow ([int]($Width * 0.18)) ([int]($Height * 0.35)) 220 $magenta 45
Add-Glow ([int]($Width * 0.85)) ([int]($Height * 0.30)) 200 $cyan 30

# --- перспективный пол ---
$horizon = [int]($Height * 0.72)
$vanishX = [int]($Width * 0.5)

# линии «к горизонту»
$gridPen = New-Object System.Drawing.Pen((C 80 60 160 46), 1.2)
for ($i = -14; $i -le 14; $i++) {
    $xBottom = $vanishX + $i * ($Width * 0.20)
    $g.DrawLine($gridPen, $vanishX, $horizon, $xBottom, $Height)
}

# горизонтальные линии с перспективным шагом
for ($i = 1; $i -le 16; $i++) {
    $t = [Math]::Pow($i / 16.0, 2.1)
    $y = $horizon + [int]($t * ($Height - $horizon))
    $alpha = [int](70 - 40 * $t)
    $pen = New-Object System.Drawing.Pen((C 120 90 220 ([Math]::Max(12, $alpha))), 1)
    $g.DrawLine($pen, 0, $y, $Width, $y)
    $pen.Dispose()
}
$gridPen.Dispose()

# --- цифровая карта мира (сетка точек) ---
$worldTop = [int]($Height * 0.55)
$worldH = [int]($Height * 0.17)
$mapBrush = New-Object System.Drawing.SolidBrush((C 46 208 255 58))
$mapBrushDim = New-Object System.Drawing.SolidBrush((C 46 208 255 30))

$continents = @(
    @(0.10, 0.10, 0.22, 0.42),
    @(0.22, 0.58, 0.10, 0.34),
    @(0.44, 0.05, 0.12, 0.30),
    @(0.45, 0.36, 0.12, 0.52),
    @(0.56, 0.02, 0.30, 0.44),
    @(0.78, 0.62, 0.14, 0.28)
)

$stepX = 7; $stepY = 7
for ($x = 0; $x -lt $Width; $x += $stepX) {
    for ($y = $worldTop; $y -lt ($worldTop + $worldH); $y += $stepY) {
        $fx = ($x - $Width * 0.06) / ($Width * 0.88)
        $fy = ($y - $worldTop) / $worldH
        if ($fx -lt 0 -or $fx -gt 1 -or $fy -lt 0 -or $fy -gt 1) { continue }
        foreach ($c in $continents) {
            if ($fx -ge $c[0] -and $fx -le ($c[0] + $c[2]) -and $fy -ge $c[1] -and $fy -le ($c[1] + $c[3])) {
                $hash = (($x * 37) + ($y * 17)) % 100
                if ($hash -lt 62) {
                    $b = if ($hash % 5 -eq 0) { $mapBrush } else { $mapBrushDim }
                    $g.FillRectangle($b, $x, $y, 2, 2)
                }
                break
            }
        }
    }
}
$mapBrush.Dispose(); $mapBrushDim.Dispose()

# --- VPN-тоннель в центре ---
$tunnelY = [int]($Height * 0.62)

for ($i = 9; $i -ge 1; $i--) {
    $rx = [int]($Width * (0.06 + 0.045 * $i))
    $ry = [int]($rx * 0.42)
    $alpha = [int](120 / $i + 10)
    $color = if ($i % 2 -eq 0) { $magenta } else { $neonViolet }
    $pen = New-Object System.Drawing.Pen((C $color.R $color.G $color.B $alpha), (2.4 / [Math]::Sqrt($i)))
    $g.DrawEllipse($pen, $vanishX - $rx, $tunnelY - $ry, $rx * 2, $ry * 2)
    $pen.Dispose()
}

Add-Glow $vanishX $tunnelY 190 $neonViolet 120
Add-Glow $vanishX $tunnelY 90 $magenta 150

# --- серверные стойки по бокам ---
function Add-Rack([int]$x, [int]$top, [int]$w, [int]$h, [bool]$mirror) {
    $body = New-Object System.Drawing.SolidBrush((C 18 16 34 235))
    $edge = New-Object System.Drawing.Pen((C 120 90 220 120), 1.4)
    $g.FillRectangle($body, $x, $top, $w, $h)
    $g.DrawRectangle($edge, $x, $top, $w, $h)

    $units = 14
    $unitH = ($h - 12) / $units
    for ($u = 0; $u -lt $units; $u++) {
        $uy = $top + 6 + $u * $unitH
        $modulePen = New-Object System.Drawing.Pen((C 90 70 170 70), 1)
        $g.DrawLine($modulePen, $x + 4, $uy + $unitH - 2, $x + $w - 4, $uy + $unitH - 2)
        $modulePen.Dispose()

        $ledColor = if (($u % 3) -eq 0) { $magenta } else { $cyan }
        $ledX = if ($mirror) { $x + 8 } else { $x + $w - 10 }
        $ledSize = 3
        $g.FillRectangle((New-Object System.Drawing.SolidBrush((C $ledColor.R $ledColor.G $ledColor.B 220))), $ledX, $uy + 3, $ledSize, $ledSize)
        if (($u % 4) -eq 1) {
            $g.FillRectangle((New-Object System.Drawing.SolidBrush((C $ledColor.R $ledColor.G $ledColor.B 120))), $ledX + 6, $uy + 3, 2, $ledSize)
        }
    }

    # подсветка стойки
    Add-Glow ($x + [int]($w / 2)) ($top + [int]($h / 2)) ([int]($w * 2.2)) $violet 40
    $body.Dispose(); $edge.Dispose()
}

Add-Rack 8 ([int]($Height * 0.60)) ([int]($Width * 0.12)) ([int]($Height * 0.36)) $false
Add-Rack 24 ([int]($Height * 0.66)) ([int]($Width * 0.09)) ([int]($Height * 0.30)) $false
$rightX = $Width - [int]($Width * 0.12) - 8
Add-Rack $rightX ([int]($Height * 0.60)) ([int]($Width * 0.12)) ([int]($Height * 0.36)) $true
$rightX2 = $Width - [int]($Width * 0.09) - 24
Add-Rack $rightX2 ([int]($Height * 0.66)) ([int]($Width * 0.09)) ([int]($Height * 0.30)) $true

# --- частицы и блики ---
$rand = New-Object System.Random(20261125)
for ($i = 0; $i -lt 150; $i++) {
    $px = $rand.Next(0, $Width)
    $py = $rand.Next([int]($Height * 0.30), $Height)
    $size = $rand.Next(1, 3)
    $useCyan = $rand.Next(0, 3) -eq 0
    $col = if ($useCyan) { $cyan } else { $magenta }
    $alpha = $rand.Next(40, 150)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush((C $col.R $col.G $col.B $alpha))), $px, $py, $size, $size)
}

# --- виньетка ---
$vignette = New-Object System.Drawing.Drawing2D.GraphicsPath
$vignette.AddRectangle((New-Object System.Drawing.Rectangle(0, 0, $Width, $Height)))
$vBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($vignette)
$vBrush.CenterColor = (C 0 0 0 0)
$vBrush.SurroundColors = @((C 0 0 0 150))
$g.FillRectangle($vBrush, 0, 0, $Width, $Height)

$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()

Write-Host ("Создан {0} ({1}x{2}, {3} КБ)" -f $out, $Width, $Height, [math]::Round((Get-Item $out).Length / 1KB))
