# Draws src\app.ico. Only needed when the icon changes.
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-IconImage([int]$Size) {
    $bitmap = New-Object Drawing.Bitmap $Size, $Size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $canvas = [Drawing.Graphics]::FromImage($bitmap)
    $canvas.SmoothingMode = 'AntiAlias'
    $canvas.PixelOffsetMode = 'HighQuality'

    $radius = [single]($Size * 0.22)
    $edge = [single]($Size - 1)
    $shape = New-Object Drawing.Drawing2D.GraphicsPath
    $shape.AddArc(0, 0, $radius * 2, $radius * 2, 180, 90)
    $shape.AddArc($edge - $radius * 2, 0, $radius * 2, $radius * 2, 270, 90)
    $shape.AddArc($edge - $radius * 2, $edge - $radius * 2, $radius * 2, $radius * 2, 0, 90)
    $shape.AddArc(0, $edge - $radius * 2, $radius * 2, $radius * 2, 90, 90)
    $shape.CloseFigure()
    $canvas.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#242628'))), $shape)

    # A pulse line that settles down after one spike.
    $points = @(@(0.14, 0.54), @(0.32, 0.54), @(0.42, 0.26), @(0.56, 0.78), @(0.66, 0.54), @(0.86, 0.54)) |
        ForEach-Object { New-Object Drawing.PointF ([single]($_[0] * $Size)), ([single]($_[1] * $Size)) }
    $pen = New-Object Drawing.Pen ([Drawing.ColorTranslator]::FromHtml('#E76624')), ([single][Math]::Max(1.6, $Size * 0.085))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $canvas.DrawLines($pen, [Drawing.PointF[]]$points)
    $canvas.Dispose()

    $stream = New-Object IO.MemoryStream
    $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    return , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 48, 64, 128, 256
$images = @{}
foreach ($size in $sizes) { $images[$size] = New-IconImage $size }

$path = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\app.ico'
$writer = New-Object IO.BinaryWriter ([IO.File]::Create($path))
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($size in $sizes) {
    $writer.Write([byte]($size % 256)); $writer.Write([byte]($size % 256)); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$size].Length); $writer.Write([uint32]$offset)
    $offset += $images[$size].Length
}
foreach ($size in $sizes) { $writer.Write([byte[]]$images[$size]) }
$writer.Close()
Write-Host "Wrote $path"
