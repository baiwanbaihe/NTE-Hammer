param(
    [string]$OutIco = (Join-Path $PSScriptRoot '..\assets\app.ico'),
    [string]$PreviewPng = (Join-Path $PSScriptRoot '..\build\icon-preview.png')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2.0
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-IconMaster([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)

        $s = [float]$size
        $pad = $s * 0.055
        $box = $s - 2.0 * $pad
        $radius = $box * 0.235

        # Soft ground shadow
        $shadowPath = New-RoundedRectPath $pad ($pad + $s * 0.015) $box $box $radius
        $shadowBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(36, 5, 10, 22))
        $g.FillPath($shadowBrush, $shadowPath)
        $shadowBrush.Dispose()
        $shadowPath.Dispose()

        # Deep obsidian-navy squircle background
        $basePath = New-RoundedRectPath $pad $pad $box $box $radius
        $bgGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            [System.Drawing.PointF]::new($pad, $pad),
            [System.Drawing.PointF]::new($pad, $pad + $box),
            [System.Drawing.Color]::FromArgb(255, 24, 34, 54),
            [System.Drawing.Color]::FromArgb(255, 11, 15, 24)
        )
        $g.FillPath($bgGrad, $basePath)
        $bgGrad.Dispose()

        $clipState = $g.Save()
        $g.SetClip($basePath)

        # Ambient sapphire top glow
        $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
        $glowPath.AddEllipse($s * 0.08, -$s * 0.16, $s * 0.84, $s * 0.72)
        $glowBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
        $glowBrush.CenterColor = [System.Drawing.Color]::FromArgb(64, 32, 130, 255)
        $glowBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 32, 130, 255))
        $g.FillPath($glowBrush, $glowPath)
        $glowBrush.Dispose()
        $glowPath.Dispose()

        # Subtle warm gold reflection beneath gavel
        $warmPath = New-Object System.Drawing.Drawing2D.GraphicsPath
        $warmPath.AddEllipse($s * 0.14, $s * 0.50, $s * 0.68, $s * 0.44)
        $warmBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($warmPath)
        $warmBrush.CenterColor = [System.Drawing.Color]::FromArgb(38, 240, 192, 98)
        $warmBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 240, 192, 98))
        $g.FillPath($warmBrush, $warmPath)
        $warmBrush.Dispose()
        $warmPath.Dispose()

        # Centered sound block at bottom
        $blockW = $s * 0.46
        $blockH = $s * 0.082
        $blockX = $s * 0.18
        $blockY = $s * 0.735
        $blockPath = New-RoundedRectPath $blockX $blockY $blockW $blockH ($blockH * 0.48)
        $blockGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            [System.Drawing.PointF]::new($blockX, $blockY),
            [System.Drawing.PointF]::new($blockX, $blockY + $blockH),
            [System.Drawing.Color]::FromArgb(255, 250, 228, 168),
            [System.Drawing.Color]::FromArgb(255, 196, 146, 62)
        )
        $g.FillPath($blockGrad, $blockPath)
        $blockGrad.Dispose()
        $blockPath.Dispose()

        # Crisp top sheen on sound block
        $sheenPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(120, 255, 252, 236), [Math]::Max(1.0, $s * 0.008))
        $g.DrawLine($sheenPen, $blockX + $s * 0.04, $blockY + $s * 0.012, $blockX + $blockW - $s * 0.04, $blockY + $s * 0.012)
        $sheenPen.Dispose()

        # Subtle dual accent spark lines right at impact zone
        $sparkPen1 = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220, 86, 178, 255), [Math]::Max(1.5, $s * 0.020))
        $sparkPen1.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $sparkPen1.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $g.DrawLine($sparkPen1, $s * 0.255, $s * 0.665, $s * 0.305, $s * 0.692)
        $g.DrawLine($sparkPen1, $s * 0.220, $s * 0.612, $s * 0.268, $s * 0.625)
        $sparkPen1.Dispose()

        # Classic balanced auction gavel (head upper-left, handle lower-right)
        $gavelState = $g.Save()
        $g.TranslateTransform($s * 0.48, $s * 0.44)
        $g.RotateTransform(34.0)

        # Handle extending down-right
        $handleW = $s * 0.37
        $handleH = $s * 0.068
        $handlePath = New-RoundedRectPath ($s * 0.02) (-$handleH / 2.0) $handleW $handleH ($handleH * 0.48)
        $handleGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            [System.Drawing.PointF]::new(0, -$handleH / 2.0),
            [System.Drawing.PointF]::new(0, $handleH / 2.0),
            [System.Drawing.Color]::FromArgb(255, 245, 248, 255),
            [System.Drawing.Color]::FromArgb(255, 168, 180, 200)
        )
        $g.FillPath($handleGrad, $handlePath)
        $handleGrad.Dispose()
        $handlePath.Dispose()

        # Gavel head body
        $headW = $s * 0.185
        $headH = $s * 0.325
        $headX = -$headW * 0.56
        $headY = -$headH / 2.0
        $headPath = New-RoundedRectPath $headX $headY $headW $headH ($s * 0.030)
        $headGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            [System.Drawing.PointF]::new($headX, $headY),
            [System.Drawing.PointF]::new($headX + $headW, $headY + $headH),
            [System.Drawing.Color]::FromArgb(255, 255, 239, 186),
            [System.Drawing.Color]::FromArgb(255, 204, 148, 54)
        )
        $g.FillPath($headGrad, $headPath)
        $headGrad.Dispose()
        $headPath.Dispose()

        # Sculpted metallic end-caps
        $capW = $headW * 1.18
        $capH = $s * 0.056
        $capX = $headX - ($capW - $headW) / 2.0
        $capGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            [System.Drawing.PointF]::new($capX, 0),
            [System.Drawing.PointF]::new($capX + $capW, 0),
            [System.Drawing.Color]::FromArgb(255, 255, 248, 224),
            [System.Drawing.Color]::FromArgb(255, 218, 166, 72)
        )
        $topCap = New-RoundedRectPath $capX ($headY - $capH * 0.28) $capW $capH ($capH * 0.44)
        $botCap = New-RoundedRectPath $capX ($headY + $headH - $capH * 0.72) $capW $capH ($capH * 0.44)
        $g.FillPath($capGrad, $topCap)
        $g.FillPath($capGrad, $botCap)
        $topCap.Dispose()
        $botCap.Dispose()
        $capGrad.Dispose()

        $g.Restore($gavelState)

        # Razor-thin glass bezel highlight
        $innerRect = New-RoundedRectPath ($pad + $s * 0.006) ($pad + $s * 0.006) ($box - $s * 0.012) ($box - $s * 0.012) ($radius - $s * 0.005)
        $rimGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            [System.Drawing.PointF]::new(0, $pad),
            [System.Drawing.PointF]::new(0, $pad + $box),
            [System.Drawing.Color]::FromArgb(72, 255, 255, 255),
            [System.Drawing.Color]::FromArgb(14, 255, 255, 255)
        )
        $rimPen = New-Object System.Drawing.Pen($rimGrad, [Math]::Max(1.0, $s * 0.007))
        $g.DrawPath($rimPen, $innerRect)
        $rimPen.Dispose()
        $rimGrad.Dispose()
        $innerRect.Dispose()

        $g.Restore($clipState)
        $basePath.Dispose()
    } finally {
        $g.Dispose()
    }
    return $bmp
}

