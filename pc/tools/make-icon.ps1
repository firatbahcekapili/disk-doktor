# Draws the Disk Doktor icon (same design as the Android launcher icon) and writes a
# multi-size .ico with PNG frames:  powershell -File make-icon.ps1 -Out ..\DiskDoktor\app.ico
param([string]$Out = (Join-Path $PSScriptRoot '..\DiskDoktor\app.ico'), [string]$Preview)
Add-Type -AssemblyName System.Drawing

function Draw([int]$n) {
    $bmp = New-Object System.Drawing.Bitmap $n, $n
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $n / 108.0

    # Rounded blue tile
    $r = 22 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $m = 4 * $s; $w = $n - 2 * $m
    $path.AddArc($m, $m, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($m + $w - 2 * $r, $m, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($m + $w - 2 * $r, $m + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($m, $m + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $n, $n), ([System.Drawing.Color]::FromArgb(255, 59, 130, 246)), ([System.Drawing.Color]::FromArgb(255, 29, 78, 216))
    $g.FillPath($grad, $path)

    # Disk with a used-space sweep and a hub
    $c = 54 * $s; $R = 30 * $s
    $soft = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, 255, 255, 255))
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.FillEllipse($soft, $c - $R, $c - $R, 2 * $R, 2 * $R)
    $g.FillPie($white, $c - $R, $c - $R, 2 * $R, 2 * $R, -90, 250)
    $hub = 9 * $s
    $g.FillEllipse($white, $c - $hub, $c - $hub, 2 * $hub, 2 * $hub)
    $dot = 3.5 * $s
    $blue = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 29, 78, 216))
    $g.FillEllipse($blue, $c - $dot, $c - $dot, 2 * $dot, 2 * $dot)
    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = foreach ($n in $sizes) {
    $bmp = Draw $n
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($Preview -and $n -eq 256) { $bmp.Save($Preview) }
    $bmp.Dispose()
    , $ms.ToArray()
}

$fs = [System.IO.File]::Create((Resolve-Path -LiteralPath (Split-Path $Out) | Join-Path -ChildPath (Split-Path $Out -Leaf)))
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]; $len = $frames[$i].Length
    $bw.Write([byte]($n % 256)); $bw.Write([byte]($n % 256))   # 256 is stored as 0
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$len); $bw.Write([uint32]$offset)
    $offset += $len
}
foreach ($f in $frames) { $bw.Write($f) }
$bw.Close()
"wrote $Out"
