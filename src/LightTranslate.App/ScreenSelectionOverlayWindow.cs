using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

internal sealed class ScreenSelectionOverlayWindow : Window
{
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private static readonly nint HwndTopmost = new(-1);

    private readonly ScreenRegionSelector _selector;
    private readonly DisplayMonitorInfo _monitor;
    private readonly System.Windows.Shapes.Path _shade;
    private readonly Border _selectionBorder;

    internal ScreenSelectionOverlayWindow(
        ScreenRegionSelector selector,
        DisplayMonitorInfo monitor,
        bool shouldActivate)
    {
        _selector = selector;
        _monitor = monitor;

        Title = "LightTranslate.ScreenSelection";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = shouldActivate;
        Cursor = System.Windows.Input.Cursors.Cross;
        Left = monitor.Bounds.Left * 96d / monitor.DpiX;
        Top = monitor.Bounds.Top * 96d / monitor.DpiY;
        Width = monitor.Bounds.Width * 96d / monitor.DpiX;
        Height = monitor.Bounds.Height * 96d / monitor.DpiY;

        var root = new Grid
        {
            Background = System.Windows.Media.Brushes.Transparent
        };
        _shade = new System.Windows.Shapes.Path
        {
            Fill = (System.Windows.Media.Brush)
                System.Windows.Application.Current.FindResource("OverlayShadeBrush"),
            IsHitTestVisible = false
        };
        root.Children.Add(_shade);

        var canvas = new Canvas
        {
            IsHitTestVisible = false
        };
        _selectionBorder = new Border
        {
            BorderBrush = (System.Windows.Media.Brush)
                System.Windows.Application.Current.FindResource("OverlayBorderBrush"),
            BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(
                System.Windows.Media.Color.FromArgb(20, 255, 255, 255)),
            Visibility = Visibility.Collapsed
        };
        canvas.Children.Add(_selectionBorder);
        root.Children.Add(canvas);

        var instruction = new Border
        {
            HorizontalAlignment =
                System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 28, 0, 0),
            Padding = new Thickness(16, 10, 16, 10),
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(
                System.Windows.Media.Color.FromArgb(220, 17, 24, 39)),
            Child = new TextBlock
            {
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 14,
                Text = "拖动框选英文区域 · Esc 取消"
            }
        };
        root.Children.Add(instruction);
        Content = root;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => UpdateShade(null);
        PreviewMouseLeftButtonDown += (_, _) =>
            _selector.BeginSelection();
        PreviewMouseMove += (_, _) =>
            _selector.UpdateSelection();
        PreviewMouseLeftButtonUp += (_, _) =>
            _selector.CompleteSelection();
        PreviewMouseRightButtonDown += (_, _) =>
            _selector.Cancel();
        PreviewKeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key == Key.Escape)
            {
                eventArgs.Handled = true;
                _selector.Cancel();
            }
        };
    }

    internal void UpdateSelection(ScreenRect globalSelection)
    {
        var intersection = Intersect(globalSelection, _monitor.Bounds);
        if (intersection.Width <= 0 || intersection.Height <= 0)
        {
            _selectionBorder.Visibility = Visibility.Collapsed;
            UpdateShade(null);
            return;
        }

        var local = new Rect(
            (intersection.Left - _monitor.Bounds.Left) *
            96d / _monitor.DpiX,
            (intersection.Top - _monitor.Bounds.Top) *
            96d / _monitor.DpiY,
            intersection.Width * 96d / _monitor.DpiX,
            intersection.Height * 96d / _monitor.DpiY);
        Canvas.SetLeft(_selectionBorder, local.Left);
        Canvas.SetTop(_selectionBorder, local.Top);
        _selectionBorder.Width = local.Width;
        _selectionBorder.Height = local.Height;
        _selectionBorder.Visibility = Visibility.Visible;
        UpdateShade(local);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _ = SetWindowPos(
            handle,
            HwndTopmost,
            (int)_monitor.Bounds.Left,
            (int)_monitor.Bounds.Top,
            (int)_monitor.Bounds.Width,
            (int)_monitor.Bounds.Height,
            SwpNoActivate | SwpShowWindow);
    }

    private void UpdateShade(Rect? selection)
    {
        var outer = new RectangleGeometry(
            new Rect(0, 0, ActualWidth, ActualHeight));
        _shade.Data = selection is null
            ? outer
            : new CombinedGeometry(
                GeometryCombineMode.Exclude,
                outer,
                new RectangleGeometry(selection.Value));
    }

    private static ScreenRect Intersect(
        ScreenRect left,
        ScreenRect right)
    {
        var x = Math.Max(left.Left, right.Left);
        var y = Math.Max(left.Top, right.Top);
        var rightEdge = Math.Min(left.Right, right.Right);
        var bottomEdge = Math.Min(left.Bottom, right.Bottom);
        return new ScreenRect(
            x,
            y,
            Math.Max(0, rightEdge - x),
            Math.Max(0, bottomEdge - y));
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint window,
        nint insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);
}
