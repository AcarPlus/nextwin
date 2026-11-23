# Renders the nextwin "pulse ring" icon (same geometry as NextWin/Assets/nextwin-icon.svg)
# to PNGs and a multi-size .ico. Small sizes use thicker strokes so they stay readable.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$root   = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'NextWin\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

function New-IconPng([int]$size) {
    $small = $size -le 32
    $ring  = if ($small) { 16 } else { 10 }
    $pulse = if ($small) { 10 } else { 6 }
    $rx    = if ($small) { 24 } else { 28 }
    $pathData = if ($small) { 'M34,66 h16 l8,-16 l12,28 l8,-12 h16' } else { 'M38,66 h12 l6,-14 l9,26 l7,-18 l4,6 h14' }

    $c = { param($hex) [System.Windows.Media.ColorConverter]::ConvertFromString($hex) }
    $bg = New-Object System.Windows.Media.LinearGradientBrush((& $c '#1B1F45'), (& $c '#0D1030'), 90)
    $accent = New-Object System.Windows.Media.LinearGradientBrush((& $c '#7C5CFF'), (& $c '#2EC5FF'), 45)
    $track = New-Object System.Windows.Media.SolidColorBrush((& $c '#14FFFFFF'))

    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $k = $size / 128.0   # computed first: in an argument list "," binds tighter than "/"
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform($k, $k)))
    $dc.DrawRoundedRectangle($bg, $null, (New-Object System.Windows.Rect(0, 0, 128, 128)), $rx, $rx)

    $trackPen = New-Object System.Windows.Media.Pen($track, $ring)
    $dc.DrawEllipse($null, $trackPen, (New-Object System.Windows.Point(64, 64)), 40, 40)

    # Arc: starts at 12 o'clock, runs clockwise 200/251.3 of the circle (~286.5 deg), like the SVG dasharray.
    $sweep = 360.0 * 200 / (2 * [math]::PI * 40)
    $rad = ($sweep - 90) * [math]::PI / 180
    $end = New-Object System.Windows.Point((64 + 40 * [math]::Cos($rad)), (64 + 40 * [math]::Sin($rad)))
    $fig = New-Object System.Windows.Media.PathFigure
    $fig.StartPoint = New-Object System.Windows.Point(64, 24)
    $seg = New-Object System.Windows.Media.ArcSegment($end, (New-Object System.Windows.Size(40, 40)), 0, ($sweep -gt 180), [System.Windows.Media.SweepDirection]::Clockwise, $true)
    $fig.Segments.Add($seg)
    $geo = New-Object System.Windows.Media.PathGeometry
    $geo.Figures.Add($fig)
    $arcPen = New-Object System.Windows.Media.Pen($accent, $ring)
    $arcPen.StartLineCap = 'Round'; $arcPen.EndLineCap = 'Round'
    $dc.DrawGeometry($null, $arcPen, $geo)

    $pulsePen = New-Object System.Windows.Media.Pen([System.Windows.Media.Brushes]::White, $pulse)
    $pulsePen.StartLineCap = 'Round'; $pulsePen.EndLineCap = 'Round'; $pulsePen.LineJoin = 'Round'
    $dc.DrawGeometry($null, $pulsePen, [System.Windows.Media.Geometry]::Parse($pathData))
    $dc.Pop()
    $dc.Close()

    $bmp = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($dv)
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object System.IO.MemoryStream
    $enc.Save($ms)
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @{}
foreach ($s in $sizes) { $pngs[$s] = New-IconPng $s }
[IO.File]::WriteAllBytes((Join-Path $assets 'nextwin-256.png'), $pngs[256])
[IO.File]::WriteAllBytes((Join-Path $assets 'nextwin-64.png'), $pngs[64])

# ICO with PNG-compressed entries (supported since Windows Vista).
$ico = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($ico)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($s in $sizes) {
    $b = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$s].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$s].Length
}
foreach ($s in $sizes) { $w.Write($pngs[$s]) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $assets 'nextwin.ico'), $ico.ToArray())
"ico: $((Get-Item (Join-Path $assets 'nextwin.ico')).Length) bytes, sizes: $($sizes -join ',')"
