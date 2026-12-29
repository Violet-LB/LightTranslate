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
    private readonly Func<long>? _physicalCopyCountProvider;
    private readonly SemaphoreSlim _copyGate = new(1, 1);
    private static readonly SelectionAppPolicy SafeApps = new([]);

    public ClipboardSelectionReader(
        Func<string?, bool>? requiresClipboardStabilization = null,
        Func<long>? physicalCopyCountProvider = null)
    {
        _requiresClipboardStabilization =
            requiresClipboardStabilization ?? (_ => false);
        _physicalCopyCountProvider = physicalCopyCountProvider;
    }

    public async Task<SelectionReadResult> TryReadAsync(
        ScreenPoint releasePoint,
        CancellationToken cancellationToken)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            return SelectionReadResult.Failure("剪贴板回退必须在 STA 线程执行。");
        }

        var owner = _windows.GetForegroundWindow();
        if (owner is null || !SafeApps.CanUseClipboardFallback(owner.ProcessName))
            return SelectionReadResult.Failure("当前窗口不支持安全取词。");
        await _copyGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_windows.GetForegroundWindow()?.Handle != owner.Handle)
                return SelectionReadResult.Failure("等待期间前台窗口已变化。");
            return await CaptureAndRestoreAsync(owner, cancellationToken);
        }
        finally { _copyGate.Release(); }
    }

    private async Task<SelectionReadResult> CaptureAndRestoreAsync(
        ForegroundWindowInfo owner, CancellationToken cancellationToken)
    {
        // 用户主动复制得到的剪贴板内容优先于快照。
        var physicalCopyCountAtStart =
            _physicalCopyCountProvider?.Invoke() ?? 0;
        var originalSequence = NativeMethods.GetClipboardSequenceNumber();
        var foreground = _windows.GetForegroundWindow();
        var stabilizeClipboard =
            _requiresClipboardStabilization(
                foreground?.ProcessName);
        var snapshotCaptured =
            TryCaptureSnapshot(out var snapshot) &&
            snapshot is not null;
        if (!snapshotCaptured)
        {
            return SelectionReadResult.Failure("剪贴板包含无法安全克隆的格式，已放弃回退读取。");
        }

        if (NativeMethods.GetClipboardSequenceNumber() != originalSequence)
        {
            return SelectionReadResult.Failure("保存剪贴板期间检测到其他程序写入。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_windows.GetForegroundWindow()?.Handle != owner.Handle ||
            IsUserCopyDetected(physicalCopyCountAtStart))
            return SelectionReadResult.Failure("用户切换了前台窗口或正在复制。");

        if (!NativeCopyInput.TrySend(out var copyFailureReason))
        {
            return SelectionReadResult.Failure(
                $"无法模拟复制（{copyFailureReason}）。");
        }

        // Ctrl+C 已发出。取消只能丢弃结果，不能打断受序列号保护的恢复步骤。
        var copiedSequence = await WaitForClipboardChangeAsync(
            originalSequence,
            stabilizeClipboard,
            CancellationToken.None);

        if (copiedSequence == originalSequence)
        {
            return SelectionReadResult.Failure("模拟复制后剪贴板没有变化。");
        }

        var text = TryReadText();
        var currentSequence = NativeMethods.GetClipboardSequenceNumber();
        var userCopyDetected = IsUserCopyDetected(physicalCopyCountAtStart);
        if (!ClipboardRestoreGuard.CanRestore(
                copiedSequence,
                currentSequence,
                userCopyDetected))
        {
            if (!userCopyDetected)
            {
                return SelectionReadResult.Failure("读取期间检测到新的剪贴板内容，未覆盖用户数据。");
            }

            // 用户在捕获窗口内自己按了复制：剪贴板现在的内容属于用户，
            // 恢复旧快照会把他刚复制的内容覆盖掉。读取到的文本通常就是
            // 同一段选区，照常翻译，只是不再改写剪贴板。
            return string.IsNullOrWhiteSpace(text)
                ? SelectionReadResult.Failure(
                    "捕获期间用户执行了复制，已保留剪贴板内容。")
                : SelectionReadResult.Success(
                    text,
                    bounds: null,
                    SelectionCaptureMethod.ClipboardFallback);
        }

        if (snapshot is not null)
        {
            var restored = TryRestoreSnapshot(snapshot, copiedSequence, physicalCopyCountAtStart);
            if (!restored)
            {
                return SelectionReadResult.Failure("无法安全恢复原剪贴板内容。");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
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

    /// <summary>
    /// 捕获窗口内用户是否自己按下了复制快捷键，或恢复前 Ctrl 仍被物理按住。
    /// 两种情况都说明剪贴板内容可能已经属于用户，不能再恢复旧快照；钩子
    /// 不可用时退化为只检查 Ctrl 是否按下。
    /// </summary>
    private bool IsUserCopyDetected(long physicalCopyCountAtStart) =>
        (_physicalCopyCountProvider is not null &&
         _physicalCopyCountProvider() != physicalCopyCountAtStart) ||
        IsControlPhysicallyDown();

    private static bool IsControlPhysicallyDown() =>
        (NativeMethods.GetAsyncKeyState(
            NativeMethods.VkControl) & 0x8000) != 0;

    private static bool TryCaptureSnapshot(out ClipboardSnapshot? snapshot)
    {
        for (var attempt = 0; attempt < ClipboardRetryCount; attempt++)
        {
            try
            {
                return ClipboardSnapshot.TryCapture(out snapshot);
            }
            catch (COMException)
            {
                if (attempt == ClipboardRetryCount - 1) break;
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
            catch (COMException)
            {
                if (attempt == ClipboardRetryCount - 1) break;
                Thread.Sleep(ClipboardRetryDelayMilliseconds);
            }
        }

        return null;
    }

    private bool TryRestoreSnapshot(
        ClipboardSnapshot snapshot,
        uint copiedSequence,
        long physicalCopyCountAtStart)
    {
        for (var attempt = 0; attempt < ClipboardRetryCount; attempt++)
        {
            if (!ClipboardRestoreGuard.CanRestore(
                    copiedSequence,
                    NativeMethods.GetClipboardSequenceNumber(),
                    IsUserCopyDetected(physicalCopyCountAtStart)))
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
            catch (COMException)
            {
                if (attempt == ClipboardRetryCount - 1) break;
                Thread.Sleep(ClipboardRetryDelayMilliseconds);
            }
        }

        return false;
    }
}
