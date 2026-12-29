using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Size = System.Windows.Size;

namespace LightTranslate.App;

public partial class MarginPaper
{
    internal PdfTextLayer TextLayer { get; private set; } = PdfTextLayer.Empty;
    internal PdfTextRange? TextSelection { get; private set; }
    internal event Action<string>? TextAction;
    private PdfCaret? _anchor, _end;
    private bool _wordPress, _dragged, _reverse, _forceBox;
    private bool _adjusting;
    private ScreenPoint _selectionOrigin;
    private readonly DispatcherTimer _scrollWhileSelecting = new(DispatcherPriority.Input)
        { Interval=TimeSpan.FromMilliseconds(32) };
    private readonly DispatcherTimer _clickDelay = new(DispatcherPriority.Input);
    private ScreenPoint _singlePoint;
    private bool _lookupAfterDelay;

    private void ConnectTextSelection()
    {
        _scrollWhileSelecting.Tick+=ScrollSelection;
        _clickDelay.Tick+=(_,_) =>
        {
            _clickDelay.Stop();
            if (!IsVisible || _busy || _press || !SendOnSelection || !Viewport.IsKeyboardFocusWithin) return;
            if (_lookupAfterDelay && TextSelection!=null) TextAction?.Invoke("Selected");
            else if (TextSelection==null && Window.GetWindow(this) is { IsActive:true }) SelectAt(_singlePoint);
        };
        Viewport.ScrollChanged+=(_,e)=>
        {
            if (e.OriginalSource==Viewport && TextSelection!=null) PositionTools();
        };
        // 输入框、译文和批注保留自己的文本选择与复制命令。
        PreviewMouseDown+=(_,_) =>
        {
            if (!Overlay.IsMouseOver && !TextTools.IsMouseOver) ClearTextSelection();
        };
        Overlay.MouseRightButtonUp+=(_,e)=>
        {
            if (TextSelection==null || _press) return;
            PositionTools();
            e.Handled=true;
        };
    }

    internal void ClearTextSelection()
    {
        _clickDelay.Stop();
        InlineSelection=false;
        TextSelection=null;
        SelectionInk.Data=null;
        TextTools.Visibility=Visibility.Collapsed;
    }

    internal bool CancelSelection()
    {
        if (_panStart.HasValue) { EndPan(); return true; }
        if (!_press && !_clickDelay.IsEnabled && TextSelection==null) return false;
        CancelGesture();
        ClearTextSelection();
        return true;
    }

    private void ResetTextLayer()
    {
        CancelGesture();
        ClearTextSelection();
        TextLayer=PdfTextLayer.Empty;
        Overlay.Cursor=Cursors.Arrow;
    }

    private void ActivateTextLayer(PdfTextLayer layer)
    {
        TextLayer=layer;
        if (Overlay.IsMouseOver && !_press) CursorAt(Mouse.GetPosition(Overlay),BoxModifier);
    }

    private static bool BoxModifier => (Keyboard.Modifiers&ModifierKeys.Alt)!=0;

    private string SelectionHelp=>TextLayer.Rows.Count==0 ? "从空白处拖框，截取原页做笔记" :
        "单击看段 · 双击选词 · 三击选段 · 空白处拖框取图";

    private void UpdatePicture(byte[]? bytes)
    {
        if (ReferenceEquals(PicturePreview.Tag,bytes)) return;
        PicturePreview.Tag=bytes;
        PicturePreview.Source=null;
        PictureFrame.Visibility=Visibility.Collapsed;
        if (bytes==null) return;
        try
        {
            using var stream=new System.IO.MemoryStream(bytes,false);
            var bitmap=new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth=680;
            bitmap.StreamSource=stream;
            bitmap.EndInit();
            bitmap.Freeze();
            PicturePreview.Source=bitmap;
            PictureFrame.Visibility=Visibility.Visible;
        }
        catch (Exception ex) when (ex is System.IO.IOException or FormatException or NotSupportedException or ArgumentException) { }
    }

    private PdfTextRange? WholePassage()
    {
        var block=PageAnnotationPolicy.At(_hit,_selectionOrigin);
        return block==null || block.Kind is DocumentBlockKind.Table or DocumentBlockKind.Figure or DocumentBlockKind.Formula
            ? null : TextLayer.ParagraphAt(_selectionOrigin,block.Rect);
    }

    internal bool ExpandPassage()
    {
        if (WholePassage() is not { } passage) return false;
        TextSelection=passage;
        _reverse=false;
        PaintTextSelection();
        TextAction?.Invoke("Expanded");
        return true;
    }

