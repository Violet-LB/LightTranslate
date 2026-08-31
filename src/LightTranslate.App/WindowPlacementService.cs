using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

internal static class WindowPlacementService
{
    private const uint MonitorDefaultToNearest = 2;
    private const int MonitorDpiTypeEffective = 0;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const long HwndTopmost = -1L;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    internal static void MakeNonActivating(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == nint.Zero)
        {
            return;
        }

        var currentStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(
            handle,
            GwlExStyle,
            new nint(currentStyle | WsExToolWindow | WsExNoActivate));
    }

    internal static void PlaceAndShow(Window window, ScreenPoint anchor)
    {
        var target = new NativePoint(
            (int)Math.Round(anchor.X),
            (int)Math.Round(anchor.Y));
        var monitor = MonitorFromPoint(target, MonitorDefaultToNearest);
        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return;
        }

        ReadDpi(monitor, out var dpiX, out var dpiY);
        var pixelSize = new ScreenSize(
            Math.Ceiling(window.Width * dpiX / 96d),
            Math.Ceiling(ResolveHeight(window) * dpiY / 96d));
        var workArea = new ScreenRect(
            monitorInfo.Work.Left,
            monitorInfo.Work.Top,
            monitorInfo.Work.Right - monitorInfo.Work.Left,
            monitorInfo.Work.Bottom - monitorInfo.Work.Top);
        var position = WindowPlacementCalculator.PlaceNearAnchor(
            anchor,
            pixelSize,
            workArea);

        window.Left = position.X * 96d / dpiX;
        window.Top = position.Y * 96d / dpiY;
        if (!window.IsVisible)
        {
            window.Show();
        }

        var handle = new WindowInteropHelper(window).Handle;
        // Re-assert the topmost z-order after every placement. Using HWND_TOP
        // (nint.Zero) only raises a non-activating tool window briefly, and the
        // foreground/source application can re-raise itself above it, leaving the
        // floating icon (or card) partially hidden behind the content it floats
        // over.
        SetWindowPos(
            handle,
            new nint(HwndTopmost),
            (int)Math.Round(position.X),
            (int)Math.Round(position.Y),
            (int)Math.Round(pixelSize.Width),
            (int)Math.Round(pixelSize.Height),
            SwpNoActivate | SwpNoOwnerZOrder);
    }

    private static double ResolveHeight(Window window) =>
        double.IsNaN(window.Height)
            ? Math.Max(window.MinHeight, window.ActualHeight)
            : window.Height;

    private static void ReadDpi(nint monitor, out uint dpiX, out uint dpiY)
    {
        dpiX = 96;
        dpiY = 96;

        try
        {
            if (GetDpiForMonitor(
                    monitor,
                    MonitorDpiTypeEffective,
                    out var detectedX,
                    out var detectedY) == 0)
            {
                dpiX = detectedX;
                dpiY = detectedY;
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(
        NativePoint point,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        nint monitor,
        ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(
        nint monitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);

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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(
        nint window,
        int index,
        nint newLong);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeRect Monitor;
        internal NativeRect Work;
        internal uint Flags;
    }
}

