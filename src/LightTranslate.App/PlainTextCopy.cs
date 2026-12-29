using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Selection;
using Forms = System.Windows.Forms;

namespace LightTranslate.App;

internal static class PlainTextCopy
{
    // 所有窗口共用同一个写入顺序。关闭 WinForms 的同步重试，由写入器在 UI 线程异步退让。
    private static readonly ClipboardTextWriter Desktop = new(text =>
        Forms.Clipboard.SetDataObject(Package(text), copy: true, retryTimes: 0, retryDelay: 0));

    internal static Forms.DataObject Package(string text)
    {
        var data = new Forms.DataObject();
        data.SetText(text, Forms.TextDataFormat.UnicodeText);
        return data;
    }

    internal static ValueTask<ClipboardWriteResult> WriteAsync(string text, Func<bool> current, Action<string>? sink = null)
    {
        if (string.IsNullOrEmpty(text)) return ValueTask.FromResult(ClipboardWriteResult.Superseded);
        if (sink == null) return Desktop.WriteAsync(text, current);
        try
        {
            sink(text);
            return ValueTask.FromResult(ClipboardWriteResult.Written);
        }
        catch (ExternalException)
        {
            return ValueTask.FromResult(ClipboardWriteResult.Busy);
        }
    }

    internal static string Message(ClipboardWriteResult result) => result == ClipboardWriteResult.Changed
        ? "剪贴板已有新内容，未覆盖" : "剪贴板正忙，请重试";
}
