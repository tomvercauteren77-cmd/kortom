param([string]$Src, [string]$OutIco, [string]$OutPng)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$img = [System.Drawing.Bitmap]::FromFile($Src)
$bg = $img.GetPixel(5, 5)
function Test-Bg($c) { [Math]::Abs($c.R - $bg.R) + [Math]::Abs($c.G - $bg.G) + [Math]::Abs($c.B - $bg.B) -lt 40 }
# rand van het afgeronde vierkant: midden van elke zijde aftasten
$w = $img.Width; $h = $img.Height; $my = [int]($h / 2); $mx = [int]($w / 2)
$left = 0; while (Test-Bg $img.GetPixel($left, $my)) { $left++ }
$right = $w - 1; while (Test-Bg $img.GetPixel($right, $my)) { $right-- }
$top = 0; while (Test-Bg $img.GetPixel($mx, $top)) { $top++ }
$bottom = $h - 1; while (Test-Bg $img.GetPixel($mx, $bottom)) { $bottom-- }
# hoekstraal: op de bovenste rij waar de rand recht begint
$y = $top + 2; $x = $left; while (Test-Bg $img.GetPixel($x, $y)) { $x++ }
$o = $x - $left; $k = 2; $r = [int][Math]::Ceiling(($o + $k) + [Math]::Sqrt(2 * $o * $k)) + 2
$size = [Math]::Max($right - $left + 1, $bottom - $top + 1)
$inset = 4; $left += $inset; $top += $inset; $size -= 2 * $inset; $r -= $inset
"rand: x $left-$right, y $top-$bottom, grootte $size, hoekstraal ~$r"
# uitsnijden met transparante hoeken (afgeronde rechthoek, anti-aliased)
$crop = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($crop)
$g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
$g.Clear([System.Drawing.Color]::Transparent)
$path = New-Object System.Drawing.Drawing2D.GraphicsPath
$d = [single]($r * 2); $s = [single]$size
$path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($s - $d, 0, $d, $d, 270, 90)
$path.AddArc($s - $d, $s - $d, $d, $d, 0, 90); $path.AddArc(0, $s - $d, $d, $d, 90, 90); $path.CloseFigure()
$brush = New-Object System.Drawing.TextureBrush $img, (New-Object System.Drawing.Rectangle $left, $top, $size, $size)
$g.FillPath($brush, $path)
$g.Dispose()
$crop.Save($OutPng, [System.Drawing.Imaging.ImageFormat]::Png)
# ico met png-beelden in meerdere maten
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$pngs = foreach ($n in $sizes) {
    $b = New-Object System.Drawing.Bitmap $n, $n, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $gg = [System.Drawing.Graphics]::FromImage($b)
    $gg.InterpolationMode = 'HighQualityBicubic'; $gg.SmoothingMode = 'AntiAlias'; $gg.PixelOffsetMode = 'HighQuality'
    $gg.DrawImage($crop, 0, 0, $n, $n); $gg.Dispose()
    $ms = New-Object IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , $ms.ToArray()
}
$out = New-Object IO.MemoryStream; $bw = New-Object IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]; $dim = if ($n -ge 256) { 0 } else { $n }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Flush(); [IO.File]::WriteAllBytes($OutIco, $out.ToArray())
$crop.Dispose(); $img.Dispose()
"ico: $OutIco ({0:N0} bytes, {1} maten)" -f (Get-Item $OutIco).Length, $sizes.Count
