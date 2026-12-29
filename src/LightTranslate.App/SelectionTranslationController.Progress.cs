using System.Windows.Threading;

namespace LightTranslate.App;

internal sealed partial class SelectionTranslationController
{
    private CardProgress? _pendingTranslation;

    // 本次请求独占进度、计时和上一次未完成的译文。开始新请求前必须注销旧回调。
    private sealed class CardProgress : IProgress<string>, IDisposable
    {
        private readonly DispatcherTimer _timer;
        private readonly CoalescingTranslationProgress _preview;
        private readonly long _start = Environment.TickCount64;
        private long _updated = Environment.TickCount64;
        private volatile string? _latest;
        private volatile TranslationCardWindow? _card;
        private string? _fallback;

        internal CardProgress(TranslationCardWindow card, string? fallback)
        {
            _card = card;
            _fallback = fallback;
            _preview = new(card.Dispatcher, text =>
            {
                if (_card is not { IsClosed: false, IsVisible: true } target) return;
                _updated = Environment.TickCount64;
                target.ShowStreaming(text);
            });
            _timer = new DispatcherTimer(DispatcherPriority.Background, card.Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _timer.Tick += OnTick;
            _timer.Start();
        }

        internal bool Owns(object? card) => card != null && ReferenceEquals(_card, card);
        internal string? Retained => _latest ?? _fallback;

        public void Report(string value)
        {
            if (_card == null || string.IsNullOrWhiteSpace(value)) return;
            // 先记录再合帧。停止时最后一批内容可能还在等待 UI 线程。
            _latest = value;
            _preview.Report(value);
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (_card is not { IsClosed: false, IsVisible: true } card) return;
            var now = Environment.TickCount64;
            card.ShowWaitTime((now - _start) / 1000, (now - _updated) / 1000);
        }

        public void Dispose()
        {
            _card = null;
            _latest = _fallback = null;
            _timer.Stop();
            _timer.Tick -= OnTick;
        }
    }
}
