# Draws Sweep's icon (a broom on a green rounded square) and writes src\sweep.ico with PNG frames.
# Everything is drawn from shapes here, so the icon carries no font or third-party artwork.
Add-Type -AssemblyName System.Drawing
$dst = Join-Path $PSScriptRoot 'src\sweep.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'

    # Rounded square with a green-to-teal gradient.
    $r = [math]::Max(3, [int]($s * 0.24)); $d = $r * 2; $w = $s - 1
    $bg = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bg.AddArc(0, 0, $d, $d, 180, 90); $bg.AddArc($w - $d, 0, $d, $d, 270, 90)
    $bg.AddArc($w - $d, $w - $d, $d, $d, 0, 90); $bg.AddArc(0, $w - $d, $d, $d, 90, 90); $bg.CloseFigure()
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.Point]::new(0, 0)), ([System.Drawing.Point]::new($s, $s)), ([System.Drawing.Color]::FromArgb(255, 52, 211, 153)), ([System.Drawing.Color]::FromArgb(255, 14, 116, 144))
    $g.FillPath($grad, $bg)

    # The broom, drawn in a 100-unit box and tilted 40 degrees: a handle, a band, and a fanned head with bristle gaps.
    # The tilted broom spans about 77 x 84 units around (-5.5, 4); scale it to ~65% of the square and centre it.
    $k = $s * 0.78 / 100.0
    $g.TranslateTransform([single]($s * 0.543), [single]($s * 0.469)); $g.RotateTransform(40); $g.ScaleTransform([single]$k, [single]$k)
    $white = [System.Drawing.Brushes]::White
    $g.FillRectangle($white, -4.5, -46, 9, 44)                    # handle
    $band = New-Object System.Drawing.Drawing2D.GraphicsPath
    $band.AddRectangle((New-Object System.Drawing.RectangleF -11, -6, 22, 9)); $g.FillPath($white, $band)
    $head = New-Object System.Drawing.Drawing2D.GraphicsPath
    $head.AddPolygon([System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(-12, 5), [System.Drawing.PointF]::new(12, 5),
        [System.Drawing.PointF]::new(24, 40), [System.Drawing.PointF]::new(-24, 40)))
    $g.FillPath($white, $head)
    if ($s -ge 32) {
        # Bristle gaps, in the background colour, only where there are enough pixels to show them.
        $gap = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 22, 150, 140)), ([single][math]::Max(2.2, 1.4 / $k))
        foreach ($x in -12, 0, 12) { $g.DrawLine($gap, [single]($x * 0.55), 16, [single]$x, 41) }
        $gap.Dispose()
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream; $bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $b = $pngs[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$b.Length); $bw.Write([uint32]$offset); $offset += $b.Length
}
foreach ($b in $pngs) { $bw.Write($b) }
$bw.Flush(); [IO.File]::WriteAllBytes($dst, $out.ToArray())
# Also save the 256 px frame as a PNG for the README and the interactive page.
$png = Join-Path $PSScriptRoot 'docs\images\icon.png'
New-Item -ItemType Directory -Force (Split-Path $png) | Out-Null
[IO.File]::WriteAllBytes($png, $pngs[-1])
"wrote $dst and $png"
