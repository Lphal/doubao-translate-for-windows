# 由 Mac 版的应用图标（1024×1024 PNG）生成 Windows 多尺寸图标。
# macOS 图标规范要求图形四周留透明边距；Windows 图标需要铺满画布，
# 所以先按 alpha 求可见内容的包围盒裁掉透明边再缩放，否则显示出来会偏小。
# 小尺寸写成未压缩的 32 位位图（旧版外壳组件兼容性最好），大尺寸写成 PNG。
param(
    [string]$Source = "$PSScriptRoot\icons\icon_1024.png",
    [string]$Output = "$PSScriptRoot\..\Sources\DoubaoTranslate\Assets\app.ico"
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Get-OpaqueBounds([System.Drawing.Bitmap] $bitmap) {
    $full = New-Object System.Drawing.Rectangle 0, 0, $bitmap.Width, $bitmap.Height
    $lock = $bitmap.LockBits($full, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $minX = $bitmap.Width
    $minY = $bitmap.Height
    $maxX = -1
    $maxY = -1
    try {
        $stride = $lock.Stride
        $bytes = New-Object byte[] -ArgumentList ($stride * $bitmap.Height)
        [System.Runtime.InteropServices.Marshal]::Copy($lock.Scan0, $bytes, 0, $bytes.Length)
        for ($y = 0; $y -lt $bitmap.Height; $y++) {
            $row = $y * $stride
            for ($x = 0; $x -lt $bitmap.Width; $x++) {
                if ($bytes[$row + $x * 4 + 3] -gt 8) {
                    if ($x -lt $minX) { $minX = $x }
                    if ($x -gt $maxX) { $maxX = $x }
                    if ($y -lt $minY) { $minY = $y }
                    if ($y -gt $maxY) { $maxY = $y }
                }
            }
        }
    }
    finally {
        $bitmap.UnlockBits($lock)
    }
    if ($maxX -lt 0) {
        return $full
    }
    return New-Object System.Drawing.Rectangle -ArgumentList $minX, $minY, ($maxX - $minX + 1), ($maxY - $minY + 1)
}

function Get-PngBytes([System.Drawing.Bitmap] $bitmap) {
    $memory = New-Object System.IO.MemoryStream
    $bitmap.Save($memory, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $memory.ToArray()
    $memory.Dispose()
    return , $bytes
}

function Get-DibBytes([System.Drawing.Bitmap] $bitmap) {
    $width = $bitmap.Width
    $height = $bitmap.Height
    $memory = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter -ArgumentList (, $memory)
    # BITMAPINFOHEADER：高度写成两倍，表示像素数据后面还跟了一幅 AND 掩码。
    $writer.Write([uint32]40)
    $writer.Write([int32]$width)
    $writer.Write([int32]($height * 2))
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]0)
    $writer.Write([uint32]($width * $height * 4))
    $writer.Write([int32]0)
    $writer.Write([int32]0)
    $writer.Write([uint32]0)
    $writer.Write([uint32]0)
    # 像素数据自下而上、BGRA 顺序。
    for ($y = $height - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $width; $x++) {
            $color = $bitmap.GetPixel($x, $y)
            $writer.Write([byte]$color.B)
            $writer.Write([byte]$color.G)
            $writer.Write([byte]$color.R)
            $writer.Write([byte]$color.A)
        }
    }
    # 32 位图标自带 alpha 通道，AND 掩码全部填 0。
    $maskRowBytes = [int]([math]::Ceiling($width / 32.0) * 4)
    $writer.Write((New-Object byte[] -ArgumentList ($maskRowBytes * $height)))
    $writer.Flush()
    $bytes = $memory.ToArray()
    $writer.Dispose()
    $memory.Dispose()
    return , $bytes
}

# 16 / 20 / 24 / 32 / 40 / 48 覆盖 100%~250% 缩放下的标题栏、任务栏与列表图标；
# 64 / 128 / 256 供资源管理器的大图标与切换器使用。
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngThreshold = 48

$sourceImage = [System.Drawing.Image]::FromFile($Source)
$sourceBitmap = New-Object System.Drawing.Bitmap -ArgumentList $sourceImage
try {
    $contentBounds = Get-OpaqueBounds $sourceBitmap
    Write-Output "原始尺寸 $($sourceImage.Width)x$($sourceImage.Height)，可见内容 $($contentBounds.X),$($contentBounds.Y) $($contentBounds.Width)x$($contentBounds.Height)"

    # 保持长宽比铺满画布（内容本身是方形，差异可忽略）。
    $contentSize = [math]::Max($contentBounds.Width, $contentBounds.Height)
    $offsetX = [int](($contentSize - $contentBounds.Width) / 2)
    $offsetY = [int](($contentSize - $contentBounds.Height) / 2)

    $entries = @()
    foreach ($size in $sizes) {
        $bitmap = New-Object System.Drawing.Bitmap -ArgumentList $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $destination = New-Object System.Drawing.Rectangle -ArgumentList 0, 0, $size, $size
        $graphics.DrawImage(
            $sourceBitmap,
            $destination,
            ($contentBounds.X - $offsetX),
            ($contentBounds.Y - $offsetY),
            $contentSize,
            $contentSize,
            [System.Drawing.GraphicsUnit]::Pixel)
        $graphics.Dispose()

        $bytes = if ($size -le $pngThreshold) { Get-DibBytes $bitmap } else { Get-PngBytes $bitmap }
        $entries += , @($size, $bytes)
        $bitmap.Dispose()
    }
}
finally {
    $sourceBitmap.Dispose()
    $sourceImage.Dispose()
}

# ICONDIR + ICONDIRENTRY[] + 各尺寸的图像数据
$stream = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter -ArgumentList (, $stream)
$writer.Write([uint16]0)                 # reserved
$writer.Write([uint16]1)                 # type: icon
$writer.Write([uint16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($entry in $entries) {
    $size = [int]$entry[0]
    $bytes = [byte[]]$entry[1]
    $dimension = if ($size -ge 256) { 0 } else { $size }
    $writer.Write([byte]$dimension)      # width（256 记作 0）
    $writer.Write([byte]$dimension)      # height
    $writer.Write([byte]0)               # colors
    $writer.Write([byte]0)               # reserved
    $writer.Write([uint16]1)             # planes
    $writer.Write([uint16]32)            # bits per pixel
    $writer.Write([uint32]$bytes.Length)
    $writer.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($entry in $entries) {
    $writer.Write([byte[]]$entry[1])
}
$writer.Flush()

$outputPath = [System.IO.Path]::GetFullPath($Output)
[System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($outputPath)) | Out-Null
[System.IO.File]::WriteAllBytes($outputPath, $stream.ToArray())
$writer.Dispose()
$stream.Dispose()
Write-Output "已生成 $outputPath（$($entries.Count) 个尺寸）"
