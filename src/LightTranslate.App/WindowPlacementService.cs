using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;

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

    /// <summary>
    /// 锚点所在显示器的工作区，换算成 DIP。卡片尺寸是 DIP，而 Win32 给的是
    /// 物理像素，两者不能直接比。取锚点而不是当前窗口，与 PlaceAndShow 的
    /// 定位口径保持一致。读不到时返回 default，调用方按「没有工作区约束」处理。
    /// </summary>
    internal static ScreenSize ResolveWorkAreaSizeInDips(ScreenPoint anchor)
    {
        var target = new NativePoint(
            (int)Math.Round(anchor.X),
            (int)Math.Round(anchor.Y));
        var monitor = MonitorFromPoint(target, MonitorDefaultToNearest);
        var monitorInfo = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>()
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return default;
        }

        ReadDpi(monitor, out var dpiX, out var dpiY);
        return new ScreenSize(
            (monitorInfo.Work.Right - monitorInfo.Work.Left) / (dpiX / 96d),
            (monitorInfo.Work.Bottom - monitorInfo.Work.Top) / (dpiY / 96d));
    }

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

    internal static void ClampCurrentWindowToWorkArea(Window window)
    {
        var origin = window.PointToScreen(new System.Windows.Point());
        var monitor = MonitorFromPoint(new NativePoint((int)origin.X, (int)origin.Y), MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        ReadDpi(monitor, out var dpiX, out var dpiY);
        ReadWindowScale(window, dpiX, dpiY, out var scaleX, out var scaleY);
        // 只挪位置不缩尺寸会让窗口比屏幕还大：工具栏/标题栏的一部分落在屏幕外，
        // 看起来就是"一大片空白、按钮不见了"。这里同时把 DIP 尺寸收进工作区。
        var workWidth = (info.Work.Right - info.Work.Left) / (dpiX / 96d);
        var workHeight = (info.Work.Bottom - info.Work.Top) / (dpiY / 96d);
        if (window.Width > workWidth)
        {
            window.Width = Math.Max(window.MinWidth, workWidth);
        }

        if (window.Height > workHeight)
        {
            window.Height = Math.Max(window.MinHeight, workHeight);
        }

        var size = new ScreenSize(window.Width * scaleX, window.Height * scaleY);
        var position = new ScreenPoint(
            Math.Clamp(origin.X, info.Work.Left, Math.Max(info.Work.Left, info.Work.Right - size.Width)),
            Math.Clamp(origin.Y, info.Work.Top, Math.Max(info.Work.Top, info.Work.Bottom - size.Height)));
        window.Left = position.X / scaleX;
        window.Top = position.Y / scaleY;
        ApplyPhysicalRect(window, position, size);
    }

    internal static ScreenRect PlaceAndShow(
        Window window,
        ScreenPoint anchor,
        ScreenSize? designSize = null,
        ScreenRect? avoidSelection = null,
        bool avoidPointer = false,
        double? actionOffset = null)
    {
        var target = new NativePoint(
            (int)Math.Round(anchor.X),
            (int)Math.Round(anchor.Y));
        var monitor = MonitorFromPoint(target, MonitorDefaultToNearest);
        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return default;
        }

        ReadDpi(monitor, out var dpiX, out var dpiY);

        // WPF rewrites Width/Height while handling WM_DPICHANGED (it applies
        // the system suggested rect derived from the pre-move size). A window
        // that already travelled between monitors can therefore carry a
        // shrunken DIP size; the pinned design size must win, otherwise every
        // later placement keeps computing the clipped size again.
        var dipWidth = designSize?.Width ?? window.Width;
        var dipHeight = designSize?.Height ?? ResolveHeight(window);
        if (designSize is not null)
        {
            window.Width = designSize.Value.Width;
            window.Height = designSize.Value.Height;
        }

        var pixelSize = new ScreenSize(
            Math.Ceiling(dipWidth * dpiX / 96d),
            Math.Ceiling(dipHeight * dpiY / 96d));
        var workArea = new ScreenRect(
            monitorInfo.Work.Left,
            monitorInfo.Work.Top,
            monitorInfo.Work.Right - monitorInfo.Work.Left,
            monitorInfo.Work.Bottom - monitorInfo.Work.Top);
        var position = avoidSelection is not null || avoidPointer
            ? SelectionPosition.Find(anchor, pixelSize, workArea, avoidSelection, 8 * dpiX / 96d, actionOffset * dpiX / 96d)
            : WindowPlacementCalculator.PlaceNearAnchor(anchor, pixelSize, workArea);

        // WPF interprets Left/Top in DIPs using the window's current DPI
        // scale, not the target monitor's. Converting with the stale scale
        // lands the HWND exactly on the intended physical pixel position, so
        // the window is created on the target monitor and picks up the
        // correct DPI immediately instead of transitioning afterwards.
        ReadWindowScale(window, dpiX, dpiY, out var scaleX, out var scaleY);
        window.Left = position.X / scaleX;
        window.Top = position.Y / scaleY;
        if (!window.IsVisible)
        {
            window.Show();
        }

        ApplyPhysicalRect(window, position, pixelSize);

        // The SetWindowPos above can trigger WM_DPICHANGED synchronously, and
        // WPF then resizes the window to the suggested rect - which is based
        // on the pre-move size and can be smaller than the content. Re-assert
        // the intended physical rect once the dispatcher drained that work,
        // so a floating window can never stay clipped by a smaller HWND.
        _ = window.Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (window.IsVisible)
                {
                    ApplyPhysicalRect(window, position, pixelSize);
                }
            }));

        return new ScreenRect(
            position.X,
            position.Y,
            pixelSize.Width,
            pixelSize.Height);
    }

    internal static void ApplyPhysicalRect(
        Window window,
        ScreenPoint position,
        ScreenSize pixelSize)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == nint.Zero)
        {
            return;
        }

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

    private static void ReadWindowScale(
        Window window,
        uint dpiX,
        uint dpiY,
        out double scaleX,
        out double scaleY)
    {
        // A window without a presentation source has not been shown yet; its
        // DIP coordinates are first applied when WPF creates the HWND, which
        // happens under the target monitor's scale.
        // These are divisors for pixel-to-DIP conversion, so they must be
        // pixels per DIP (dpi/96), matching TransformToDevice.M11 below.
        scaleX = dpiX / 96d;
        scaleY = dpiY / 96d;

        if (PresentationSource.FromVisual(window)?.CompositionTarget
            is not { } compositionTarget)
        {
            return;
        }

        var transform = compositionTarget.TransformToDevice;
        if (double.IsFinite(transform.M11) &&
            double.IsFinite(transform.M22) &&
            transform.M11 > 0 &&
            transform.M22 > 0)
        {
            scaleX = transform.M11;
            scaleY = transform.M22;
        }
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
