# Generates the Scanify app icon: a flat, Adobe-style blue tile with crisp white "Sc"
# lettering, centred by its actual ink bounds. No shadows, glows or sheen layers.
# Windows PowerShell 5.1 + System.Drawing.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts\icon'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = 2.0 * $r
  $p.AddArc($x, $y, $d, $d, 180, 90)
  $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
  $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure()
  return $p
}

function New-SquareBitmap([int]$size) {
  return New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
}

function Set-HighQuality([System.Drawing.Graphics]$g) {
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
  $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
  $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
  $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
}

# Pick the best available heavy sans-serif for the two-letter mark.
# Swis721 Hv BT (Helvetica Heavy) is the closest match to Adobe's app abbreviations;
# Segoe UI Bold / Arial Bold / Arial Black are fallbacks if it is not installed.
function Resolve-MarkFont {
  $candidates = @(
    @{ Name = 'Swis721 Hv BT'; Style = [System.Drawing.FontStyle]::Regular },
    @{ Name = 'Segoe UI'; Style = [System.Drawing.FontStyle]::Bold },
    @{ Name = 'Arial'; Style = [System.Drawing.FontStyle]::Bold },
    @{ Name = 'Arial Black'; Style = [System.Drawing.FontStyle]::Regular }
  )
  foreach ($c in $candidates) {
    try {
      $family = New-Object System.Drawing.FontFamily($c.Name)
      if ($family.IsStyleAvailable($c.Style)) {
        return @{ Family = $family; Style = $c.Style; Name = $c.Name }
      }
    } catch { }
  }
  throw 'No suitable heavy sans-serif font found for the Scanify mark.'
}

# ---------- master artwork (1024 px) ----------
$S = 1024
$bmp = New-SquareBitmap $S
$g = [System.Drawing.Graphics]::FromImage($bmp)
Set-HighQuality $g
$g.Clear([System.Drawing.Color]::Transparent)

$m = [float]($S * 0.025)                 # outer transparent margin
$tile = [float]($S - 2.0 * $m)           # blue tile size
$radius = [float]($tile * 0.215)         # squircle-like rounded corners

# 1) Clean three-stop diagonal blue gradient (no sheen, no drop shadow, no glow).
$tilePath = New-RoundedRectPath $m $m $tile $tile $radius
$grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
  (New-Object System.Drawing.RectangleF(0, 0, $S, $S)),
  [System.Drawing.Color]::FromArgb(255, 74, 164, 255),
  [System.Drawing.Color]::FromArgb(255, 8, 50, 184),
  52.0)
$blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
$blend.Colors = @(
  [System.Drawing.Color]::FromArgb(255, 74, 164, 255),
  [System.Drawing.Color]::FromArgb(255, 22, 104, 246),
  [System.Drawing.Color]::FromArgb(255, 8, 50, 184)
)
$blend.Positions = @(0.0, 0.52, 1.0)
$grad.InterpolationColors = $blend
$g.FillPath($grad, $tilePath)

# 2) Crisp thin inner keyline (a clean border, not a glow).
$inset = [float]($tile * 0.028)
$stroke = [float]([Math]::Max(2.0, $S * 0.008))
$frame = New-RoundedRectPath ($m + $inset + $stroke / 2) ($m + $inset + $stroke / 2) ($tile - 2 * $inset - $stroke) ($tile - 2 * $inset - $stroke) ($radius - $inset)
$framePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(70, 255, 255, 255), $stroke)
$framePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
$g.DrawPath($framePen, $frame)

# 3) White "Sc" lettering, centred on the tile by actual ink bounds (x and y).
$markFont = Resolve-MarkFont
$textPath = New-Object System.Drawing.Drawing2D.GraphicsPath
$fmt = [System.Drawing.StringFormat]::GenericTypographic.Clone()
$fmt.FormatFlags = $fmt.FormatFlags -bor [System.Drawing.StringFormatFlags]::MeasureTrailingSpaces
$textPath.AddString('Sc', $markFont.Family, [int]$markFont.Style, [float]($S * 0.5), (New-Object System.Drawing.PointF(0, 0)), $fmt)

# Scale to a consistent width, then translate the scaled ink bounds so their exact
# centre sits at ($S/2, $S/2). MatrixOrder::Append is required for predictable order.
$tb = $textPath.GetBounds()
$targetW = [float]($tile * 0.58)
$scale = $targetW / $tb.Width
$mx = New-Object System.Drawing.Drawing2D.Matrix
$mx.Translate(-($tb.X + $tb.Width / 2.0), -($tb.Y + $tb.Height / 2.0), [System.Drawing.Drawing2D.MatrixOrder]::Append)
$mx.Scale([float]$scale, [float]$scale, [System.Drawing.Drawing2D.MatrixOrder]::Append)
$textPath.Transform($mx)
$tb2 = $textPath.GetBounds()
$mx2 = New-Object System.Drawing.Drawing2D.Matrix
$mx2.Translate([float]($S / 2.0 - ($tb2.X + $tb2.Width / 2.0)), [float]($S / 2.0 - ($tb2.Y + $tb2.Height / 2.0)), [System.Drawing.Drawing2D.MatrixOrder]::Append)
$textPath.Transform($mx2)
$tb3 = $textPath.GetBounds()

