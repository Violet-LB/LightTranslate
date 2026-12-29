using System.Windows.Threading;

namespace LightTranslate.App;

// 仅排队一次 UI 更新，突发到达的 token 合并为最新快照。
internal sealed class CoalescingTranslationProgress(
    Dispatcher dispatcher,
    Action<string> report) : IProgress<string>
{
    private readonly object _gate = new();
    private string? _pending;
    private bool _scheduled;
    private long? _lastFlush;

    public void Report(string value)
    {
        lock (_gate)
        {
            _pending = value;
            if (_scheduled)
            {
                return;
            }
            _scheduled = true;
        }
        dispatcher.BeginInvoke(() =>
        {
            // 首次及间隔足够长的更新直接显示。连续到达时仍只排队一次。
            var delay = _lastFlush is { } last ? 80 - (Environment.TickCount64 - last) : 0;
            if (delay <= 0)
            {
                Flush();
                return;
            }
            var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(delay)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Flush();
            };
            timer.Start();
        }, DispatcherPriority.Background);
    }

    private void Flush()
    {
        string? value;
        lock (_gate)
        {
            value = _pending;
            _pending = null;
            _scheduled = false;
        }
        if (value is not null)
        {
            _lastFlush = Environment.TickCount64;
            report(value);
        }
    }
}
