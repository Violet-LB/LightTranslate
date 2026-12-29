using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;

namespace LightTranslate.App;

public partial class MarginPaper
{
    private bool _zooming;
    private Point? _panStart;
    private Point _panOffset;
    private MouseButton _panButton;

    private (double Left, double Right) VisiblePaperX()
    {
        var x = Paper.TranslatePoint(new Point(), Viewport).X;
        return (Math.Max(0, x), Math.Min(Viewport.ViewportWidth, x + Paper.ActualWidth));
    }

    // 缩放前取纸上相对坐标。等滚动区域和相邻页重新排好后，将同一个点移回原位。
    internal void ZoomTo(string tag, Point? pointer = null)
    {
        if (_page == null || !IsVisible || _zooming || _press) return;
        EndPan();
        Viewport.UpdateLayout();
        if (Paper.ActualWidth < 1 || Paper.ActualHeight < 1) return;
        var origin = Paper.TranslatePoint(new Point(), Viewport);
        var (left, right) = VisiblePaperX();
        var byMouse = pointer is { } at && at.X >= left && at.X <= right &&
            at.Y >= 0 && at.Y <= Viewport.ViewportHeight;
        var anchor = byMouse ? pointer!.Value : new Point((left + right) / 2, 0);
        var u = (anchor.X - origin.X) / Paper.ActualWidth;
        var v = (anchor.Y - origin.Y) / Paper.ActualHeight;
        var topFraction = LocalOffset / Paper.ActualHeight;
        _positionRevision++;
        _zooming = true;
        try
        {
            _whole = tag == "Page";
            _scale = tag is "Page" or "Width" ? 1 :
                Math.Clamp(_scale + (tag == "More" ? .20 : -.20), .60, 2.40);
            Fit();
            Viewport.UpdateLayout();
            var after = Paper.TranslatePoint(new Point(u * Paper.ActualWidth, v * Paper.ActualHeight), Viewport);
            var horizontal = Viewport.HorizontalOffset + after.X -
                (byMouse ? anchor.X : Viewport.ViewportWidth / 2);
            var vertical = byMouse ? Viewport.VerticalOffset + after.Y - anchor.Y :
                PageTop + (_whole ? 0 : topFraction * Paper.ActualHeight);
            Viewport.ScrollToHorizontalOffset(Math.Clamp(horizontal, 0, Viewport.ScrollableWidth));
            Viewport.ScrollToVerticalOffset(Math.Clamp(vertical, 0, Viewport.ScrollableHeight));
            Viewport.UpdateLayout();
        }
        finally { _zooming = false; }
        _previewTop = null;
        ArrangeNotes();
        if (!byMouse && Selected is { } card && Viewport.ViewportWidth >= Paper.ActualWidth + _lane + 10)
        {
            // 纸张与一侧译注能同时放下时，避免把卡片的关闭或换边按钮留在窗口外。
            RevealNoteHorizontally(card, false);
            Viewport.UpdateLayout();
        }
        PositionTools();
        CapturePosition();
        PositionChanged?.Invoke();
    }

    // 正文放大后卡片可能暂时在视口外。主动选择时只平移到足以显示对应卡片的位置。
    private void RevealNoteHorizontally(MarginPassage current, bool center)
    {
        if (Viewport.ScrollableWidth <= 0 || !Note.IsVisible) return;
        var width = Viewport.ViewportWidth;
        var left = Strip.Margin.Left + Canvas.GetLeft(Note);
        if (!double.IsFinite(left) || !double.IsFinite(Note.Width)) return;
        var right = left + Note.Width;
        var target = center ? Strip.Margin.Left + Canvas.GetLeft(Paper) + current.Bounds.CenterX * _sx - width / 2 :
            Viewport.HorizontalOffset;
        if (right - left + 12 <= width)
            target = Math.Clamp(target, right - width + 6, left - 6);
        Viewport.ScrollToHorizontalOffset(Math.Clamp(target, 0, Viewport.ScrollableWidth));
    }

    internal void ScrollAcross(double distance) =>
        Viewport.ScrollToHorizontalOffset(Math.Clamp(Viewport.HorizontalOffset + distance, 0, Viewport.ScrollableWidth));

    private void ConnectPanning()
    {
        Viewport.PreviewMouseDown += (_, e) =>
        {
            if (_press || _panStart.HasValue || Original.Source == null ||
                !(Paper.IsMouseOver || Before.IsMouseOver || After.IsMouseOver)) return;
            if (e.ChangedButton != MouseButton.Middle &&
                !(e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space) &&
                    Keyboard.Modifiers == ModifierKeys.None)) return;
            if (!Viewport.CaptureMouse()) return;
            _clickDelay.Stop();
            _panStart = e.GetPosition(Viewport);
            _panOffset = new Point(Viewport.HorizontalOffset, Viewport.VerticalOffset);
            _panButton = e.ChangedButton;
            Hover.Visibility = Visibility.Collapsed;
            Viewport.Cursor = Cursors.ScrollAll;
            e.Handled = true;
        };
        Viewport.PreviewMouseMove += (_, e) =>
        {
            if (_panStart is not { } start) return;
            var down = _panButton == MouseButton.Middle ? e.MiddleButton : e.LeftButton;
            if (down != MouseButtonState.Pressed) { EndPan(); return; }
            var delta = start - e.GetPosition(Viewport);
            Viewport.ScrollToHorizontalOffset(_panOffset.X + delta.X);
            Viewport.ScrollToVerticalOffset(_panOffset.Y + delta.Y);
            e.Handled = true;
        };
        Viewport.PreviewMouseUp += (_, e) =>
        {
            if (!_panStart.HasValue || e.ChangedButton != _panButton) return;
            EndPan();
            e.Handled = true;
        };
        Viewport.LostMouseCapture += (_, _) =>
        {
            if (!Viewport.IsMouseCaptured) EndPan();
        };
    }

    private void EndPan()
    {
        if (!_panStart.HasValue) return;
        _panStart = null;
        Viewport.ClearValue(CursorProperty);
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
    }
}
