using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using Canvas = System.Windows.Controls.Canvas;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using UserControl = System.Windows.Controls.UserControl;
using Brushes = System.Windows.Media.Brushes;
using Path = System.Windows.Shapes.Path;

namespace LightTranslate.App;

internal sealed record MarginPassage(string Key,int Page,ScreenRect Bounds,string Label,
    string Source,string Target,string Comment,bool CanTranslate,bool Area,bool Saved,string Warning="",
    bool Graphic=false, byte[]? Picture=null, PageAnnotation? DraftImage=null,
    IReadOnlyList<ScreenRect>? TextLines = null, MarginMarkup? Markup = null);

public partial class MarginPaper : UserControl
{
    internal event Action<string>? Requested;
    internal event Action<string>? Chosen;
    internal event Action<int,ScreenRect>? Circled;
    internal event Action<int,ScreenRect>? PictureRequested;
    internal DocumentBlock? AbstractBlock => _hit.FirstOrDefault(b=>b.Kind==DocumentBlockKind.Abstract &&
        !AcademicParagraphs.IsAbstractLabel(b.Text) && ReadingGuide.CanTranslate(b));
    internal event Action<string,string>? Changed;
    internal event Action<string,double?,bool?>? Moved;
    internal event Action<string>? FixedChanged;
    internal event Action<MarginSides>? LanesChanged;
    private IReadOnlyDictionary<string,bool> _left = new Dictionary<string,bool>();
    private IReadOnlySet<string> _pinned = new HashSet<string>();
    private MarginSides _sides;
    private double _leftWidth, _rightWidth;
    private bool _compactLeft, _two;
    private bool? _autoTwo;
    private bool SingleLeft => _sides==MarginSides.Left || _sides==MarginSides.Auto && _compactLeft;
    internal bool TwoSided=>_two;
    internal bool NoteOnLeft => Selected!=null && LeftSide(Selected);
    private Point? _moving;
    private bool? _otherSide;
    private bool _opened, _all, _dismissWelcome;
    private bool Crowded => !_all && Viewport.ViewportHeight<535 && _items.Count>2;
    private bool LeftSide(MarginPassage item) => _two ?
        _left.GetValueOrDefault(item.Key,item.Bounds.CenterX<(_page?.Width??0)*.49)
        : SingleLeft;
    internal event Action<int>? PageRequested;
    internal event Action? PositionChanged;
    private PdfReadingPosition? _lastPosition;
    private int _positionRevision;
    private readonly Dictionary<string,FrameworkElement> _other = [];
    private (MarginPassage Item, bool Pinned)[] _snippets = [];
    private bool _lastOpenAll, _lastCrowded;
    private int _lastTotal;
    private IDocumentPageRenderer? _renderer;
    private DocumentLayout? _book;
    private DocumentPageInfo? _page;
    private IReadOnlyList<DocumentBlock> _hit = [];
    private IReadOnlyList<MarginPassage> _items = [];
    private IReadOnlyDictionary<string,double> _positions = new Dictionary<string,double>();
    private string? _active;
    private double _scale=1,_sx,_sy,_lane,_preferred,_manualY=double.NaN;
    private double? _previewTop;
    private bool _whole,_updating,_placing,_busy,_offline,_press;
    private Point? _from;
    internal int CurrentPage => _page?.PageNumber ?? 0;
    internal MarginPassage? Selected => _items.FirstOrDefault(x=>x.Key==_active);
    internal int Count => _items.Count;
    internal IEnumerable<string> PlacedKeys=>_items.Select(x=>x.Key);
    internal bool IsTyping => Comment.IsKeyboardFocusWithin || RegionText.IsKeyboardFocusWithin || PageNumber.IsKeyboardFocusWithin;
    internal bool SendOnSelection => !_offline && Auto.IsChecked==true && Auto.IsEnabled &&
        Auto.IsVisible && Auto.ActualWidth>0 && FullyInsideToolbar();

    private bool FullyInsideToolbar()
    {
        var p=Auto.TranslatePoint(new Point(),this);
        return p.X>=0 && p.Y>=0 && p.X+Auto.ActualWidth<=ActualWidth+1 && p.Y+Auto.ActualHeight<=ActualHeight+1;
    }

    internal double ActiveCenterY() => Selected is { } item ?
        Overlay.TranslatePoint(new Point(0,item.Bounds.CenterY*_sy),Viewport).Y : 0;

    internal bool TargetInView()
    {
        if(!Note.IsVisible || Selected is not { } selected || selected.Page!=CurrentPage) return false;
        var viewport=new Rect(0,0,Viewport.ViewportWidth,Viewport.ViewportHeight);
        var card=new Rect(Note.TranslatePoint(new Point(),Viewport),Note.RenderSize);
        if (card.IntersectsWith(viewport)) return true;
        var block=ToView(selected.Bounds);
        var topLeft=Overlay.TranslatePoint(new Point(block.X,block.Y),Viewport);
        return Original.Source!=null && viewport.IntersectsWith(new Rect(topLeft,new Size(block.Width,block.Height)));
    }

