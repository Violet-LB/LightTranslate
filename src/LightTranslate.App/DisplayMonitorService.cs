using System.Runtime.InteropServices;
using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

internal static class DisplayMonitorService
{
    private const uint MonitorInfoPrimary = 1;
    private const int MonitorDpiTypeEffective = 0;

    internal static IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        var monitors = new List<DisplayMonitorInfo>();
        MonitorEnumerationProcedure callback = (
            monitor,
            _,
            _,
            _) =>
        {
            var info = new MonitorInfo
            {
                Size = Marshal.SizeOf<MonitorInfo>()
            };
            if (!GetMonitorInfo(monitor, ref info))
            {
                return true;
            }

            ReadDpi(monitor, out var dpiX, out var dpiY);
            monitors.Add(new DisplayMonitorInfo(
                monitor,
                new ScreenRect(
                    info.Monitor.Left,
                    info.Monitor.Top,
                    info.Monitor.Right - info.Monitor.Left,
                    info.Monitor.Bottom - info.Monitor.Top),
                dpiX,
                dpiY,
                (info.Flags & MonitorInfoPrimary) != 0));
            return true;
        };

        if (!EnumDisplayMonitors(
                nint.Zero,
                nint.Zero,
                callback,
                nint.Zero))
        {
            throw new InvalidOperationException(
                "无法枚举显示器。");
        }

        return monitors;
    }

    private static void ReadDpi(
        nint monitor,
        out double dpiX,
        out double dpiY)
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

    private delegate bool MonitorEnumerationProcedure(
        nint monitor,
        nint monitorDeviceContext,
        nint monitorRect,
        nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        nint deviceContext,
        nint clippingRect,
        MonitorEnumerationProcedure callback,
        nint data);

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
