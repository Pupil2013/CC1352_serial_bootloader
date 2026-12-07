param([string]$OutIco, [string]$PreviewPng)
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Draw-Icon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # 背景：蓝→青渐变圆角方块
    $m = [Math]::Max(1, 8 * $s)
    $bg = New-RoundRect $m $m ($size - 2 * $m) ($size - 2 * $m) (52 * $s)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(29, 78, 216)), ([System.Drawing.Color]::FromArgb(6, 182, 212)), 45.0
    $g.FillPath($brush, $bg)
    if ($size -ge 48) {
        # 顶部高光
        $hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(60, 255, 255, 255)), ([System.Drawing.Color]::FromArgb(0, 255, 255, 255)), 90.0
        $g.FillPath($hl, $bg)
    }

    $white = [System.Drawing.Color]::White
    # 芯片引脚
    $pinCount = if ($size -ge 48) { 4 } elseif ($size -ge 24) { 3 } else { 2 }
    $chipX = 64 * $s; $chipW = 128 * $s
    $pinLen = 22 * $s
    $pinW = [Math]::Max(1.5, 12 * $s)
    $pinPen = New-Object System.Drawing.Pen $white, $pinW
    $pinPen.StartCap = 'Round'; $pinPen.EndCap = 'Round'
    for ($i = 0; $i -lt $pinCount; $i++) {
        $o = $chipX + $chipW * ($i + 1) / ($pinCount + 1)
        $g.DrawLine($pinPen, $o, $chipX - $pinLen, $o, $chipX - 4 * $s)
        $g.DrawLine($pinPen, $o, $chipX + $chipW + 4 * $s, $o, $chipX + $chipW + $pinLen)
        $g.DrawLine($pinPen, $chipX - $pinLen, $o, $chipX - 4 * $s, $o)
        $g.DrawLine($pinPen, $chipX + $chipW + 4 * $s, $o, $chipX + $chipW + $pinLen, $o)
    }

    # 芯片本体（白色圆角方块）
    $chip = New-RoundRect $chipX $chipX $chipW $chipW (18 * $s)
    $g.FillPath((New-Object System.Drawing.SolidBrush $white), $chip)

    # 下载箭头（深蓝）
    $ac = [System.Drawing.Color]::FromArgb(30, 64, 175)
    $cx = 128 * $s
    $shaftW = [Math]::Max(2, 22 * $s)
    $arrowPen = New-Object System.Drawing.Pen $ac, $shaftW
    $arrowPen.StartCap = 'Round'
    $g.DrawLine($arrowPen, $cx, 86 * $s, $cx, 136 * $s)
    $head = @(
        (New-Object System.Drawing.PointF ($cx - 36 * $s), (122 * $s)),
        (New-Object System.Drawing.PointF ($cx + 36 * $s), (122 * $s)),
        (New-Object System.Drawing.PointF $cx, (164 * $s))
    )
    $g.FillPolygon((New-Object System.Drawing.SolidBrush $ac), $head)
    # 底座横线
    $basePen = New-Object System.Drawing.Pen $ac, ([Math]::Max(2, 14 * $s))
    $basePen.StartCap = 'Round'; $basePen.EndCap = 'Round'
    $g.DrawLine($basePen, $cx - 38 * $s, 176 * $s, $cx + 38 * $s, 176 * $s)

    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($sz in $sizes) {
    $b = Draw-Icon $sz
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($sz -eq 256 -and $PreviewPng) { $b.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose()
    , $ms.ToArray()
}

# 写 ICO：头 + 目录 + PNG 数据
$fs = [System.IO.File]::Create($OutIco)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$pngs[$i].Length); $w.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"written $OutIco ($offset bytes)"