    public MarginPaper()
    {
        InitializeComponent();
        ConnectMarkup();
        ConnectTextSelection();
        ConnectPanning();
        Viewport.ScrollChanged += (_,e) =>
        {
            if (e.OriginalSource!=Viewport || _zooming) return;
            if (e.VerticalChange!=0) FollowScroll();
            if (e.HorizontalChange!=0 || e.VerticalChange!=0)
            {
                CapturePosition();
                PositionChanged?.Invoke();
            }
        };
    }
    internal PdfReadingPosition? CapturePosition()
    {
        if (CurrentPage<1) return null;
        if (!IsVisible || !double.IsFinite(Paper.Width) || Paper.Width<=0 || Paper.Height<=0 ||
            Viewport.ViewportHeight<=0 || Viewport.ViewportWidth<=0)
            return _lastPosition?.Page==CurrentPage ? _lastPosition : null;
        var pos=Paper.TranslatePoint(new Point(),Viewport);
        var center=Viewport.ScrollableWidth<1 ? .5 :
            Math.Clamp((Viewport.ViewportWidth*.5-pos.X)/Paper.Width,0,1);
        var line=Math.Max(0,(Viewport.ViewportHeight*.4-pos.Y)/Paper.Height);
        return _lastPosition=new(CurrentPage,_scale,_whole,center,line);
    }

