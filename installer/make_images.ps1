# Draws the app icon (src\app.ico: white microphone on a green circle, sizes 16-256) and the installer's
# side banner and small corner picture (installer\wizard*.bmp). Uses Windows' own System.Drawing.
# Run once:  powershell -ExecutionPolicy Bypass -File installer\make_images.ps1
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$green = [System.Drawing.Color]::FromArgb(255, 40, 160, 70)
$dark = [System.Drawing.Color]::FromArgb(255, 20, 110, 50)

# Microphone of width/height ~ $n centred at ($cx, $cy), in $color.
function Draw-Mic($g, [double]$cx, [double]$cy, [double]$n, $color) {
    $k = $n / 256.0
    $ox = $cx - 128 * $k; $oy = $cy - 128 * $k
    $brush = New-Object System.Drawing.SolidBrush $color
    $w = 64 * $k; $h = 110 * $k; $x = $ox + 128 * $k - $w / 2; $y = $oy + 42 * $k
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, $w, $w, 180, 180)
    $p.AddArc($x, $y + $h - $w, $w, $w, 0, 180)
    $p.CloseFigure()
    $g.FillPath($brush, $p)
    $pen = New-Object System.Drawing.Pen $color, ([Math]::Max(1.5, 14 * $k))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawArc($pen, $ox + 76 * $k, $oy + 80 * $k, 104 * $k, 104 * $k, 0, 180)
    $g.DrawLine($pen, $ox + 128 * $k, $oy + 184 * $k, $ox + 128 * $k, $oy + 210 * $k)
    $g.DrawLine($pen, $ox + 96 * $k, $oy + 212 * $k, $ox + 160 * $k, $oy + 212 * $k)
}

function New-Canvas($w, $h) {
    $b = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'
    return $b, $g
}

# ---- icon
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($n in $sizes) {
    $b, $g = New-Canvas $n $n
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $n / 256.0
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $green), 4 * $k, 4 * $k, 248 * $k, 248 * $k)
    Draw-Mic $g ($n / 2) ($n / 2) $n ([System.Drawing.Color]::White)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $b.Dispose()
}
$fs = [System.IO.File]::Create((Join-Path $root 'src\app.ico'))
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]; $d = if ($n -ge 256) { 0 } else { $n }
    $bw.Write([byte]$d); $bw.Write([byte]$d); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $bw.Write($png) }
$bw.Close()

# ---- side banner (welcome and finish pages); 2x size so it stays sharp on high-DPI screens
foreach ($scale in 1, 2) {
    $w = 164 * $scale; $h = 314 * $scale
    $b, $g = New-Canvas $w $h
    $rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
    $lg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $green, $dark, 90
    $g.FillRectangle($lg, $rect)
    $c = 120 * $scale
    $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(60, 255, 255, 255))), ($w - $c) / 2, 70 * $scale, $c, $c)
    Draw-Mic $g ($w / 2) (70 * $scale + $c / 2) ($c * 0.95) ([System.Drawing.Color]::White)
    $g.Dispose()
    $out = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g2 = [System.Drawing.Graphics]::FromImage($out); $g2.DrawImage($b, 0, 0, $w, $h); $g2.Dispose()
    $name = if ($scale -eq 1) { 'wizard.bmp' } else { 'wizard_2x.bmp' }
    $out.Save((Join-Path $PSScriptRoot $name), [System.Drawing.Imaging.ImageFormat]::Bmp)
}

# ---- small picture (top corner of the other pages)
foreach ($scale in 1, 2) {
    $n = 55 * $scale
    $b, $g = New-Canvas $n $n
    $g.Clear([System.Drawing.Color]::White)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $green), 2 * $scale, 2 * $scale, $n - 4 * $scale, $n - 4 * $scale)
    Draw-Mic $g ($n / 2) ($n / 2) ($n - 4 * $scale) ([System.Drawing.Color]::White)
    $g.Dispose()
    $out = New-Object System.Drawing.Bitmap $n, $n, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g2 = [System.Drawing.Graphics]::FromImage($out); $g2.Clear([System.Drawing.Color]::White); $g2.DrawImage($b, 0, 0); $g2.Dispose()
    $name = if ($scale -eq 1) { 'wizard_small.bmp' } else { 'wizard_small_2x.bmp' }
    $out.Save((Join-Path $PSScriptRoot $name), [System.Drawing.Imaging.ImageFormat]::Bmp)
}
"images done"