    private void CursorAt(Point p,bool box)
    {
        Overlay.Cursor=box ? Cursors.Cross : TextLayer.Hit(ToPaper(p))!=null ? Cursors.IBeam : Cursors.Arrow;
    }

    private void Begin(object sender,MouseButtonEventArgs e)
    {
        if (Original.Source==null) return;
        var p=e.GetPosition(Overlay);
        Viewport.Focus();
        var adjust = Keyboard.Modifiers == ModifierKeys.Shift && TextSelection != null && !_busy;
        if (!BoxModifier && !adjust && e.ClickCount==3)
        {
            ClearTextSelection();
            _selectionOrigin=ToPaper(p);
            if (ExpandPassage()) { e.Handled=true;return; }
        }
        if (!Overlay.CaptureMouse()) return;
        BeginGesture(p, BoxModifier, e.ClickCount == 2, adjust);
        e.Handled=true;
    }

    internal void BeginGesture(Point p, bool box, bool doubleClick, bool adjust = false)
    {
        if (adjust && !_busy && !box && TextSelection is { } range &&
            TextLayer.Hit(ToPaper(p), range.Start.Row) is { } at)
        {
            _clickDelay.Stop();
            _press = _dragged = _adjusting = true;
            _from = p;
            _end = null;
            _anchor = FixedEdge(range, at);
            TextTools.Visibility = Visibility.Collapsed;
            Hover.Visibility = Visibility.Collapsed;
            ExtendGesture(p);
            return;
        }
        ClearTextSelection();
        _press=true;
        _from=p;
        _end=null;
        _dragged=_reverse=false;
        _selectionOrigin=ToPaper(p);
        _forceBox=box;
        _anchor=box ? null : TextLayer.Hit(_selectionOrigin);
        _wordPress=doubleClick && _anchor!=null;
        Hover.Visibility=Visibility.Collapsed;
        if (_wordPress)
        {
            TextSelection=TextLayer.WordAt(ToPaper(p));
            PaintTextSelection();
        }
    }

    private void Move(object sender,MouseEventArgs e)
    {
        if (Original.Source==null) return;
        var p=e.GetPosition(Overlay);
        if (_press)
        {
            if (e.LeftButton!=MouseButtonState.Pressed) { CancelSelection(); return; }
            ExtendGesture(p);
            if (_anchor!=null && _dragged && !_wordPress) _scrollWhileSelecting.Start();
            return;
        }
        CursorAt(p,BoxModifier);
        var hit=PassageAt(ToPaper(p));
        if (_busy || TextSelection!=null || BoxModifier || hit==null || hit.Rect.IsEmpty || hit.Id==_active)
        { Hover.Visibility=Visibility.Collapsed; return; }
        var bounds = ColumnPreview(hit, ToPaper(p)) ?? hit.Rect;
        if (bounds.IsEmpty) { Hover.Visibility = Visibility.Collapsed; return; }
        var area = ToView(bounds);
        Place(Hover,area.X-1,area.Y-1);
        Hover.Width=area.Width+2;Hover.Height=area.Height+2;Hover.Visibility=Visibility.Visible;
    }

    internal void ExtendGesture(Point p)
    {
        if (!_press || _from is not { } start || _wordPress) return;
        var dx=Math.Abs(start.X-p.X);
        var dy=Math.Abs(start.Y-p.Y);
        if (!_dragged && dx<(_anchor==null?5:2.5) && dy<4) return;
        _dragged=true;
        if (_anchor is { } anchor)
        {
            var position=TextLayer.Hit(ToPaper(p),anchor.Row);
            if (position is not { } end || _end==end) return;
            _end = end;
            var selection = TextLayer.Select(anchor, end);
            if (_adjusting && selection == null) return;
            _reverse = end.Row < anchor.Row || end.Row == anchor.Row && end.Offset < anchor.Offset;
            TextSelection = selection;
            PaintTextSelection();
        }
        else if (!_busy)
        {
            Overlay.Cursor=Cursors.Cross;
            Place(Drag,Math.Min(start.X,p.X),Math.Min(start.Y,p.Y));
            Drag.Width=dx; Drag.Height=dy;
            Drag.Visibility=Visibility.Visible;
        }
    }

    // 选区外扩展临近的一端。选区内保留上次的锚点，跨行收回来也不会反选。
    private PdfCaret FixedEdge(PdfTextRange range, PdfCaret at)
    {
        var a = range.Start;
        var b = range.End;
        if (at.Row < a.Row || at.Row == a.Row && at.Offset <= a.Offset) return b;
        if (at.Row > b.Row || at.Row == b.Row && at.Offset >= b.Offset) return a;
        return _reverse ? b : a;
    }

