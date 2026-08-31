using System.ComponentModel;
using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Input;

internal sealed class LowLevelHookHost : IDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly int _hookId;
    private readonly string _threadName;
    private readonly string _failureMessage;
    private readonly Action<int, nint, nint> _eventProcessor;
    private readonly NativeMethods.HookProcedure _callback;
    private readonly object _lifecycleGate = new();

    private SynchronizationContext? _eventContext;
    private Thread? _thread;
    private nint _hook;
    private uint _threadId;
    private int _startupError;
    private bool _disposed;

    internal LowLevelHookHost(
        int hookId,
        string threadName,
        string failureMessage,
        Action<int, nint, nint> eventProcessor)
    {
        _hookId = hookId;
        _threadName = threadName;
        _failureMessage = failureMessage;
        _eventProcessor = eventProcessor;
        _callback = OnHookEvent;
    }

    internal uint ThreadId => _threadId;

    internal void Start()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                return;
            }

            _eventContext = SynchronizationContext.Current;
            using var started = new ManualResetEventSlim();
            _thread = new Thread(() => RunMessageLoop(started))
            {
                IsBackground = true,
                Name = _threadName
            };
            _thread.Start();

            if (!started.Wait(StartupTimeout))
            {
                throw new TimeoutException($"{_failureMessage}（启动超时）");
            }

            if (_startupError != 0)
            {
                _thread.Join(ShutdownTimeout);
                _thread = null;
                throw new Win32Exception(_startupError, _failureMessage);
            }
        }
    }

    internal void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        try
        {
            if (_eventContext is { } context)
            {
                context.Post(
                    static state => ((Action)state!).Invoke(),
                    action);
                return;
            }

            ThreadPool.QueueUserWorkItem(
                static state => ((Action)state!).Invoke(),
                action);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        Thread? thread;
        uint threadId;

        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            thread = _thread;
            threadId = _threadId;
        }

        if (threadId != 0)
        {
            NativeMethods.PostThreadMessage(
                threadId,
                NativeMethods.WmQuit,
                nuint.Zero,
                nint.Zero);
        }

        if (thread is not null &&
            thread != Thread.CurrentThread &&
            !thread.Join(ShutdownTimeout))
        {
            var hook = _hook;
            if (hook != nint.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(hook);
            }
        }

        lock (_lifecycleGate)
        {
            _thread = null;
        }

        GC.SuppressFinalize(this);
    }

    private void RunMessageLoop(ManualResetEventSlim started)
    {
        try
        {
            _threadId = NativeMethods.GetCurrentThreadId();
            NativeMethods.PeekMessage(
                out _,
                nint.Zero,
                0,
                0,
                NativeMethods.PmNoRemove);

            _hook = NativeMethods.SetWindowsHookEx(
                _hookId,
                _callback,
                NativeMethods.GetModuleHandle(null),
                0);

            if (_hook == nint.Zero)
            {
                _startupError = Marshal.GetLastWin32Error();
                return;
            }
        }
        finally
        {
            started.Set();
        }

        try
        {
            while (NativeMethods.GetMessage(
                       out _,
                       nint.Zero,
                       0,
                       0) > 0)
            {
            }
        }
        finally
        {
            var hook = _hook;
            _hook = nint.Zero;
            if (hook != nint.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(hook);
            }

            _threadId = 0;
        }
    }

    private nint OnHookEvent(int code, nint wParam, nint lParam)
    {
        try
        {
            _eventProcessor(code, wParam, lParam);
        }
        catch
        {
        }

        return NativeMethods.CallNextHookEx(
            _hook,
            code,
            wParam,
            lParam);
    }
}