function Resize-Bitmap([System.Drawing.Bitmap]$src, [int]$targetSize) {
    $dst = New-Object System.Drawing.Bitmap($targetSize, $targetSize, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($dst)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.DrawImage($src, 0, 0, $targetSize, $targetSize)
    } finally {
        $g.Dispose()
    }
    return $dst
}

New-Item -ItemType Directory -Path (Split-Path -Parent $OutIco), (Split-Path -Parent $PreviewPng) -Force | Out-Null

$master = Render-IconMaster 512
try {
    $preview = Resize-Bitmap $master 256
    try {
        $preview.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $preview.Dispose()
    }

    $sizes = @(16, 24, 32, 48, 64, 128, 256)
    $frames = New-Object System.Collections.Generic.List[object]
    foreach ($sz in $sizes) {
        $scaled = Resize-Bitmap $master $sz
        try {
            $ms = New-Object System.IO.MemoryStream
            $scaled.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            $frames.Add([PSCustomObject]@{ Size = $sz; Bytes = $ms.ToArray() })
            $ms.Dispose()
        } finally {
            $scaled.Dispose()
        }
    }

    $fs = [System.IO.File]::Create($OutIco)
    $bw = New-Object System.IO.BinaryWriter($fs)
    try {
        $bw.Write([UInt16]0)
        $bw.Write([UInt16]1)
        $bw.Write([UInt16]$frames.Count)

        $offset = 6 + 16 * $frames.Count
        foreach ($f in $frames) {
            $dim = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
            $bw.Write($dim)
            $bw.Write($dim)
            $bw.Write([byte]0)
            $bw.Write([byte]0)
            $bw.Write([UInt16]1)
            $bw.Write([UInt16]32)
            $bw.Write([UInt32]$f.Bytes.Length)
            $bw.Write([UInt32]$offset)
            $offset += $f.Bytes.Length
        }
        foreach ($f in $frames) {
            $bw.Write($f.Bytes)
        }
    } finally {
        $bw.Dispose()
        $fs.Dispose()
    }
    Write-Host ("Generated icon: {0} ({1:N0} bytes)" -f $OutIco, (Get-Item $OutIco).Length)
} finally {
    $master.Dispose()
}
