using System.Runtime.InteropServices;
using System.Windows;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Selection;

public sealed class ClipboardSelectionReader : ISelectionReader
{
    private const int ClipboardRetryCount = 5;
    private const int ClipboardRetryDelayMilliseconds = 15;
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ClipboardStabilityDuration =
        TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan ClipboardStabilityTimeout =
        TimeSpan.FromMilliseconds(650);

    private readonly WindowProcessService _windows = new();
    private readonly Func<string?, bool> _requiresClipboardStabilization;

    public ClipboardSelectionReader(
        Func<string?, bool>? requiresClipboardStabilization = null)
    {
        _requiresClipboardStabilization =
            requiresClipboardStabilization ?? (_ => false);
    }

    public async Task<SelectionReadResult> TryReadAsync(
        ScreenPoint releasePoint,
        CancellationToken cancellationToken)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            return SelectionReadResult.Failure("剪贴板回退必须在 STA 线程执行。");
        }

        var originalSequence = NativeMethods.GetClipboardSequenceNumber();
        var foreground = _windows.GetForegroundWindow();
        var stabilizeClipboard =
            _requiresClipboardStabilization(
                foreground?.ProcessName);
        var snapshotCaptured =
            TryCaptureSnapshot(out var snapshot) &&
            snapshot is not null;
        if (!snapshotCaptured && Clipboard.ContainsText())
        {
            return SelectionReadResult.Failure("剪贴板包含无法安全克隆的格式，已放弃回退读取。");
        }

        if (NativeMethods.GetClipboardSequenceNumber() != originalSequence)
        {
            return SelectionReadResult.Failure("保存剪贴板期间检测到其他程序写入。");
        }

        if (!NativeCopyInput.TrySend(out var copyFailureReason))
        {
            return SelectionReadResult.Failure(
                $"无法模拟复制（{copyFailureReason}）。");
        }

        var copiedSequence = await WaitForClipboardChangeAsync(
            originalSequence,
            stabilizeClipboard,
            cancellationToken);

        if (copiedSequence == originalSequence)
        {
            return SelectionReadResult.Failure("模拟复制后剪贴板没有变化。");
        }

        var text = TryReadText();
        var currentSequence = NativeMethods.GetClipboardSequenceNumber();
        if (!ClipboardRestoreGuard.CanRestore(copiedSequence, currentSequence))
        {
            return SelectionReadResult.Failure("读取期间检测到新的剪贴板内容，未覆盖用户数据。");
        }

        if (snapshot is not null)
        {
            var restored = TryRestoreSnapshot(snapshot, copiedSequence);
            if (!restored)
            {
                return SelectionReadResult.Failure("无法安全恢复原剪贴板内容。");
            }
        }

        return string.IsNullOrWhiteSpace(text)
            ? SelectionReadResult.Failure("剪贴板未读取到选中文字。")
            : SelectionReadResult.Success(
                text,
                bounds: null,
                SelectionCaptureMethod.ClipboardFallback);
    }

    private static async Task<uint> WaitForClipboardChangeAsync(
        uint originalSequence,
        bool stabilizeClipboard,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + CopyTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = NativeMethods.GetClipboardSequenceNumber();
            if (current != originalSequence)
            {
                return stabilizeClipboard
                    ? await WaitForClipboardStabilityAsync(
                        current,
                        cancellationToken)
                    : await ReturnAfterRenderDelayAsync(
                        current,
                        cancellationToken);
            }

            await Task.Delay(15, cancellationToken);
        }

        return originalSequence;
    }

    private static async Task<uint> ReturnAfterRenderDelayAsync(
        uint sequence,
        CancellationToken cancellationToken)
    {
        await Task.Delay(20, cancellationToken);
        return sequence;
    }

    private static async Task<uint> WaitForClipboardStabilityAsync(
        uint initialSequence,
        CancellationToken cancellationToken)
    {
        var observedSequence = initialSequence;
        var stabilityDeadline =
            DateTime.UtcNow + ClipboardStabilityDuration;
        var overallDeadline =
            DateTime.UtcNow + ClipboardStabilityTimeout;

        while (DateTime.UtcNow < overallDeadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(20, cancellationToken);
            var current = NativeMethods.GetClipboardSequenceNumber();
            if (current != observedSequence)
            {
                observedSequence = current;
                stabilityDeadline =
                    DateTime.UtcNow + ClipboardStabilityDuration;
                continue;
            }

            if (DateTime.UtcNow >= stabilityDeadline)
            {
                return observedSequence;
            }
        }

        return observedSequence;
    }

    private static bool TryCaptureSnapshot(out ClipboardSnapshot? snapshot)
    {
        for (var attempt = 0; attempt < ClipboardRetryCount; attempt++)
        {
            try
            {
                return ClipboardSnapshot.TryCapture(out snapshot);
            }
            catch (COMException) when (attempt < ClipboardRetryCount - 1)
            {
                Thread.Sleep(ClipboardRetryDelayMilliseconds);
            }
        }

        snapshot = null;
        return false;
    }

    private static string? TryReadText()
    {
        for (var attempt = 0; attempt < ClipboardRetryCount; attempt++)
        {
            try
            {
                return Clipboard.ContainsText(TextDataFormat.UnicodeText)
                    ? Clipboard.GetText(TextDataFormat.UnicodeText)
                    : null;
            }
            catch (COMException) when (attempt < ClipboardRetryCount - 1)
            {
                Thread.Sleep(ClipboardRetryDelayMilliseconds);
            }
        }

        return null;
    }

    private static bool TryRestoreSnapshot(
        ClipboardSnapshot snapshot,
        uint copiedSequence)
    {
        for (var attempt = 0; attempt < ClipboardRetryCount; attempt++)
        {
            if (!ClipboardRestoreGuard.CanRestore(
                    copiedSequence,
                    NativeMethods.GetClipboardSequenceNumber()))
            {
                return false;
            }

            try
            {
                if (snapshot.IsEmpty)
                {
                    Clipboard.Clear();
                }
                else
                {
                    Clipboard.SetDataObject(snapshot.CreateDataObject(), copy: true);
                }

                return true;
            }
            catch (COMException) when (attempt < ClipboardRetryCount - 1)
            {
                Thread.Sleep(ClipboardRetryDelayMilliseconds);
            }
        }

        return false;
    }
}
