using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;

namespace LightTranslate.App;

public partial class SourcePeek
{
    private Point? _dragStart;
    private IReadOnlyList<PageAnnotation> _annotations = [];
    private PageAnnotation? _focusNote;
    internal event Action<int, ScreenRect, AnnotationKind, string>? AnnotationRequested;
    internal event Action<PageAnnotation>? MarkerClicked;
    internal event Action<bool>? ToolChanged;
    internal event Action<string>? Message;

    internal void SetAnnotations(IReadOnlyList<PageAnnotation> annotations)
    {
        _annotations = annotations;
        if (_focusNote is not null) _focusNote = annotations.FirstOrDefault(a => a.Id == _focusNote.Id);
        Fit(false);
    }

    internal void LocateAnnotation(PageAnnotation note)
    {
        _focusNote = note;
        if (_page != note.Page || Original.Source is null) _ = RenderAsync(note.Page);
        else Fit(true);
    }

    internal void StartRecrop(PageAnnotation note)
    {
        CancelArea();
        Region.IsChecked = true;
        Overlay.Cursor = Cursors.Cross;
        LocateAnnotation(note);
    }

    internal void SetWriting(bool active)
    {
        if (active) Annotate.IsChecked = true;
        else Browse.IsChecked = true;
        Overlay.Cursor = active ? Cursors.Cross : Cursors.Hand;
        if (!active)
        {
            _focusNote = null;
            CancelArea();
            Fit(false);
        }
    }

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        var writing = Browse.IsChecked != true;
        Overlay.Cursor = writing ? Cursors.Cross : Cursors.Hand;
        if (!writing) _focusNote = null;
        CancelArea();
        ToolChanged?.Invoke(writing);
        Fit(false);
    }

    internal void RequestNote(ScreenPoint position, bool letter)
    {
        if (_layout is null || Original.Source is null) return;
        if (letter)
        {
            AnnotationRequested?.Invoke(_page, new ScreenRect(position.X, position.Y, 0, 0), AnnotationKind.Character, "");
            return;
        }
        var selected = PageAnnotationPolicy.At(ReadingGuideForPage(_page), position);
        if (selected is null || selected.SkipReason == ReadingGuide.PageImageReason)
        {
            Region.IsChecked = true;
            ToolChanged?.Invoke(true);
            Overlay.Cursor = Cursors.Cross;
            Message?.Invoke("这里没有识别到独立对象，已切换为框选。拖出想保留的范围。");
            return;
        }
        var kind = PageAnnotationPolicy.KindOf(selected.Kind);
        if (kind == AnnotationKind.Passage && PageAnnotationPolicy.InlineAt(selected, position) is { } span)
        {
            AnnotationRequested?.Invoke(_page, span.Rect, AnnotationKind.Equation, span.Text);
            return;
        }
        var text = selected.Text;
        if (kind is AnnotationKind.Figure or AnnotationKind.Table)
        {
            var target = kind == AnnotationKind.Figure ? DocumentBlockKind.FigureCaption : DocumentBlockKind.TableCaption;
            var nearest = ReadingGuideForPage(_page).Where(b => b.Kind == target &&
                Math.Min(b.Rect.Right, selected.Rect.Right) > Math.Max(b.Rect.Left, selected.Rect.Left))
                .Select(b => (Block: b, Gap: Math.Max(0, Math.Max(b.Rect.Top - selected.Rect.Bottom, selected.Rect.Top - b.Rect.Bottom))))
                .OrderBy(b => b.Gap).FirstOrDefault();
            if (nearest.Block is not null && nearest.Gap < 52) text = nearest.Block.Text;
        }
        AnnotationRequested?.Invoke(_page, selected.Rect, kind, text);
    }

    private void Note_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_layout?.Pages.FirstOrDefault(p => p.PageNumber == _page) is not { } page ||
            Original.Source is null) return;
        var point = e.GetPosition(Overlay);
        SetWriting(true);
        RequestNote(ToPaper(point, page), false);
        e.Handled = true;
    }

    private ScreenPoint ToPaper(Point point, DocumentPageInfo page) => new(
        point.X * page.Width / Math.Max(1, Overlay.ActualWidth),
        point.Y * page.Height / Math.Max(1, Overlay.ActualHeight));

    private void Area_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var point = e.GetPosition(Overlay);
        if (_dragStart is not { } start || !Overlay.IsMouseCaptured)
        {
            ShowHover(point);
            return;
        }
        Place(DragBox, Math.Min(start.X, point.X), Math.Min(start.Y, point.Y),
            Math.Abs(start.X - point.X), Math.Abs(start.Y - point.Y));
        DragBox.Visibility = Visibility.Visible;
    }

    internal void ShowHover(Point point)
    {
        Lens.Visibility = HoverBox.Visibility = Visibility.Collapsed;
        if (Original.Source is null || Overlay.ActualWidth < 1 || Overlay.ActualHeight < 1) return;
        if (Letter.IsChecked == true)
        {
            // 直接从已载入的原页取局部，放大镜与标注框本身不会进入截图。
            const double scale = 3.5;
            var w = 132 / scale;
            var h = 78 / scale;
            LensBrush.Viewbox = new Rect((point.X - w / 2) / Overlay.ActualWidth,
                (point.Y - h / 2) / Overlay.ActualHeight, w / Overlay.ActualWidth, h / Overlay.ActualHeight);
            Canvas.SetLeft(Lens, Math.Clamp(point.X + 165 < Overlay.ActualWidth ? point.X + 18 : point.X - 162,
                0, Math.Max(0, Overlay.ActualWidth - 144)));
            Canvas.SetTop(Lens, Math.Clamp(point.Y - 46, 0, Math.Max(0, Overlay.ActualHeight - 90)));
            Lens.Visibility = Visibility.Visible;
            return;
        }
        if (Annotate.IsChecked != true || _layout?.Pages.FirstOrDefault(p => p.PageNumber == _page) is not { } page) return;
        var position = ToPaper(point, page);
        if (PageAnnotationPolicy.At(ReadingGuideForPage(_page), position) is not { } selected ||
            selected.SkipReason == ReadingGuide.PageImageReason) return;
        var rect = PageAnnotationPolicy.InlineAt(selected, position)?.Rect ?? selected.Rect;
        var sx = Overlay.ActualWidth / page.Width;
        var sy = Overlay.ActualHeight / page.Height;
        Place(HoverBox, rect.X * sx - 2, rect.Y * sy - 2, rect.Width * sx + 4, rect.Height * sy + 4);
        HoverBox.Visibility = Visibility.Visible;
    }

    private void Overlay_Leave(object sender, System.Windows.Input.MouseEventArgs e) =>
        Lens.Visibility = HoverBox.Visibility = Visibility.Collapsed;

    internal void RequestArea(ScreenPoint start, ScreenPoint stop)
    {
        if (_layout?.Pages.FirstOrDefault(p => p.PageNumber == _page) is not { } page) return;
        var rect = PageAnnotationPolicy.Between(start, stop, page);
        if (rect.Width < 2 || rect.Height < 2)
        {
            Message?.Invoke("框选范围太小。点单个字符请用“单字”。");
            return;
        }
        AnnotationRequested?.Invoke(_page, rect, AnnotationKind.Area, "");
    }

    private void Area_Up(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is not { } start || _layout?.Pages.FirstOrDefault(p => p.PageNumber == _page) is not { } page) return;
        var from = ToPaper(start, page);
        var to = ToPaper(e.GetPosition(Overlay), page);
        CancelArea();
        RequestArea(from, to);
        e.Handled = true;
    }

    private void Area_Lost(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _dragStart = null;
        DragBox.Visibility = Visibility.Collapsed;
    }

    private void CancelArea()
    {
        Lens.Visibility = HoverBox.Visibility = Visibility.Collapsed;
        _dragStart = null;
        DragBox.Visibility = Visibility.Collapsed;
        if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();
    }

    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = width;
        element.Height = height;
    }

    private void DrawMarks(DocumentPageInfo page)
    {
        Marks.Children.Clear();
        if (page.Width <= 0 || page.Height <= 0) return;
        var sx = Page.Width / page.Width;
        var sy = Page.Height / page.Height;
        var byPage = _annotations.Where(n => n.Page == _page).OrderBy(n => n.Bounds.Top);
        var number = 0;
        var lastBadge = -28d;
        foreach (var item in byPage)
        {
            var focus = item.Id == _focusNote?.Id;
            var x = item.Bounds.X * sx;
            var y = item.Bounds.Y * sy;
            var rect = new Border
            {
                IsHitTestVisible = false,
                BorderThickness = new Thickness(focus ? 2 : 1.2), CornerRadius = new CornerRadius(3),
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(focus ? (byte)38 : (byte)13, 39, 75, 112))
            };
            rect.SetResourceReference(Border.BorderBrushProperty, focus ? "ReaderSun" : "ReaderAccent");
            Place(rect, x - 2, y - 2, item.Bounds.Width * sx + 4, item.Bounds.Height * sy + 4);
            Marks.Children.Add(rect);
            var badge = new Button
            {
                Content = (++number).ToString(), FontSize = 11, ToolTip = item.DisplayLabel,
                Style = (Style)FindResource("Action"), Padding = new Thickness(0), MinHeight = 21,
                Cursor = Cursors.Hand
            };
            var badgeY = Math.Clamp(Math.Max(lastBadge + 24, y - 3), 1, Math.Max(1, Page.Height - 23));
            Place(badge, Math.Max(2, x - 27), badgeY, 22, 22);
            lastBadge = badgeY;
            badge.Click += (_, e) => { MarkerClicked?.Invoke(item); e.Handled = true; };
            Marks.Children.Add(badge);
        }
    }
}
