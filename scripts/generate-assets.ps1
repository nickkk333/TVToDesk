# Generates the Android TV launcher banner and app icon as PNG files.
# Requires Windows PowerShell 5.1+ (System.Drawing).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$resDir = Join-Path $PSScriptRoot '..\android\app\src\main\res'
New-Item -ItemType Directory -Force -Path (Join-Path $resDir 'drawable-xhdpi') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $resDir 'mipmap-xhdpi') | Out-Null

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# ---------- TV banner: 320x180 (xhdpi) ----------
$bmp = New-Object System.Drawing.Bitmap 320, 180
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.TextRenderingHint = 'AntiAliasGridFit'
$g.InterpolationMode = 'HighQualityBicubic'
$rect = New-Object System.Drawing.Rectangle 0, 0, 320, 180
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 6, 13, 27)), ([System.Drawing.Color]::FromArgb(255, 17, 45, 78)), 20
$g.FillRectangle($bg, $rect)

# soft glow circle
$glow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(40, 56, 189, 248))
$g.FillEllipse($glow, 210, -55, 190, 190)

# TV / monitor glyph
$mon = New-RoundedPath 26 42 104 68 10
$monBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush ((New-Object System.Drawing.Rectangle 26, 42, 104, 68)), ([System.Drawing.Color]::FromArgb(255, 56, 189, 248)), ([System.Drawing.Color]::FromArgb(255, 2, 132, 199)), 45
$g.FillPath($monBrush, $mon)
$screen = New-RoundedPath 34 50 88 52 6
$g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 7, 16, 31))), $screen)
# cast arcs on screen
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 56, 189, 248)), 3.5
$pen.StartCap = 'Round'; $pen.EndCap = 'Round'
$g.DrawArc($pen, 44, 60, 26, 26, 0, 90)
$g.DrawArc($pen, 44, 52, 42, 42, 0, 90)
$dot = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 56, 189, 248))
$g.FillEllipse($dot, 45, 82, 8, 8)
# stand
$g.FillRectangle($monBrush, 68, 110, 20, 10)
$g.FillRectangle($monBrush, 50, 120, 56, 6)

# text
$fTitle = New-Object System.Drawing.Font 'Segoe UI', 31, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$fSub = New-Object System.Drawing.Font 'Microsoft YaHei', 14, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
$fFoot = New-Object System.Drawing.Font 'Segoe UI', 10.5, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
$white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 248, 250, 252))
$cyan = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 125, 211, 252))
$muted = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 148, 174, 204))
$g.DrawString('TVToDesk', $fTitle, $white, 140, 38)
$g.DrawString('局域网 Windows 远程桌面', $fSub, $cyan, 143, 82)
$g.DrawString('PC 画面 + 声音  →  Android TV', $fFoot, $muted, 143, 112)
$g.DrawString('USB 鼠标 / 键盘直接操控电脑', $fFoot, $muted, 143, 130)

$bannerPath = Join-Path $resDir 'drawable-xhdpi\tv_banner.png'
$bmp.Save($bannerPath, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()

# ---------- App icon: 192x192 (stored in mipmap-xhdpi, launcher scales) ----------
$ico = New-Object System.Drawing.Bitmap 192, 192
$ig = [System.Drawing.Graphics]::FromImage($ico)
$ig.SmoothingMode = 'AntiAlias'
$ig.TextRenderingHint = 'AntiAliasGridFit'
$ig.Clear([System.Drawing.Color]::Transparent)
$bgPath = New-RoundedPath 8 8 176 176 40
$icoBg = New-Object System.Drawing.Drawing2D.LinearGradientBrush ((New-Object System.Drawing.Rectangle 8, 8, 176, 176)), ([System.Drawing.Color]::FromArgb(255, 14, 34, 64)), ([System.Drawing.Color]::FromArgb(255, 4, 10, 22)), 60
$ig.FillPath($icoBg, $bgPath)
$ring = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(150, 56, 189, 248)), 4
$ig.DrawPath($ring, $bgPath)
$m2 = New-RoundedPath 38 52 116 72 14
$ig.FillPath($monBrush, $m2)
$s2 = New-RoundedPath 47 61 98 54 8
$ig.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 6, 14, 28))), $s2)
$pen2 = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 56, 189, 248)), 5
$pen2.StartCap = 'Round'; $pen2.EndCap = 'Round'
$ig.DrawArc($pen2, 59, 72, 40, 40, 0, 90)
$ig.DrawArc($pen2, 59, 90, 24, 24, 0, 90)
$ig.FillEllipse($dot, 60, 98, 10, 10)
$ig.FillRectangle($monBrush, 82, 124, 28, 12)
$ig.FillRectangle($monBrush, 58, 136, 76, 8)
$fT = New-Object System.Drawing.Font 'Segoe UI', 22, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$ig.DrawString('TVToDesk', $fT, $white, 55, 150)

$iconPath = Join-Path $resDir 'mipmap-xhdpi\ic_launcher.png'
$ico.Save($iconPath, [System.Drawing.Imaging.ImageFormat]::Png)
$ig.Dispose(); $ico.Dispose()

Write-Host "Generated: $bannerPath"
Write-Host "Generated: $iconPath"
