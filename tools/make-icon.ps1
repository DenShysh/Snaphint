# Generates src/Snaphint/Assets/snaphint.ico (and PNG previews) for Snaphint.
# Run: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\src\Snaphint\Assets'),
    [string]$PreviewDir = (Join-Path $PSScriptRoot 'icon-preview')
)

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir, $PreviewDir | Out-Null

$red   = [Drawing.Color]::FromArgb(255, 229, 72, 77)
$dark  = [Drawing.Color]::FromArgb(255, 160, 30, 40)
$white = [Drawing.Color]::White

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function Draw-Icon([int]$s) {
    $bmp = New-Object Drawing.Bitmap($s, $s, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([Drawing.Color]::Transparent)
    $k = $s / 32.0
    $g.ScaleTransform($k, $k)
    $small = $s -lt 24

    # Background: red rounded square with a thin darker rim (visible on light and dark taskbars)
    $bg = New-RoundRect 0.5 0.5 31 31 7
    $g.FillPath((New-Object Drawing.SolidBrush $red), $bg)
    $g.DrawPath((New-Object Drawing.Pen($dark, 1)), $bg)

    # Viewfinder corners (the "shot")
    $cw = if ($small) { 3.0 } else { 2.6 }
    $pen = New-Object Drawing.Pen($white, $cw)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $a = 5.5; $b = 26.5; $l = 6
    $g.DrawLines($pen, [Drawing.PointF[]]@((New-Object Drawing.PointF($a, ($a + $l))), (New-Object Drawing.PointF($a, $a)), (New-Object Drawing.PointF(($a + $l), $a))))
    $g.DrawLines($pen, [Drawing.PointF[]]@((New-Object Drawing.PointF(($b - $l), $a)), (New-Object Drawing.PointF($b, $a)), (New-Object Drawing.PointF($b, ($a + $l)))))
    $g.DrawLines($pen, [Drawing.PointF[]]@((New-Object Drawing.PointF($a, ($b - $l))), (New-Object Drawing.PointF($a, $b)), (New-Object Drawing.PointF(($a + $l), $b))))
    $g.DrawLines($pen, [Drawing.PointF[]]@((New-Object Drawing.PointF(($b - $l), $b)), (New-Object Drawing.PointF($b, $b)), (New-Object Drawing.PointF($b, ($b - $l)))))

    # The bug
    $wb = New-Object Drawing.SolidBrush $white
    if (-not $small) {
        $leg = New-Object Drawing.Pen($white, 1.5)
        $leg.StartCap = 'Round'; $leg.EndCap = 'Round'
        foreach ($y in 15.5, 18.5, 21.5) {
            $dy = ($y - 18.5) * 0.6
            $g.DrawLine($leg, 16, $y, 10.5, ($y + $dy))
            $g.DrawLine($leg, 16, $y, 21.5, ($y + $dy))
        }
        $g.DrawLine($leg, 15, 11, 13, 8.5)
        $g.DrawLine($leg, 17, 11, 19, 8.5)
    }
    $g.FillEllipse($wb, 12.0, 13.0, 8.0, 10.5)   # body
    $g.FillEllipse($wb, 13.5, 9.8, 5.0, 4.4)     # head
    $split = New-Object Drawing.Pen($red, $(if ($small) { 1.4 } else { 1.0 }))
    $g.DrawLine($split, 16, 14.6, 16, 22.6)      # wing split

    $g.Dispose()
    $bmp
}

function Get-DibBytes([Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $ms = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter($ms)
    $w.Write([int]40); $w.Write([int]$s); $w.Write([int]($s * 2))
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]0)
    $w.Write([int]($s * $s * 4)); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskRow * $s)))
    $w.Flush()
    , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = @()
foreach ($s in $sizes) {
    $bmp = Draw-Icon $s
    if ($s -eq 256) {
        $ms = New-Object IO.MemoryStream
        $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
        $images += , $ms.ToArray()
    } else {
        $images += , (Get-DibBytes $bmp)
    }
    $bmp.Save((Join-Path $PreviewDir "preview-$s.png"), [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter($out)
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$images[$i].Length); $w.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write([byte[]]$img) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $OutDir 'snaphint.ico'), $out.ToArray())
"Wrote $(Join-Path $OutDir 'snaphint.ico')"
