using System.Diagnostics;
using LightTranslate.Core.Geometry;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Selection;

public sealed class WindowProcessService
{
    private readonly uint _currentProcessId = (uint)Environment.ProcessId;

    public ForegroundWindowInfo? GetForegroundWindow()
    {
        var window = NativeMethods.GetForegroundWindow();
        return GetWindowInfo(window);
    }

    public ForegroundWindowInfo? GetWindowInfo(nint window)
    {
        if (window == nint.Zero)
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return new ForegroundWindowInfo(window, processId, process.ProcessName);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public bool IsCurrentProcessWindowAt(ScreenPoint point)
    {
        var window = NativeMethods.WindowFromPoint(
            new NativeMethods.NativePoint((int)Math.Round(point.X), (int)Math.Round(point.Y)));

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        return processId == _currentProcessId;
    }
}