    internal bool AdjustSelection(Key key)
    {
        if (_busy || _press || TextSelection is not { } range ||
            key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return false;
        _clickDelay.Stop();
        var anchor = _reverse ? range.End : range.Start;
        var edge = _reverse ? range.Start : range.End;
        var at = TextLayer.Step(edge, key is Key.Right or Key.Down, key is Key.Up or Key.Down);
        if (edge == at || TextLayer.Select(anchor, at) is not { } selected) return true;
        _reverse = at.Row < anchor.Row || at.Row == anchor.Row && at.Offset < anchor.Offset;
        TextSelection = selected;
        PublishAdjustment();
        var line = ToView(_reverse ? selected.Lines[0] : selected.Lines[^1]);
        var point = Overlay.TranslatePoint(new Point(_reverse ? line.Left : line.Right, line.Top), Viewport);
        var dx = Overflow(point.X, 0, Viewport.ViewportWidth);
        var dy = Overflow(point.Y, line.Height, Viewport.ViewportHeight);
        if (dx != 0) Viewport.ScrollToHorizontalOffset(Viewport.HorizontalOffset + dx);
        if (dy != 0) Viewport.ScrollToVerticalOffset(Viewport.VerticalOffset + dy);
        return true;

        static double Overflow(double p, double length, double limit) =>
            p < 8 ? p - 8 : Math.Max(0, p + length + 8 - limit);
    }

    private void PublishAdjustment()
    {
        if (TextSelection == null) return;
        var inline = InlineSelection || TextSelection.Lines.Length > 1;
        InlineSelection = false;
        PaintTextSelection();
        TextAction?.Invoke(inline ? "AdjustedInline" : "Adjusted");
    }

    private void ScrollSelection(object? sender,EventArgs e)
    {
        if (!_press) { _scrollWhileSelecting.Stop();return; }
        if (!Overlay.IsMouseCaptured || Mouse.LeftButton!=MouseButtonState.Pressed)
        { CancelSelection(); return; }
        var at=Mouse.GetPosition(Viewport);
        var width=Viewport.ViewportWidth;
        var height=Viewport.ViewportHeight;
        if (height<50 || width<80) return;
        static double Step(double value,double low,double high) =>
            Math.Clamp((value<low ? value-low : value>high ? value-high : 0)*.55,-22,22);
        var dy=Step(at.Y,12,height-12);
        var (left, right) = VisiblePaperX();
        var dx = Step(at.X, left + 8, right - 8);
        if (dy==0 && dx==0) return;
        if (dy!=0) Viewport.ScrollToVerticalOffset(Math.Clamp(Viewport.VerticalOffset+dy,
            Math.Min(PageTop,Viewport.VerticalOffset),
            Math.Max(Viewport.VerticalOffset,PageTop+Paper.Height+Strip.Margin.Top-Viewport.ViewportHeight)));
        if (dx!=0) Viewport.ScrollToHorizontalOffset(Viewport.HorizontalOffset+dx);
        ExtendGesture(Mouse.GetPosition(Overlay));
    }

    private void End(object sender,MouseButtonEventArgs e)
    {
        if (!_press) return;
        EndGesture(e.GetPosition(Overlay));
        e.Handled=true;
    }

    internal void EndGesture(Point p)
    {
        if (!_press || _from is not { } start || _page is not { } page) return;
        ExtendGesture(p);
        var textPress=_anchor!=null;
        var word=_wordPress;
        var drag=_dragged;
        var adjusted = _adjusting;
        CancelGesture();
        CursorAt(p,BoxModifier);
        if (textPress && (drag || word))
        {
            if (TextSelection!=null)
            {
                if (adjusted) { PublishAdjustment(); return; }
                PositionTools();
                if (word && SendOnSelection)
                {
                    // 三击选段时不能先查译第二击的单词。
                    _lookupAfterDelay=true;
                    _clickDelay.Interval=TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
                    _clickDelay.Start();
                }
                else TextAction?.Invoke("Selected");
            }
            return;
        }
        if (_busy) return;
        if (!drag)
        {
            // 开启即译时等系统双击间隔过去，避免双击一个词却先提交整段。
            if (textPress && SendOnSelection)
            {
                _lookupAfterDelay=false;
                _singlePoint=ToPaper(start);
                _clickDelay.Interval=TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
                _clickDelay.Start();
            }
            else SelectAt(ToPaper(start));
            return;
        }
        if (Math.Abs(start.X-p.X)<5 || Math.Abs(start.Y-p.Y)<4) return;
        var rect=PageAnnotationPolicy.Between(ToPaper(start),ToPaper(p),page);
        if (rect.Width<=2 || rect.Height<=1.5) return;
        var graphic=_hit.Any(b=>b.Kind is DocumentBlockKind.Figure or DocumentBlockKind.Table or DocumentBlockKind.Formula &&
            b.Rect.OverlapRatio(rect)>.65);
        if (!_forceBox || graphic) PictureRequested?.Invoke(page.PageNumber,rect);
        else Circled?.Invoke(page.PageNumber,rect);
    }

    private void CancelGesture()
    {
        _scrollWhileSelecting.Stop();
        _press = _wordPress = _dragged = _adjusting = false;
        _from=null;
        _end=_anchor=null;
        Hover.Visibility=Drag.Visibility=Visibility.Collapsed;
        if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();
    }

    private void StopDrag(object sender,MouseEventArgs e)
    {
        if (_press) CancelSelection();
    }

    private void PaintTextSelection()
    {
        if (TextSelection is not { } selection) {SelectionInk.Data=null; return;}
        var path=new StreamGeometry {FillRule=FillRule.Nonzero};
        using (var context=path.Open())
        {
            foreach (var line in selection.Lines)
            {
                var r=ToView(line);
                context.BeginFigure(new(r.Left,r.Top-1),true,true);
                context.LineTo(new(r.Right,r.Top-1),true,false);
                context.LineTo(new(r.Right,r.Bottom+1),true,false);
                context.LineTo(new(r.Left,r.Bottom+1),true,false);
            }
        }
        path.Freeze();
        SelectionInk.Data=path;
        PositionTools();
    }

    internal bool InlineSelection { get; private set; }

    internal void RestoreSelection(PdfTextRange range, bool inline)
    {
        InlineSelection = inline;
        if (inline) TextTools.Visibility = Visibility.Collapsed;
        TextSelection=range;
        PaintTextSelection();
    }

    private void PositionTools()
    {
        if (_press || InlineSelection || TextSelection is not { } selection || !IsVisible) return;
        var box=ToView(selection.Bounds);
        var origin=Overlay.TranslatePoint(new Point(),TextAdorner);
        var left=origin.X+box.Left;
        var right=origin.X+box.Right;
        var top=origin.Y+box.Top;
        var bottom=origin.Y+box.Bottom;
        var (paperLeft, paperRight) = VisiblePaperX();
        var leftRoom = paperLeft;
        var rightRoom = Viewport.ViewportWidth - paperRight;
        var minX = paperLeft + 4;
        var maxX = paperRight - 4;
        var height=Viewport.ViewportHeight;
        if (bottom<0 || top>height || right<minX || left>maxX || maxX-minX<60 || height<55)
        { TextTools.Visibility=Visibility.Collapsed; return; }
        TextTools.MaxWidth=maxX-minX;
        TextTools.Visibility=Visibility.Visible;
        TextTools.Measure(new Size(TextTools.MaxWidth,double.PositiveInfinity));
        var size=TextTools.DesiredSize;
        var end=ToView(_reverse ? selection.Lines[0] : selection.Lines[^1]);
        var x=Math.Clamp(origin.X+(_reverse?end.Left:end.Right)-size.Width*.5,minX,Math.Max(minX,maxX-size.Width));
        var above=top-size.Height-7;
        var below=bottom+7;
        double y;
        if (above>=2 && (_reverse || selection.Lines.Length==1 || below+size.Height>height-2)) y=above;
        else if (below+size.Height<=height-2) y=below;
        else
        {
            // 选文跨越整个视口时优先移至旁边，保留首尾两行可读。
            y=Math.Clamp(origin.Y+end.Top,3,Math.Max(3,height-size.Height-3));
            if (right+7+size.Width<maxX) x=right+7;
            else if (left-7-size.Width>minX) x=left-7-size.Width;
            else if (rightRoom >= leftRoom && rightRoom > 150)
            {
                TextTools.MaxWidth = rightRoom - 14;
                x=maxX+10;
                y=6;
            }
            else if (leftRoom > 150)
            {
                TextTools.MaxWidth = leftRoom - 14;
                x=6;
                y=6;
            }
        }
        Place(TextTools,x,y);
    }

    private void TextTool_Click(object sender,RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag:string action } || TextSelection==null) return;
        _clickDelay.Stop();
        if (action=="Dismiss") {ClearTextSelection();Viewport.Focus();return;}
        TextAction?.Invoke(action);
    }
}
