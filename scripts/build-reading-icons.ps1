[CmdletBinding()]
param()

# Rasterize the same native vector at every actual Windows icon size.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'src\LightTranslate.App\Assets'
$inputFile = Join-Path $root 'assets\brand\folio-mark.xaml'
$master = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText($inputFile))
$master.Freeze()

function Get-WindowsIconFrame {
    param([int]$Size, [bool]$Paused)
    $visual = [Windows.Media.DrawingVisual]::new()
    [Windows.Media.RenderOptions]::SetBitmapScalingMode($visual, [Windows.Media.BitmapScalingMode]::HighQuality)
    $drawing = $visual.RenderOpen()
    $drawing.PushTransform([Windows.Media.ScaleTransform]::new($Size / 24.0, $Size / 24.0))
    $drawing.DrawDrawing($master)
    $drawing.Pop()
    if ($Paused) {
        # Native status indicator distinct even on low-contrast taskbars.
        $drawing.PushTransform([Windows.Media.ScaleTransform]::new($Size / 32.0, $Size / 32.0))
        $pen = [Windows.Media.Pen]::new([Windows.Media.Brushes]::White, 1.4)
        $drawing.DrawEllipse([Windows.Media.Brushes]::SlateGray, $pen, [Windows.Point]::new(23.5,23.5),7.75,7.75)
        foreach ($x in @(19.7,24.7)) {
            $drawing.DrawRoundedRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new($x,19.5,2.6,8),0.75,0.75)
        }
        $drawing.Pop()
    }
    $drawing.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($Size,$Size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    try {
        $encoder.Save($stream)
        return ,$stream.ToArray()
    }
    finally { $stream.Dispose() }
}

foreach ($paused in @($false, $true)) {
    $name = if ($paused) { 'LightTranslate-paused' } else { 'LightTranslate' }
    $sizes = @(16,20,24,32,40,48,64,96,128,256)
    $frames = @{}
    foreach ($size in $sizes) { $frames[$size] = Get-WindowsIconFrame -Size $size -Paused $paused }
    [IO.File]::WriteAllBytes((Join-Path $assets "$name.png"),$frames[256])
    $stream = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($stream)
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$sizes.Length)
        $offset = 6 + 16 * $sizes.Length
        foreach ($size in $sizes) {
            $writer.Write([byte]($size % 256))
            $writer.Write([byte]($size % 256))
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$frames[$size].Length)
            $writer.Write([uint32]$offset)
            $offset += $frames[$size].Length
        }
        foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
        $writer.Flush()
        $file = Join-Path $assets "$name.ico"
        [IO.File]::WriteAllBytes($file,$stream.ToArray())
        $decoded = [Windows.Media.Imaging.IconBitmapDecoder]::new([Uri]::new($file),
            [Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,[Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
        if ($decoded.Frames.Count -ne $sizes.Length) { throw 'Icon validation failed.' }
        Write-Output ($name + ' sizes = ' + ($decoded.Frames.PixelWidth -join ', '))
    }
    finally { $writer.Dispose(); $stream.Dispose() }
}
