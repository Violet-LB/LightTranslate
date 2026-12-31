using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Selection;

public enum ClipboardWriteResult { Written, Busy, Superseded, Changed }

/// <summary>仅用于明确的复制操作。重试期间只比较系统剪贴板序号，不读取其中的内容。</summary>
public sealed class ClipboardTextWriter
{
    private const int CannotOpen = unchecked((int)0x800401D0);
    private static readonly int[] Delays = [20, 45, 80, 130];
    private readonly Action<string> _write;
    private readonly Func<uint> _sequence;
    private readonly Func<int, Task> _wait;
    private long _latest;

    public ClipboardTextWriter(Action<string> write) : this(write, NativeMethods.GetClipboardSequenceNumber, Task.Delay) { }

    internal ClipboardTextWriter(Action<string> write, Func<uint> sequence, Func<int, Task> wait)
    {
        _write = write;
        _sequence = sequence;
        _wait = wait;
    }

    public ValueTask<ClipboardWriteResult> WriteAsync(string text, Func<bool> stillCurrent) =>
        WritePayloadAsync(() => _write(text), stillCurrent);

    // 复制配图与复制文字使用同一个队列，先前被占用的请求不能覆盖用户的新选择。
    public async ValueTask<ClipboardWriteResult> WritePayloadAsync(Action write, Func<bool> stillCurrent)
    {
        var request = Interlocked.Increment(ref _latest);
        var original = _sequence();
        for (var attempt = 0; ; attempt++)
        {
            if (attempt > 0)
            {
                // 保持 STA 上下文，把等待时间让给界面。后续复制和文档切换均使旧任务失效。
                await _wait(Delays[attempt - 1]);
                if (request != Interlocked.Read(ref _latest) || !stillCurrent()) return ClipboardWriteResult.Superseded;
                if (original != _sequence()) return ClipboardWriteResult.Changed;
            }
            try
            {
                write();
                return ClipboardWriteResult.Written;
            }
            catch (ExternalException error)
            {
                if (attempt == Delays.Length || original == 0 || error.ErrorCode != CannotOpen)
                    return ClipboardWriteResult.Busy;
            }
        }
    }
}
