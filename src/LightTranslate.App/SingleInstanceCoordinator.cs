using System.Threading;

namespace LightTranslate.App;

internal sealed class SingleInstanceCoordinator : IDisposable
{
    private const string MutexName =
        @"Local\LightTranslate.SingleInstance.v1";
    private const string ActivationEventName =
        @"Local\LightTranslate.Activate.v1";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activationEvent;
    private readonly RegisteredWaitHandle? _registeredWait;
    private readonly bool _ownsMutex;

    internal SingleInstanceCoordinator(Action activationRequested)
    {
        ArgumentNullException.ThrowIfNull(activationRequested);
        _mutex = new Mutex(
            initiallyOwned: true,
            MutexName,
            out var createdNew);
        _ownsMutex = createdNew;
        IsPrimaryInstance = createdNew;
        _activationEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            ActivationEventName);

        if (createdNew)
        {
            _registeredWait = ThreadPool.RegisterWaitForSingleObject(
                _activationEvent,
                (_, _) => activationRequested(),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
    }

    internal bool IsPrimaryInstance { get; }

    internal void SignalPrimaryInstance()
    {
        if (!IsPrimaryInstance)
        {
            _activationEvent.Set();
        }
    }

    public void Dispose()
    {
        _registeredWait?.Unregister(null);
        _activationEvent.Dispose();
        if (_ownsMutex)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
    }
}
