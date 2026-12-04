$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$iconPath = Join-Path $PSScriptRoot 'PortalNfse.ico'
$pngPath = Join-Path $PSScriptRoot 'PortalNfse-preview.png'
$source = [System.Drawing.Bitmap]::new(256, 256)
$graphics = [System.Drawing.Graphics]::FromImage($source)
$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$graphics.Clear([System.Drawing.Color]::Transparent)

$bg = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(7, 60, 55))
$round = [System.Drawing.Drawing2D.GraphicsPath]::new()
$round.AddArc(8, 8, 56, 56, 180, 90); $round.AddArc(192, 8, 56, 56, 270, 90)
$round.AddArc(192, 192, 56, 56, 0, 90); $round.AddArc(8, 192, 56, 56, 90, 90); $round.CloseFigure()
$graphics.FillPath($bg, $round)

$paper = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(247, 250, 249))
$graphics.FillRectangle($paper, 57, 35, 143, 184)
$fold = [System.Drawing.Point[]]@([System.Drawing.Point]::new(158, 35), [System.Drawing.Point]::new(200, 77), [System.Drawing.Point]::new(158, 77))
$foldBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(210, 232, 226))
$graphics.FillPolygon($foldBrush, $fold)

$lineBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(17, 132, 111))
foreach ($rect in @(@(82, 92, 74, 10), @(82, 120, 101, 8), @(82, 143, 88, 8), @(82, 166, 52, 8))) {
    $graphics.FillRectangle($lineBrush, $rect[0], $rect[1], $rect[2], $rect[3])
}
$badge = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(241, 180, 79))
$graphics.FillEllipse($badge, 143, 158, 87, 87)
$checkPen = [System.Drawing.Pen]::new([System.Drawing.Color]::White, 10)
$checkPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$checkPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$graphics.DrawLines($checkPen, [System.Drawing.Point[]]@([System.Drawing.Point]::new(165, 202), [System.Drawing.Point]::new(180, 216), [System.Drawing.Point]::new(208, 184)))

$source.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
$frames = @(256, 128, 64, 48, 32, 16) | ForEach-Object {
    $size = [int]$_
    $bitmap = [System.Drawing.Bitmap]::new($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.DrawImage($source, 0, 0, $size, $size)
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bitmap.Dispose()
    [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
    $stream.Dispose()
}

$output = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($output)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($frame in $frames) {
    $dimension = if ($frame.Size -eq 256) { [byte]0 } else { [byte]$frame.Size }
    $writer.Write($dimension); $writer.Write($dimension); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]$frame.Bytes.Length); $writer.Write([uint32]$offset)
    $offset += $frame.Bytes.Length
}
foreach ($frame in $frames) { $writer.Write($frame.Bytes) }
[System.IO.File]::WriteAllBytes($iconPath, $output.ToArray())
$writer.Dispose(); $output.Dispose(); $graphics.Dispose(); $source.Dispose()
Write-Output "Criado: $iconPath"