    internal void RestorePosition(PdfReadingPosition? view)
    {
        if (view==null || view.Page!=CurrentPage || !double.IsFinite(view.Scale) ||
            !double.IsFinite(view.CenterX) || !double.IsFinite(view.ReadingY) ||
            view.Scale is <.59 or >2.41 || view.CenterX is <0 or >1 || view.ReadingY<0) return;
        _scale=Math.Clamp(view.Scale,.6,2.4);
        _whole=view.Whole;
        var revision=++_positionRevision;
        Fit();
        // 等待页边、滚动条和原纸尺寸确定，旧页面排队的定位不能覆盖当前页。
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || revision!=_positionRevision || CurrentPage!=view.Page) return;
            Viewport.UpdateLayout();
            if (CapturePosition() is not { } current) return;
            var x=Viewport.HorizontalOffset+(view.CenterX-current.CenterX)*Paper.Width;
            var y=Viewport.VerticalOffset+(view.ReadingY-current.ReadingY)*Paper.Height;
            Viewport.ScrollToHorizontalOffset(Math.Clamp(x,0,Viewport.ScrollableWidth));
            Viewport.ScrollToVerticalOffset(Math.Clamp(y,0,Viewport.ScrollableHeight));
        },System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static void Place(FrameworkElement child,double left,double top)
    { Canvas.SetLeft(child,left); Canvas.SetTop(child,top); }

    internal void Reset()
    {
        EndPan();
        ResetStrip();
        _book=null;
        _page=null;
        _lastPosition=null;
        _positionRevision++;
        _active=null;
        _hit=[];
        _items=[];
        _snippets=[];
        _other.Clear();
        Others.Children.Clear(); Boxes.Children.Clear(); Threads.Children.Clear();
        _scale=1; _all=_whole=_compactLeft=false;OpenAll.Content="展开本页"; _preferred=0;
        _autoTwo=null;
        _dismissWelcome=false;
        _previewTop=null;
        Numbers.Children.Clear();
        Auto.IsChecked=false;
        Original.Source=null;
        UpdatePicture(null);
        NoteTools.Display(null, null);
        NoteMath.Text = "";
        ResetTextLayer();
        _updating=true;
        RegionText.Clear(); Comment.Clear(); Excerpt.Text=Translated.Text="";
        Note.Visibility=Visibility.Collapsed;
        _updating=false;
        CancelGesture();
    }
    internal void SetBusy(bool busy,bool offline)
    {
        var resume=_busy && !busy && (LocalOffset>Sheet.Height || LocalOffset+Viewport.ViewportHeight<0);
        _busy=busy;
        if (resume && IsVisible) Dispatcher.BeginInvoke(FollowScroll,System.Windows.Threading.DispatcherPriority.Background);
        _offline=offline;
        Auto.Visibility=Show(!offline);
        FindText.Visibility=Show(!offline);
        FindText.IsEnabled=MarkText.IsEnabled=!busy;
        if (busy) _clickDelay.Stop();
        Translate.Visibility=Show(!offline && Selected?.CanTranslate==true);
        Translate.IsEnabled=!busy && (Selected?.Source.Length > 0 || RegionText.Text.Trim().Length>0);
        Write.IsEnabled=Collect.IsEnabled=TakePage.IsEnabled=ReferenceLink.IsEnabled=!_busy;
        Copy.IsEnabled=!busy && (Selected?.Target.Length>0 || Selected?.Source.Trim().Length>0);
        RegionText.IsReadOnly=busy;
        QuickMarks.IsEnabled = PendingMarks.IsEnabled = DrawPicture.IsEnabled = NoteIndex.IsEnabled = !busy;
        Underline.IsEnabled = FormulaSource.IsEnabled = PendingPaste.IsEnabled = !busy;
        Previous.IsEnabled=!busy && CurrentPage>1;
        Next.IsEnabled=!busy && CurrentPage < (_book?.PageCount??0);
        PageNumber.IsEnabled=Auto.IsEnabled=!busy;
    }
    // 第一段输出会改变卡片结构，仍走 Display。后续只更新文字，尺寸变化由 NoteSize 重新布局。
    internal bool UpdatePreview(string key,string text)
    {
        if (!_busy || !IsVisible || !Translated.IsVisible || _active!=key || text.Length==0 ||
            _placing || _updating || Selected is not { Target.Length:>0 } previous) return false;
        if (previous.Target==text) return true;
        var items=_items.ToArray();
        var index=Array.IndexOf(items,previous);
        if (index<0) return false;
        items[index]=previous with { Target=text };
        _items=items;
        Translated.Text=text;
        return true;
    }

    internal void Display(IDocumentPageRenderer renderer, DocumentLayout book,int page,
        IReadOnlyList<DocumentBlock> hit,IReadOnlyList<MarginPassage> items, string? active,
        IReadOnlyDictionary<string,double> positions, IReadOnlyDictionary<string,bool> left,
        IReadOnlySet<string> pinned, MarginSides sides, bool reveal, bool canCollect)
    {
        var changed = _book != book || CurrentPage!=page;
        var newTarget = changed || _active != active;
        if(changed) { _all=false;OpenAll.Content="展开本页"; }
        _renderer=renderer; _book=book;
        _page=book.Pages.FirstOrDefault(p=>p.PageNumber==page);
        if (_page==null) return;
        _hit=hit; _items=items; _positions=positions; _active=active;
        PageNumber.Text=page.ToString(); Total.Text="/ "+book.PageCount;
        if(newTarget || reveal) ClearTextSelection();
        if(newTarget) { _positionRevision++; _manualY=double.NaN; _previewTop=null; _opened=false; }
        _left=left;_pinned=pinned;_sides=sides;
        if(active!=null && _left.TryGetValue(active,out var explicitLeft))_compactLeft=explicitLeft;
        _updating=true;
        try
        {
            LayoutMode.SelectedIndex=(int)sides;
            Collect.Visibility=Show(canCollect);
            Note.Visibility=Show(Selected!=null);
            if (items.Count>0) _dismissWelcome=true;
            Welcome.Visibility=Show(items.Count==0 && page==1 && !_dismissWelcome);
            if (Selected is { } chosen)
            {
                NameLine.Text = MarginNoteTools.Symbol(chosen.Markup?.Symbol ?? MarginSymbol.None) + chosen.Label;
                ShowMarkup(chosen);
                UpdatePicture(chosen.Picture);
                var copyLabel=chosen.Target.Length>0?"复制译文":"复制原文";
                Copy.ToolTip=chosen.Graphic ? copyLabel : copyLabel+"　按住 Shift 点击可附页码和位置  Ctrl+Shift+C";
                System.Windows.Automation.AutomationProperties.SetName(Copy,copyLabel);
                Align.Visibility=Show(_positions.ContainsKey(chosen.Key) || _left.ContainsKey(chosen.Key));
                StayOpen.ToolTip=_pinned.Contains(chosen.Key)?"取消固定":"固定译注。窄窗多卡显示摘要，点开可读全文。";
                PushPin.SetResourceReference(Path.StrokeProperty,_pinned.Contains(chosen.Key)?"ReaderSun":"ReaderSubtle");
                StayOpen.SetResourceReference(BackgroundProperty,_pinned.Contains(chosen.Key)?"ReaderSunSoft":"ReaderPaper");
                var translated=chosen.Target.Length>0;
                var editable=chosen.Area && !chosen.Saved && chosen.DraftImage==null;
                RegionText.Visibility=Show(editable);
                if (RegionText.Text!=chosen.Source) RegionText.Text=editable ? chosen.Source : "";
                Excerpt.Text = !editable && (!translated || _opened) ? chosen.Source : "";
                Excerpt.MaxHeight=_opened ? double.PositiveInfinity : 94;
        
                Excerpt.Visibility=Show(!editable && (!translated || _opened) && chosen.Source.Length>0);
                Translated.Visibility=Show(translated);
                if (Translated.Text!=chosen.Target) Translated.Text=chosen.Target;
                ShowExcerpt.Visibility=Show(!editable && chosen.Source.Length>0 && (translated||chosen.Source.Length>98));
                Translate.Style=(Style)FindResource(translated?"SideAction":"Action");
                Translate.ToolTip=chosen.Area ? "发送选框内已核对的文字与命中术语，不发送原图" :
                    "仅发送本段、文献标题、小节和命中术语";
                Personal.Visibility=Show(!editable && !chosen.Graphic);
                Write.Visibility = Visibility.Visible;
                Write.Content = chosen.DraftImage != null ? "保留原图" : chosen.Graphic ? "取图写笔记" :
                    chosen.Saved ? "笔记" : "写笔记";
                Write.ToolTip = chosen.Graphic ? "保留原页图像" : "定位到本条笔记  E";
                if (Comment.Text!=chosen.Comment) Comment.Text=chosen.Comment;
                NoteStatus.Text = chosen.Warning.Length>0 ? chosen.Warning : editable ? 
                    "仅发送选中文字与命中术语。翻译或写笔记后保存这处选框。" :
                    chosen.DraftImage != null ? "写字、粘图或标记后保留原图。" :
                    chosen.Picture!=null ? "" :
                    chosen.Graphic ? "保留整张原图，可直接收录或标注。" :
                    !translated && !chosen.CanTranslate ? "原文保留，可直接做笔记。" : "";
                NoteStatus.Visibility=Show(NoteStatus.Text.Length>0);
                if (newTarget) NoteScroll.ScrollToHome();
            }
            if (Selected == null) { UpdatePicture(null); NoteTools.Display(null, null); }
            Help.Text=offlineHelp();
            SetBusy(_busy,_offline);
            RebuildSnippets();
        }
        finally { _updating=false; }
        if(changed || !_frames.ContainsKey(page))
        {
            ResetTextLayer();
            Original.Source=null;
            _ = LoadPageAsync(_page);
        }
        Fit();
        if (!_following && (newTarget || reveal)) EnsureActive(reveal);
        if (!_following && changed && !reveal) ScrollToCurrent();
        string offlineHelp()=> "单击看整段，双击选词，三击选整段。拖选文字，或从空白处拖框截图，直接在页边记笔记。";
    }

    private void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(IsVisible) Fit();
        else { EndPan(); CancelGesture(); ClearTextSelection(); }
    }
    private void ViewportChanged(object sender,SizeChangedEventArgs e)
    {
        _previewTop=null;
        Fit();
    }
    private void NoteSize(object sender,SizeChangedEventArgs e)
    {
        if(!_placing && !_updating) ArrangeNotes();
    }
    private void Fit()
    {
        if (!IsVisible || _page is not { Width:>0,Height:>0 } page || Viewport.ActualWidth<140) return;
        var width=Math.Max(468,Viewport.ActualWidth-43);
        var automatic=_sides==MarginSides.Auto;
        if (automatic)
        {
            // 在临界宽度附近反复调整时保留当前布局。
            var dual=width>=(_autoTwo switch {true=>1080,false=>1120,_=>1090});
            if (_autoTwo==true && !dual && Selected!=null) _compactLeft=NoteOnLeft;
            _autoTwo=dual;
        }
        _two = _sides==MarginSides.Both || automatic && _autoTwo==true;
        var auto=_two?width*.222:width*.32;
        var min=_two?212:245;
        var max=_two?Math.Min(480,width*.282):Math.Min(530,width*.47);
        _lane=Math.Clamp(_preferred>0?_preferred:auto,min,Math.Max(min,max));
        var other=0d;
        if (automatic && _preferred==0 && width>656/.68)
        {
            // 先为另一侧分配留白，切换栏数时不突然改变原纸字号。
            const double paper=656;
            var reserve=width-Math.Max(paper,width*.556);
            var split=Math.Clamp((width-paper/.68)/(1080-paper/.68),0,1);
            _lane=Math.Min(480,reserve*(1-.5*split));
            other=Math.Max(0,reserve-_lane);
        }
        _leftWidth = _two || SingleLeft ? _lane : other;
        _rightWidth = _two || !SingleLeft ? _lane : other;
        var available=Math.Max(333,width-_leftWidth-_rightWidth);
        var paperW=available*_scale;
        if(_whole) paperW=Math.Min(available,Math.Max(150,Viewport.ActualHeight-37)*page.Width/page.Height);
        // 适宽时的纸面是缩放基准。放大优先使用页边留白，手动设置的边栏宽度保持不变。
        if (paperW > available && _preferred == 0)
        {
            var spare = Math.Max(0, width - paperW);
            _lane = Math.Clamp(spare / (_two ? 2 : 1), Math.Min(min, _lane), _lane);
            var empty = _two ? 0 : Math.Max(0, spare - _lane);
            _leftWidth = _two || SingleLeft ? _lane : empty;
            _rightWidth = _two || !SingleLeft ? _lane : empty;
        }
        var paperH=paperW*page.Height/page.Width;
        if (Math.Abs(Paper.Width-(paperW+2))>.5) _previewTop=null;
        Paper.Width=paperW+2;Paper.Height=paperH+2;
        Place(Paper,_leftWidth,0);
        Sheet.Width=Paper.Width+_leftWidth+_rightWidth;
        LayoutStrip(available);
        _sx=paperW/page.Width; _sy=paperH/page.Height;
        if (TextSelection!=null) PaintTextSelection();
        Zoom.Content=_whole?"适宽":Math.Abs(_scale-1)<.01?"适宽":_scale.ToString("P0");
        Note.Width=_lane-26;
        AdaptCard();
        Translated.ReadingScale=_lane<295?.90:.99;
        // 超长译文在卡内滚动，标题和操作保持可用。展开原文或手动编辑仍可滚动查看完整内容。
        if (_lastCrowded!=Crowded) RebuildSnippets();
        var shortPreview=Crowded && Selected is { Area:false, Saved:false } && !_opened;
        Excerpt.MaxHeight=_opened?double.PositiveInfinity:shortPreview?66:94;
        var illustrated = Selected?.Markup?.Pictures.Count > 0 || Selected?.Picture != null;
        NoteScroll.MaxHeight = illustrated
            ? Math.Clamp(Viewport.ViewportHeight * (Crowded ? .62 : .81) - 112, 165, 670)
            : Selected?.Target.Length > 0 || _opened
                ? Crowded ? 122 : Math.Clamp(Viewport.ViewportHeight * .65 - 120, 142, 580)
                : Math.Clamp(Viewport.ActualHeight * .5, 205, 540);
        Welcome.Width=_lane-48;
        var room=ActualWidth-MarginTools.Margin.Right;
        Instructions.Text = _scale > 1 && Sheet.Width + Strip.Margin.Left + Strip.Margin.Right > Viewport.ViewportWidth
            ? "空格拖动或中键拖动平移 · Shift+滚轮横移" : SelectionHelp;
        NoteIndex.Visibility = Show(_noteCount > 0 && room > 830);
        Instructions.Visibility = Show(room > (NoteIndex.Visibility == Visibility.Visible ? 1100 : 986));
        OpenAll.Visibility = Show(room > (NoteIndex.Visibility == Visibility.Visible ? 933 : 820) && _items.Count > 1);
        FitPage.Visibility=Show(room>707);
        TakePage.Visibility=Show(room>730);
        LayoutMode.Visibility=Show(room>630);
        Auto.Visibility=Show(!_offline);
        LeftPaperLane.Visibility=LeftSplitter.Visibility=Show(_two || SingleLeft);
        SidePaper.Visibility=Splitter.Visibility=Show(_two || !SingleLeft);
        Direction.Data=(Geometry)FindResource(NoteOnLeft?"IArrow":"IBack");
        SwitchLane.ToolTip=NoteOnLeft?"移到右侧":"移到左侧";
        ArrangeNotes();
    }
    private void LayoutChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_updating || LayoutMode.SelectedIndex<0)return;
        var next=(MarginSides)LayoutMode.SelectedIndex;
        if(next==_sides)return;
        _autoTwo=null; _previewTop=null;
        _preferred=0;_compactLeft=next==MarginSides.Left;
        LanesChanged?.Invoke(next);
        EnsureActive(false);
    }

    private void RebuildSnippets()
    {
        // 单段流式更新只改变当前卡片。比较不可变快照，避免重建其他卡片的排版和公式。
        var snippets=_items.Where(x=>x.Key!=_active).Select(x=>(x,_pinned.Contains(x.Key))).ToArray();
        if (_lastOpenAll==_all && _lastCrowded==Crowded && _lastTotal==_items.Count &&
            _snippets.SequenceEqual(snippets)) return;
        _snippets=snippets;
        _lastCrowded=Crowded;
        _lastOpenAll=_all;
        _lastTotal=_items.Count;
        _other.Clear();
        Others.Children.Clear();
        var dense = _items.Count>12;
        foreach(var (item,pinned) in snippets)
        {
            var button = new Button {Style=(Style)FindResource("Bare"),Padding=new Thickness(6,4,5,5),
                HorizontalContentAlignment=System.Windows.HorizontalAlignment.Stretch,
                ToolTip=item.Label+"　"+ReadingGuide.Snippet(item.Target.Length>0?item.Target:item.Source,length:112)};
            var line=new StackPanel();
            var dock=new DockPanel();
            var badge=new TextBlock {Style=(Style)FindResource("TypeIndex"),MinWidth=28,VerticalAlignment=VerticalAlignment.Center};
            badge.SetResourceReference(TextBlock.ForegroundProperty,"ReaderAccent");
            dock.Children.Add(badge);
            var previewPin=Crowded && pinned;
            var fixedOpen=!Crowded && (pinned || _all || _items.Count<=4 && item.Target.Length is >0 and <118);
            var hasNote=!string.IsNullOrWhiteSpace(item.Comment);
            var symbol = MarginNoteTools.Symbol(item.Markup?.Symbol ?? MarginSymbol.None);
            var pictures = item.Markup?.Pictures.Count ?? 0;
            if (item.Markup is { Color: not MarginColor.Auto } mark)
                badge.Foreground = new SolidColorBrush(MarginNoteTools.Tone(mark.Color));
            var summary=previewPin && item.Target.Length>0 ? item.Target :
                hasNote ? item.Comment : item.Target.Length>0 ? item.Target : item.Source;
            var pinLabel=previewPin?"　·　固定，点开全文":pinned?"　·　固定":"";
            dock.Children.Add(new TextBlock {Text=dense&&!fixedOpen&&!previewPin?ReadingGuide.Snippet(summary,length:53):
                symbol + item.Label + (pictures > 0 ? $" · {pictures} 张图" : hasNote ? "　·　有笔记" : "") + pinLabel,
                TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold,FontSize=13});
            line.Children.Add(dock);
            var content=line;
            if (fixedOpen)
            {
                content=new StackPanel();
                var scroll=new ScrollViewer
                {
                    Content=content, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Focusable=false
                };
                line.Children.Add(scroll);
            }
            if(fixedOpen && item.Target.Length>0)
            {
                var pair=new MathTextView{Role=ReadingRole.Translation,ReadingScale=.90,Text=item.Target,IsHitTestVisible=false,Margin=new Thickness(0,5,1,0)};
                content.Children.Add(pair);
            }
            if((!dense || fixedOpen || previewPin) && summary.Length>0 && (!fixedOpen || hasNote || item.Target.Length==0))
            {
                if (fixedOpen && hasNote)
                    content.Children.Add(new TextBlock
                    {
                        Text = "我的笔记",
                        Style = (Style)FindResource("Quiet"),
                        Margin = new Thickness(0, 6, 0, 0)
                    });
                if (summary.Length <= 24000 && (fixedOpen || summary.Length < 250) &&
                    Core.Text.MathTextParser.ParseForDisplay(summary).Any(p => p.Kind != Core.Text.MathTextKind.Text))
                {
                    content.Children.Add(new MathTextView
                    {
                        Role = ReadingRole.Translation,
                        ReadingScale = .88,
                        Text = summary,
                        IsHitTestVisible = false,
                        EnableFormulaInteraction = false,
                        MaxHeight = fixedOpen ? double.PositiveInfinity : 52
                    });
                }
                else content.Children.Add(new TextBlock
                {
                    Text = fixedOpen ? summary : ReadingGuide.Snippet(summary, length: 110),
                    Style = (Style)FindResource("Quiet"),
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("BookText"),
                    FontSize = 14,
                    LineHeight = 21,
                    MaxHeight = fixedOpen ? double.PositiveInfinity : 44,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            if (fixedOpen && item.Markup?.Pictures.FirstOrDefault() is { } image &&
                PreviewImages.Convert(image.Preview, typeof(ImageSource), null!, System.Globalization.CultureInfo.CurrentCulture)
                    is ImageSource source)
            {
                var thumbnail = new System.Windows.Controls.Image
                {
                    Source = source,
                    Stretch = Stretch.Uniform,
                    MaxHeight = 114,
                    Margin = new Thickness(0, 5, 0, 0)
                };
                RenderOptions.SetBitmapScalingMode(thumbnail, BitmapScalingMode.HighQuality);
                content.Children.Add(thumbnail);
            }
            button.Content=line;button.Tag=badge;
            button.Click+=(_,_)=>Chosen?.Invoke(item.Key);
            button.SetResourceReference(BorderBrushProperty,"ReaderLine");
            button.BorderThickness=new Thickness(0,0,0,1);
            _other[item.Key]=button;
            Others.Children.Add(button);
        }
    }

    private void ArrangeNotes()
    {
        if (_placing || _updating || !IsVisible || _page==null || _sx<=0 || _lane<=0 || !double.IsFinite(Paper.Height)) return;
        _placing=true;
        try
        {
            // 侧栏、连线和卡片全部使用纸面坐标，横向移动时和 PDF 一起滚动。
            var l = Canvas.GetLeft(Paper);
            var r = l + Paper.Width;
            LeftPaperLane.Width = _leftWidth;
            SidePaper.Width = _rightWidth;
            Place(LeftPaperLane, 0, 0);
            Place(LeftSplitter, l - 3, 0);
            Place(SidePaper, r, 0);
            Place(Splitter, r - 3, 0);
            Place(Welcome, _two || !SingleLeft ? r + 23 : 22, 50);
            var height = Paper.Height;
            Boxes.Children.Clear(); Threads.Children.Clear(); Numbers.Children.Clear();
            foreach(var onLeft in new[]{true,false})
            {
                var indices=Enumerable.Range(0,_items.Count).Where(i=>LeftSide(_items[i])==onLeft).ToArray();
                if(indices.Length==0)continue;
                var x = onLeft ? 9 : r + 17;
                var placements=new List<MarginPlacement>();
                var chosen=-1;
                for(var k=0;k<indices.Length;k++)
                {
                    var i=indices[k];
                    var item=_items[i];
                    var active=item.Key==_active;
                    var element=active?(FrameworkElement)Note:_other[item.Key];
                    element.Width=_lane-26;
                    var index=(i+1).ToString("00");
                    if(active) { Number.Text=index; chosen=k; }
                    else if(element.Tag is TextBlock badge) badge.Text=index;
                    if (!active && element is Button { Content:StackPanel line } && line.Children.Count>1)
                    {
                        if (line.Children[1] is ScrollViewer inner)
                        {
                            var rich = item.Markup?.Pictures.Count > 0 || item.Comment.Length > 0 && item.Target.Length > 0;
                            var share = _all ? .5 : rich && _pinned.Contains(item.Key) ? .45 : .26;
                            inner.MaxHeight = Math.Clamp(Viewport.ViewportHeight * share - 34, 64, rich ? 395 : 310);
                        }
                        else if (line.Children[1] is FrameworkElement sample)
                            sample.Visibility=Show(!Crowded || _pinned.Contains(item.Key));
                    }
                    element.Measure(new Size(element.Width,double.PositiveInfinity));
                    var desired = active && double.IsFinite(_manualY) ? _manualY :
                        _positions.TryGetValue(item.Key,out var fraction) ? fraction*Paper.Height : item.Bounds.Top*_sy-10;
                    var heightNeeded=Math.Ceiling(Math.Max(20,element.DesiredSize.Height));
                    if (active && !double.IsFinite(_manualY) && !_positions.ContainsKey(item.Key))
                        desired=PreviewTop(item,desired,heightNeeded);
                    placements.Add(new(Math.Max(0,desired),heightNeeded));
                }
                var tops=MarginLayout.Arrange(placements,Paper.Height-18,chosen);
                height=Math.Max(height,tops[^1]+placements[^1].Height+18);
                for(var k=0;k<indices.Length;k++)
                {
                    var i=indices[k];
                    var item=_items[i];
                    var active=chosen==k;
                    var widget=active?(FrameworkElement)Note:_other[item.Key];
                    var top=tops[k]+8;
                    if (active && !double.IsFinite(_manualY) && !_positions.ContainsKey(item.Key))
                    {
                        // 同侧已有多张卡时，按标题和操作区的实际尺寸给正文留出可滚动空间。
                        var visibleTop=top+Strip.Margin.Top-LocalOffset;
                        var controls=Note.DesiredSize.Height-NoteScroll.DesiredSize.Height;
                        var available=Viewport.ViewportHeight-visibleTop-controls-8;
                        if (visibleTop>=0 && available>=64 && available<NoteScroll.MaxHeight)
                            NoteScroll.MaxHeight=Math.Floor(available);
                    }
                    Place(widget,x,top);
                    var accent = AccentFor(item, active);
                    if (item.TextLines is { Count: > 0 } lines)
                    {
                        var underlineOnly = item.Markup?.UnderlineOnly == true;
                        if (!underlineOnly)
                            Boxes.Children.Add(new Path
                            {
                                Data = LinePath(lines),
                                Fill = new SolidColorBrush(accent),
                                Opacity = item.Markup is { Color: not MarginColor.Auto } ? .23 : active ? .12 : .055
                            });
                        Boxes.Children.Add(new Path
                        {
                            Data = LinePath(lines, underline: true), Stroke = new SolidColorBrush(accent),
                            StrokeThickness = underlineOnly ? (active ? 2 : 1.5) : active ? 1.25 : .75,
                            Opacity = underlineOnly || active ? .90 : .45
                        });
                        continue;
                    }
                    var rect=ToView(item.Bounds);
                    var box=new Border {Width=rect.Width+8,Height=rect.Height+7,CornerRadius=new CornerRadius(3),
                        BorderThickness=active ? new Thickness(1.4) : onLeft?new Thickness(2,0,0,0):new Thickness(0,0,2,0)};
                    box.BorderBrush = new SolidColorBrush(accent);
                    box.Background = new SolidColorBrush(accent) { Opacity = item.Markup is { Color: not MarginColor.Auto } ? .115 : active ? .055 : .028 };
                    Place(box,rect.Left-4,rect.Top-3.5);Boxes.Children.Add(box);
                }
            }
            // 角标留在原文所属一侧的外缘，不跨过另一栏。手动换边时以编号对应。
            foreach(var leftMark in new[]{true,false})
            {
                bool SourceLeft(MarginPassage it)
                {
                    if(it.Bounds.Width>_page.Width*.56)return LeftSide(it);
                    return it.Bounds.CenterX<_page.Width*.5;
                }
                var indices=Enumerable.Range(0,_items.Count).Where(i=>SourceLeft(_items[i])==leftMark).ToArray();
                if(indices.Length==0)continue;
                var pos=MarginLayout.Arrange(indices.Select(i=>new MarginPlacement(_items[i].Bounds.Top*_sy,17)).ToArray(),
                    Paper.Height,Array.FindIndex(indices,i=>_items[i].Key==_active),3);
                for(var k=0;k<indices.Length;k++)
                {
                    var i=indices[k];
                    var item=_items[i];
                    var active=item.Key==_active;
                    var onLeft=LeftSide(item);
                    var widget=active?(FrameworkElement)Note:_other[item.Key];
                    var marker=new Button {Style=(Style)FindResource("Bare"),Content=(i+1).ToString("00"),FontSize=11,
                        FontFamily=(System.Windows.Media.FontFamily)FindResource("FigureFace"),
                        FontWeight=FontWeights.Bold,Foreground=Brushes.White,Width=22,Height=17,MinHeight=0,
                        HorizontalContentAlignment=System.Windows.HorizontalAlignment.Center,
                        Background=new SolidColorBrush(AccentFor(item, active)),
                        ToolTip=$"定位到{item.Label}　{(onLeft?"左侧":"右侧")}译注",Padding=new Thickness(0)};
                    var edge=leftMark?l:r;
                    Place(marker, leftMark?edge+4:edge-26,pos[k]);Numbers.Children.Add(marker);
                    marker.Click+=(_,_)=>Chosen?.Invoke(item.Key);
                    if(onLeft!=leftMark)continue;
                    var fromY=pos[k]+8;
                    var toY=Canvas.GetTop(widget)+(active?21:13);
                    var sign=leftMark ? -1 : 1;
                    var toX=Canvas.GetLeft(widget)+(leftMark?widget.Width:0);
                    var track=new Path { IsHitTestVisible=false,StrokeThickness=active?1.25:.9,Opacity=active?.93:.44,
                        Data=new PathGeometry([new PathFigure(new Point(edge-4*sign,fromY),
                            [new BezierSegment(new Point(edge+12*sign,fromY),new Point(edge-3*sign,toY),new Point(toX,toY),true)],false)])};
                    track.Stroke = new SolidColorBrush(AccentFor(item, active));
                    Threads.Children.Add(track);
                }
            }
            LeftPaperLane.Height=SidePaper.Height=LeftSplitter.Height=Splitter.Height=Sheet.Height=height;
            UpdatePageExtent(height);
        }
        finally { _placing=false; }
    }
    // 原文已在眼前时，先移动临时卡片。保留首屏位置，避免流式译文把标题又推回页底。
    private double PreviewTop(MarginPassage item,double desired,double height)
    {
        if (_previewTop.HasValue) return _previewTop.Value;
        var top=LocalOffset;
        var bottom=top+Viewport.ViewportHeight;
        var first=item.Bounds.Top*_sy+Strip.Margin.Top;
        var last=item.Bounds.Bottom*_sy+Strip.Margin.Top;
        if (last<top || first>bottom || Viewport.ViewportHeight<160) return desired;
        var room=Math.Min(Math.Max(height,Math.Clamp(Viewport.ViewportHeight*.62,260,410)),Viewport.ViewportHeight-24);
        var minimum=Math.Max(0,top-Strip.Margin.Top);
        var maximum=Math.Max(minimum,bottom-Strip.Margin.Top-room-16);
        _previewTop=Math.Clamp(desired,minimum,maximum);
        return _previewTop.Value;
    }

    private void EnsureActive(bool center)
    {
        if(Selected is not { } current) return;
        var revision=_positionRevision;
        Dispatcher.BeginInvoke(() =>
        {
            if(!IsVisible || _active!=current.Key || revision!=_positionRevision) return;
            ArrangeNotes();
            var top=Canvas.GetTop(Note);
            if (center || top < LocalOffset-14 || top+66>LocalOffset+Viewport.ViewportHeight)
                Viewport.ScrollToVerticalOffset(PageTop+(top < Viewport.ViewportHeight*.43 ? 0 : Math.Max(0,top-Math.Max(9,(Viewport.ViewportHeight-Note.DesiredSize.Height)*.23))));
            RevealNoteHorizontally(current,center);
        },System.Windows.Threading.DispatcherPriority.Loaded);
    }
    private ScreenRect ToView(ScreenRect rect)=>new(rect.X*_sx,rect.Y*_sy,rect.Width*_sx,rect.Height*_sy);
    private ScreenPoint ToPaper(Point p)=>new(p.X/Math.Max(.001,_sx),p.Y/Math.Max(.001,_sy));
    internal void SelectAt(ScreenPoint p)
    {
        ClearTextSelection();
        var location = new ScreenRect(p.X, p.Y, 0, 0);
        var area = _items.Where(i => i.Area && i.Saved && i.Bounds.Contains(location) &&
            (i.TextLines is not { Count: > 0 } lines || lines.Any(line => line.Contains(location)))).MinBy(i => i.Bounds.Area);
        var block = area == null ? PassageAt(p) : null;
        if (block != null && ColumnPreview(block, p) is { } column)
        {
            if (!column.IsEmpty && TextLayer.ParagraphAt(p, column) is { } portion)
            {
                _selectionOrigin = p;
                _reverse = false;
                TextSelection = portion;
                PaintTextSelection();
                TextAction?.Invoke("Expanded");
            }
            return;
        }
        var selected = area?.Key ?? block?.Id;
        if(selected!=null)
        {
            _previewTop=null;
            Chosen?.Invoke(selected);
        }
    }
    private ScreenRect? ColumnPreview(DocumentBlock block, ScreenPoint point)
    {
        if (_page == null || block.Rect.Width < _page.Width * .45 ||
            block.Kind is not (DocumentBlockKind.Body or DocumentBlockKind.Quote or DocumentBlockKind.ListItem or DocumentBlockKind.Code) ||
            _items.Any(i => i.Key == block.Id && (i.Saved || i.Target.Length > 0)) ||
            TextLayer.SplitBlock(block.Rect) is not { } pair) return null;
        if (point.X <= pair.Left.Right + 1.5) return pair.Left;
        if (point.X >= pair.Right.Left - 1.5) return pair.Right;
        return ScreenRect.Empty;
    }

    private DocumentBlock? PassageAt(ScreenPoint point)
    {
        var block=PageAnnotationPolicy.At(_hit,point);
        return block?.Kind==DocumentBlockKind.Heading && AcademicParagraphs.IsAbstractLabel(block.Text)
            ? AbstractBlock ?? block : block;
    }

    private void LeftPaper(object sender,MouseEventArgs e) => Hover.Visibility=Visibility.Collapsed;
    private void ChangeLane(object sender,DragDeltaEventArgs e)
    {
        var delta=sender==LeftSplitter?e.HorizontalChange:-e.HorizontalChange;
        _preferred=Math.Clamp(_lane+delta,211,Math.Max(220,Viewport.ActualWidth*.46)); Fit();
    }
    private void StartMove(object sender,DragStartedEventArgs e)
    {
        _moving=Mouse.GetPosition(Sheet);_otherSide=null;
    }
    private void MoveNote(object sender,DragDeltaEventArgs e)
    {
        _manualY=Math.Clamp(Canvas.GetTop(Note)-8+e.VerticalChange,0,Paper.Height);
        var p=Mouse.GetPosition(Sheet);
        bool toLeft=p.X<Viewport.HorizontalOffset+Viewport.ViewportWidth*.5;
        if(_moving!=null && Math.Abs(_moving.Value.X-p.X)>52 && toLeft!=NoteOnLeft)
        {
            _otherSide=toLeft;
            LaneHint.Text=toLeft?"松开移至左侧":"松开移至右侧";
            Place(DragHint,Math.Clamp(p.X-58,4,Sheet.Width-140),Math.Max(0,p.Y-42));
            DragHint.Visibility=Visibility.Visible;
        }
        else { _otherSide=null;DragHint.Visibility=Visibility.Collapsed; }
        ArrangeNotes();
    }
    private void FinishMove(object sender,DragCompletedEventArgs e)
    {
        DragHint.Visibility=Visibility.Collapsed;_moving=null;
        if(_active==null||!double.IsFinite(_manualY))return;
        var pos=_manualY/Math.Max(1,Paper.Height);
        _manualY=double.NaN;
        if(e.Canceled) { ArrangeNotes();return; }
        Moved?.Invoke(_active,Math.Clamp(pos,0,1),_otherSide);
        _otherSide=null;
    }
    private void Zoom_Click(object sender,RoutedEventArgs e)
    {
        if(sender is FrameworkElement {Tag:string tag}) ZoomTo(tag);
    }
    private void Wheel(object sender,MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers==ModifierKeys.Control)
        {
            ZoomTo(e.Delta>0?"More":"Less",e.GetPosition(Viewport));
            e.Handled=true;
        }
        else if (Keyboard.Modifiers==ModifierKeys.Shift && Viewport.ScrollableWidth>0 && !Note.IsMouseOver)
        {
            ScrollAcross(-e.Delta*.75);
            e.Handled=true;
        }
    }
    private void PageKey(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter) return;
        if(int.TryParse(PageNumber.Text,out var desired))PageRequested?.Invoke(desired);
        PageNumber.Text=CurrentPage.ToString(); e.Handled=true;
    }
    private void TextChanged(object sender,TextChangedEventArgs e)
    {
        if (sender == Comment) Prompt.Visibility = Show(Comment.Text.Length == 0);
        if(_updating || _active==null)return;
        if(sender==RegionText)
        {
            Copy.IsEnabled=Translate.IsEnabled=!_busy && !string.IsNullOrWhiteSpace(RegionText.Text);
            Changed?.Invoke("Region",RegionText.Text);
        }
        else if(sender==Comment) Changed?.Invoke("Comment",Comment.Text);
    }
    private void Auto_Checked(object sender,RoutedEventArgs e) => Requested?.Invoke("Auto");

    private void Action(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement { Tag:string tag }) return;
        if(tag=="All")
        {
            _all=!_all;
            OpenAll.Content=_all?"收起本页":"展开本页";
            RebuildSnippets();ArrangeNotes();
        }
        else if(tag=="Excerpt")
        {
            _opened=!_opened;
            Excerpt.Visibility=Show(_opened || Selected?.Target.Length==0);
            Excerpt.Text = Excerpt.Visibility == Visibility.Visible ? Selected?.Source ?? "" : "";
            Excerpt.MaxHeight=_opened ? double.PositiveInfinity : 94;
            Fit();
        }
        else if(tag=="Side" && _active!=null) Moved?.Invoke(_active,null,!NoteOnLeft);
        else if(tag=="Keep" && _active!=null) FixedChanged?.Invoke(_active);
        else if(tag=="Reset" && _active!=null) Moved?.Invoke(_active,null,null);
        else Requested?.Invoke(tag);
    }
}
