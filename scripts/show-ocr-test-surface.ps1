$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework

$window = [System.Windows.Window]::new()
$window.Title = 'LightTranslate OCR Blank Test Surface'
$window.Width = 760
$window.Height = 440
$window.Left = 240
$window.Top = 160
$window.WindowStyle = [System.Windows.WindowStyle]::None
$window.ResizeMode = [System.Windows.ResizeMode]::NoResize
$window.ShowInTaskbar = $false
$window.Topmost = $true
$window.Background = [System.Windows.Media.Brushes]::White

$border = [System.Windows.Controls.Border]::new()
$border.Background = [System.Windows.Media.Brushes]::White
$window.Content = $border

$null = $window.ShowDialog()
