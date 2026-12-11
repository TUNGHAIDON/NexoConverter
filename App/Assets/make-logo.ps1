param([string]$OutPng, [string]$OutIco)
Add-Type -AssemblyName System.Drawing
$S = 1024
function P($x, $y) { New-Object System.Drawing.PointF ([single]$x, [single]$y) }

function Draw-Logo([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.InterpolationMode = 'HighQualityBicubic'
    $k = $size / 512.0
    $g.ScaleTransform($k, $k)

    # rounded purple tile (same palette as the old logo)
    $r = 112; $m = 16; $w = 512 - 2 * $m
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($m, $m, $r, $r, 180, 90); $path.AddArc($m + $w - $r, $m, $r, $r, 270, 90)
    $path.AddArc($m + $w - $r, $m + $w - $r, $r, $r, 0, 90); $path.AddArc($m, $m + $w - $r, $r, $r, 90, 90); $path.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (P 0 0), (P 512 512), ([System.Drawing.Color]::FromArgb(255, 0x93, 0x86, 0xFE)), ([System.Drawing.Color]::FromArgb(255, 0x62, 0x4E, 0xE8))
    $g.FillPath($bg, $path)

    # isometric stepped block (shape of the reference logo), drawn as white faces with tile-coloured gaps
    $ox = 14; $oy = 76; $sc = 0.90
    function Q($x, $y) { P ($ox + $x * $sc) ($oy + $y * $sc) }
    $ptA = Q 92 155; $ptB = Q 258 72; $ptC = Q 340 113; $ptE = Q 175 195; $ptF = Q 175 290; $ptD = Q 340 213
    $ptJ = Q 418 250; $ptH = Q 258 325; $ptK = Q 418 375; $ptG = Q 258 425; $ptI = Q 92 350
    $faces = @(
        @(@($ptA, $ptB, $ptC, $ptE), 255),          # tall top
        @(@($ptE, $ptC, $ptD, $ptF), 190),          # tall right
        @(@($ptF, $ptD, $ptJ, $ptH), 255),          # low top
        @(@($ptA, $ptE, $ptF, $ptH, $ptG, $ptI), 215),  # left/front
        @(@($ptH, $ptJ, $ptK, $ptG), 165)           # low right
    )
    $gap = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 0x76, 0x66, 0xF2)), 9
    $gap.LineJoin = 'Round'
    foreach ($f in $faces) {
        $pts = [System.Drawing.PointF[]]$f[0]
        $br = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb($f[1], 255, 255, 255))
        $g.FillPolygon($br, $pts)
    }
    foreach ($f in $faces) { $g.DrawPolygon($gap, [System.Drawing.PointF[]]$f[0]) }

    # convert badge sits ON the tile's top-right corner and bites it out: a transparent gap ring is cleared
    # around it, then a purple disc with two white circular arrows is drawn
    $cx = 418; $cy = 94; $R = 88; $cut = 16
    $g.CompositingMode = 'SourceCopy'
    $clear = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0, 0, 0, 0))
    $g.FillEllipse($clear, $cx - $R - $cut, $cy - $R - $cut, 2 * ($R + $cut), 2 * ($R + $cut))
    $g.CompositingMode = 'SourceOver'
    $disc = New-Object System.Drawing.Drawing2D.LinearGradientBrush (P ($cx - $R) ($cy - $R)), (P ($cx + $R) ($cy + $R)), ([System.Drawing.Color]::FromArgb(255, 0xA0, 0x93, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x58, 0x42, 0xE0))
    $g.FillEllipse($disc, $cx - $R, $cy - $R, 2 * $R, 2 * $R)
    $col = [System.Drawing.Color]::White
    $pen = New-Object System.Drawing.Pen $col, 17
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $ar = 47
    $g.DrawArc($pen, $cx - $ar, $cy - $ar, 2 * $ar, 2 * $ar, 200, 125)
    $g.DrawArc($pen, $cx - $ar, $cy - $ar, 2 * $ar, 2 * $ar, 20, 125)
    $hb = New-Object System.Drawing.SolidBrush $col
    foreach ($deg in @(325, 145)) {
        $t = $deg * [Math]::PI / 180
        $px = $cx + $ar * [Math]::Cos($t); $py = $cy + $ar * [Math]::Sin($t)
        $tx = -[Math]::Sin($t); $ty = [Math]::Cos($t)      # direction of travel (clockwise)
        $nx = [Math]::Cos($t); $ny = [Math]::Sin($t)
        $L = 30; $Wd = 23
        $tip = P ($px + $tx * $L * 0.8) ($py + $ty * $L * 0.8)
        $b1 = P ($px + $nx * $Wd - $tx * 4) ($py + $ny * $Wd - $ty * 4)
        $b2 = P ($px - $nx * $Wd - $tx * 4) ($py - $ny * $Wd - $ty * 4)
        $g.FillPolygon($hb, [System.Drawing.PointF[]]@($tip, $b1, $b2))
    }
    $g.Dispose()
    return $bmp
}

$big = Draw-Logo 512
$big.Save($OutPng, [System.Drawing.Imaging.ImageFormat]::Png)

# multi-size .ico (PNG-compressed entries)
$sizes = 256, 128, 64, 48, 32, 24, 16
$blobs = foreach ($s in $sizes) { $bm = Draw-Logo $s; $ms = New-Object System.IO.MemoryStream; $bm.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bm.Dispose(); , $ms.ToArray() }
$fs = [System.IO.File]::Create($OutIco); $bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$off = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$d); $bw.Write([byte]$d); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$blobs[$i].Length); $bw.Write([uint32]$off)
    $off += $blobs[$i].Length
}
foreach ($b in $blobs) { $bw.Write($b) }
$bw.Close()


