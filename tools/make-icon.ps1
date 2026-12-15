# Generates assets/app.ico (SD card with a check mark) at several sizes.
# Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $root 'assets'
New-Item -ItemType Directory -Force $outDir | Out-Null

function New-CardBitmap([int]$s) {
    $bmp = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([Drawing.Color]::Transparent)
    $u = $s / 64.0

    # Card body: rounded rectangle with a cut top-right corner
    $l = 11 * $u; $t = 4 * $u; $r = 53 * $u; $b = 60 * $u; $cut = 13 * $u; $rad = 5 * $u
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc($l, $t, 2 * $rad, 2 * $rad, 180, 90)
    $p.AddLine($l + $rad, $t, $r - $cut, $t)
    $p.AddLine($r - $cut, $t, $r, $t + $cut)
    $p.AddLine($r, $t + $cut, $r, $b - $rad)
    $p.AddArc($r - 2 * $rad, $b - 2 * $rad, 2 * $rad, 2 * $rad, 0, 90)
    $p.AddArc($l, $b - 2 * $rad, 2 * $rad, 2 * $rad, 90, 90)
    $p.CloseFigure()
    $rect = New-Object Drawing.RectangleF $l, $t, ($r - $l), ($b - $t)
    $body = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(255, 43, 125, 245)), ([Drawing.Color]::FromArgb(255, 20, 78, 180)), 90.0
    $g.FillPath($body, $p)

    # Gold contacts
    $gold = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 247, 201, 72))
    if ($s -ge 24) {
        for ($i = 0; $i -lt 5; $i++) {
            $g.FillRectangle($gold, (16 + $i * 5.4) * $u, 8 * $u, 3.2 * $u, 11 * $u)
        }
    } else {
        $g.FillRectangle($gold, 16 * $u, 8 * $u, 24 * $u, 9 * $u)
    }

    # White badge with check mark
    $white = New-Object Drawing.SolidBrush ([Drawing.Color]::White)
    $g.FillEllipse($white, 19 * $u, 27 * $u, 26 * $u, 26 * $u)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 22, 163, 74)), ([single](4.2 * $u))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $pts = [Drawing.PointF[]]@(
        (New-Object Drawing.PointF (25.5 * $u), (40.5 * $u)),
        (New-Object Drawing.PointF (30.5 * $u), (45.5 * $u)),
        (New-Object Drawing.PointF (39 * $u), (35 * $u)))
    $g.DrawLines($pen, $pts)
    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $bmp = New-CardBitmap $s
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $bmp.Save((Join-Path $outDir 'app-256.png'), [Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    , $ms.ToArray()
}

# ICO container with PNG-compressed entries
$ico = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $ico
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $w.Write($png) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $outDir 'app.ico'), $ico.ToArray())
"wrote $(Join-Path $outDir 'app.ico') ($($ico.Length) bytes)"
