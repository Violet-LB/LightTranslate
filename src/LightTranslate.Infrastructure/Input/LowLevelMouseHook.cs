using System.Runtime.InteropServices;
using LightTranslate.Core.Geometry;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Input;

public sealed class LowLevelMouseHook : IDisposable
{
    private readonly LowLevelHookHost _host;
    private readonly int _minimumHorizontalDragDistance;
    private readonly int _minimumVerticalDragDistance;
    private readonly uint _currentProcessId =
        (uint)Environment.ProcessId;
    private NativeMethods.NativePoint _pressPoint;
    private bool _isLeftButtonDown;
    private bool _pressStartedInCurrentProcess;
    private bool _wasDragGesture;

    public LowLevelMouseHook()
    {
        _host = new LowLevelHookHost(
            NativeMethods.WhMouseLl,
            "LightTranslate.MouseHook",
            "无法安装全局鼠标钩子。",
            ProcessHookEvent);
        _minimumHorizontalDragDistance = Math.Max(
            1,
            NativeMethods.GetSystemMetrics(NativeMethods.SmCxDrag));
        _minimumVerticalDragDistance = Math.Max(
            1,
            NativeMethods.GetSystemMetrics(NativeMethods.SmCyDrag));
    }

    public event EventHandler<GlobalMouseEvent>? MouseEvent;

    internal uint HookThreadId => _host.ThreadId;

    public void Start() => _host.Start();

    public void Dispose() => _host.Dispose();

    private void ProcessHookEvent(int code, nint wParam, nint lParam)
    {
        if (code < NativeMethods.HcAction)
        {
            return;
        }

        if (wParam == NativeMethods.WmLButtonDown)
        {
            var data = Marshal.PtrToStructure<
                NativeMethods.MouseLowLevelHookData>(lParam);
            _pressPoint = data.Point;
            _isLeftButtonDown = true;
            _pressStartedInCurrentProcess =
                IsCurrentProcessWindow(data.Point);
            _wasDragGesture = false;
            PostEvent(
                GlobalMouseEventKind.LeftButtonDown,
                data.Point,
                wasDragGesture: false,
                _pressStartedInCurrentProcess);
            return;
        }

        if (wParam == NativeMethods.WmMouseMove &&
            _isLeftButtonDown &&
            !_wasDragGesture)
        {
            var data = Marshal.PtrToStructure<
                NativeMethods.MouseLowLevelHookData>(lParam);
            _wasDragGesture =
                Math.Abs(data.Point.X - _pressPoint.X) >=
                _minimumHorizontalDragDistance ||
                Math.Abs(data.Point.Y - _pressPoint.Y) >=
                _minimumVerticalDragDistance;
            return;
        }

        if (wParam != NativeMethods.WmLButtonUp)
        {
            return;
        }

        var releaseData = Marshal.PtrToStructure<
            NativeMethods.MouseLowLevelHookData>(lParam);
        var wasDragGesture = _isLeftButtonDown && _wasDragGesture;
        var isCurrentProcessInteraction =
            MouseInteractionOwnership.IsCurrentProcessInteraction(
                _pressStartedInCurrentProcess,
                IsCurrentProcessWindow(releaseData.Point));
        _isLeftButtonDown = false;
        _pressStartedInCurrentProcess = false;
        _wasDragGesture = false;
        PostEvent(
            GlobalMouseEventKind.LeftButtonUp,
            releaseData.Point,
            wasDragGesture,
            isCurrentProcessInteraction);
    }

    private void PostEvent(
        GlobalMouseEventKind kind,
        NativeMethods.NativePoint position,
        bool wasDragGesture,
        bool isCurrentProcessInteraction)
    {
        var mouseEvent = new GlobalMouseEvent(
            kind,
            new ScreenPoint(position.X, position.Y),
            new ScreenPoint(_pressPoint.X, _pressPoint.Y),
            wasDragGesture,
            Environment.TickCount64,
            isCurrentProcessInteraction);
        _host.Post(() => MouseEvent?.Invoke(this, mouseEvent));
    }

    private bool IsCurrentProcessWindow(
        NativeMethods.NativePoint position)
    {
        var window = NativeMethods.WindowFromPoint(position);
        if (window == nint.Zero)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(
            window,
            out var processId);
        return processId == _currentProcessId;
    }
}
