using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;

namespace LightTranslate.Infrastructure.Selection;

public sealed class UiAutomationSelectionReader : ISelectionReader
{
    public Task<SelectionReadResult> TryReadAsync(
        ScreenPoint releasePoint,
        CancellationToken cancellationToken) =>
        Task.Run(() => TryRead(releasePoint, cancellationToken), cancellationToken);

    internal Task<SelectionReadResult> ReadFocusedAsync(CancellationToken token) =>
        Task.Run(() => TryRead(null, token), token);

    private static SelectionReadResult TryRead(
        ScreenPoint? releasePoint,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pointElement = releasePoint is { } point
                ? AutomationElement.FromPoint(new Point(point.X, point.Y))
                : AutomationElement.FocusedElement;
            if (pointElement is null) return SelectionReadResult.Failure("没有可读取的焦点元素。");

            foreach (var element in EnumerateCandidateElements(pointElement))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsProtected(element))
                {
                    return SelectionReadResult.Protected();
                }

                var result = TryReadTextPattern(element);
                if (result.IsSuccess)
                {
                    return result;
                }
            }

            var root = AutomationElement.FromHandle(
                LightTranslate.Infrastructure.Interop.NativeMethods.GetForegroundWindow());
            var document = root.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(
                    AutomationElement.ControlTypeProperty,
                    ControlType.Document));

            if (document is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = TryReadTextPattern(document);
                if (result.IsSuccess)
                {
                    return result;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ElementNotAvailableException)
        {
            return SelectionReadResult.Failure("UI Automation 元素已失效。");
        }
        catch (InvalidOperationException)
        {
            return SelectionReadResult.Failure("当前选区不支持 UI Automation。");
        }
        catch (COMException)
        {
            return SelectionReadResult.Failure("UI Automation 调用失败。");
        }

        return SelectionReadResult.Failure("UI Automation 未读取到选中文字。");
    }

    private static IEnumerable<AutomationElement> EnumerateCandidateElements(
        AutomationElement? start)
    {
        var current = start;
        for (var depth = 0; depth < 32 && current is not null; depth++)
        {
            yield return current;

            try
            {
                current = TreeWalker.ControlViewWalker.GetParent(current);
            }
            catch (ElementNotAvailableException)
            {
                yield break;
            }
        }
    }

    private static bool IsProtected(AutomationElement element)
    {
        try
        {
            return element.Current.IsPassword;
        }
        catch (ElementNotAvailableException)
        {
            return true;
        }
    }

    private static SelectionReadResult TryReadTextPattern(AutomationElement element)
    {
        if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var patternObject) ||
            patternObject is not TextPattern pattern)
        {
            return SelectionReadResult.Failure("元素不支持 TextPattern。");
        }

        var ranges = pattern.GetSelection();
        if (ranges.Length == 0)
        {
            return SelectionReadResult.Failure("TextPattern 没有活动选区。");
        }

        var textParts = new List<string>(ranges.Length);
        ScreenRect? bounds = null;

        foreach (var range in ranges)
        {
            var text = range.GetText(-1);
            if (!string.IsNullOrWhiteSpace(text))
            {
                textParts.Add(text);
            }

            bounds = Union(bounds, ReadBounds(range));
        }

        if (textParts.Count == 0)
        {
            return SelectionReadResult.Failure("TextPattern 选区为空。");
        }

        return SelectionReadResult.Success(
            string.Join(Environment.NewLine, textParts),
            bounds,
            SelectionCaptureMethod.UiAutomation);
    }

    private static ScreenRect? ReadBounds(TextPatternRange range)
    {
        var rectangles = range.GetBoundingRectangles();
        ScreenRect? combined = null;

        foreach (var source in rectangles)
        {
            var rectangle = new ScreenRect(
                source.X,
                source.Y,
                source.Width,
                source.Height);

            if (rectangle.Width > 0 &&
                rectangle.Height > 0 &&
                double.IsFinite(rectangle.X) &&
                double.IsFinite(rectangle.Y))
            {
                combined = Union(combined, rectangle);
            }
        }

        return combined;
    }

    private static ScreenRect? Union(ScreenRect? left, ScreenRect? right)
    {
        if (left is null)
        {
            return right;
        }

        if (right is null)
        {
            return left;
        }

        var x = Math.Min(left.Value.Left, right.Value.Left);
        var y = Math.Min(left.Value.Top, right.Value.Top);
        var maximumX = Math.Max(left.Value.Right, right.Value.Right);
        var maximumY = Math.Max(left.Value.Bottom, right.Value.Bottom);
        return new ScreenRect(x, y, maximumX - x, maximumY - y);
    }
}