# Flat white fill. No shadow, no overlay, no glow.
$white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 255, 255))
$g.FillPath($white, $textPath)

$markCenterX = $tb3.X + $tb3.Width / 2.0
$markCenterY = $tb3.Y + $tb3.Height / 2.0
$g.Dispose()
$master = $bmp
$master.Save((Join-Path $artifacts 'scanify-master.png'), [System.Drawing.Imaging.ImageFormat]::Png)

# ---------- resize helpers ----------
function Resize-Bitmap([System.Drawing.Bitmap]$src, [int]$size) {
  $out = New-SquareBitmap $size
  $gg = [System.Drawing.Graphics]::FromImage($out)
  Set-HighQuality $gg
  $gg.Clear([System.Drawing.Color]::Transparent)
  $attr = New-Object System.Drawing.Imaging.ImageAttributes
  $attr.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
  $dest = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
  $gg.DrawImage($src, $dest, 0, 0, $src.Width, $src.Height, [System.Drawing.GraphicsUnit]::Pixel, $attr)
  $gg.Dispose(); $attr.Dispose()
  return $out
}

function Save-Png([System.Drawing.Bitmap]$src, [int]$size, [string]$path) {
  $b = Resize-Bitmap $src $size
  $dir = Split-Path -Parent $path
  if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
  $b.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
  $b.Dispose()
}

function Get-PngBytes([System.Drawing.Bitmap]$src, [int]$size) {
  $b = Resize-Bitmap $src $size
  $ms = New-Object System.IO.MemoryStream
  $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  $bytes = $ms.ToArray()
  $b.Dispose(); $ms.Dispose()
  return ,$bytes
}

function Write-Ico([string]$path, [System.Drawing.Bitmap]$src, [int[]]$sizes) {
  $pngs = New-Object 'System.Collections.Generic.List[byte[]]'
  foreach ($sz in $sizes) { $pngs.Add((Get-PngBytes $src $sz)) }
  $dir = Split-Path -Parent $path
  if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
  $fs = [System.IO.File]::Create($path)
  $bw = New-Object System.IO.BinaryWriter($fs)
  $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
  $offset = 6 + 16 * $sizes.Count
  for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $bytes = $pngs[$i]
    $bw.Write([byte]$dim); $bw.Write([byte]$dim)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length); $bw.Write([uint32]$offset)
    $offset += $bytes.Length
  }
  foreach ($bytes in $pngs) { $bw.Write($bytes) }
  $bw.Flush(); $bw.Dispose(); $fs.Dispose()
}

$appDir = Join-Path $root 'src\IdCardScanner.App'
$wwwImg = Join-Path $appDir 'wwwroot\assets\img'

# PNG previews / UI assets
Save-Png $master 256 (Join-Path $artifacts 'scanify-256.png')
Save-Png $master 64 (Join-Path $artifacts 'scanify-64.png')
Save-Png $master 32 (Join-Path $artifacts 'scanify-32.png')
Save-Png $master 16 (Join-Path $artifacts 'scanify-16.png')
Save-Png $master 256 (Join-Path $wwwImg 'scanify-256.png')
Save-Png $master 64 (Join-Path $wwwImg 'scanify-64.png')
Save-Png $master 32 (Join-Path $wwwImg 'favicon-32.png')
Save-Png $master 16 (Join-Path $wwwImg 'favicon-16.png')

# ICO files (PNG-compressed frames, supported by Windows Vista+ and .NET)
$allSizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
Write-Ico (Join-Path $appDir 'Assets\scanify.ico') $master $allSizes
Write-Ico (Join-Path $wwwImg 'favicon.ico') $master @(16, 32, 48)
Write-Ico (Join-Path $artifacts 'scanify.ico') $master $allSizes

$master.Dispose()
Write-Host ("Icon assets written. Font: {0} ({1}). Mark ink center: ({2:N1}, {3:N1}) of {4}x{4}; tile center: ({5:N1}, {5:N1}); ink box: {6:N1} x {7:N1}." -f $markFont.Name, $markFont.Style, $markCenterX, $markCenterY, $S, ($S / 2.0), $tb3.Width, $tb3.Height)
Write-Host "No shadows or glows. ICO sizes: $($allSizes -join ', ')"
