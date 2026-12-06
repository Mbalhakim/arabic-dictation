# Draws the video transcriber's icon (src\video.ico: a white screen with a play triangle and text lines
# on a blue circle, sizes 16-256), so its desktop shortcut looks different from the dictation app's.
# Run once:  powershell -ExecutionPolicy Bypass -File installer\make_video_icon.ps1
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$blue = [System.Drawing.Color]::FromArgb(255, 30, 110, 200)
$white = [System.Drawing.Color]::White

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($n in $sizes) {
    $b = New-Object System.Drawing.Bitmap $n, $n, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $n / 256.0
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $blue), 4 * $k, 4 * $k, 248 * $k, 248 * $k)
    # screen
    $wb = New-Object System.Drawing.SolidBrush $white
    $g.FillRectangle($wb, 56 * $k, 62 * $k, 144 * $k, 96 * $k)
    # play triangle inside the screen
    $tri = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF (112 * $k), (80 * $k)),
        (New-Object System.Drawing.PointF (112 * $k), (140 * $k)),
        (New-Object System.Drawing.PointF (158 * $k), (110 * $k)))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush $blue), $tri)
    # text lines under the screen
    $pen = New-Object System.Drawing.Pen $white, ([Math]::Max(1.5, 14 * $k))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawLine($pen, 64 * $k, 186 * $k, 192 * $k, 186 * $k)
    if ($n -ge 32) { $g.DrawLine($pen, 96 * $k, 214 * $k, 192 * $k, 214 * $k) }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $b.Dispose()
}
$fs = [System.IO.File]::Create((Join-Path $root 'src\video.ico'))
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
# preview for checking
[System.IO.File]::WriteAllBytes((Join-Path $env:TEMP 'video_icon_preview.png'), $pngs[-1])
Write-Host "Wrote src\video.ico"
