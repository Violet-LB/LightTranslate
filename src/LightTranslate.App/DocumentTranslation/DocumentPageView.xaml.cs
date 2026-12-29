using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Documents;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

/// <summary>
/// 连续上下滚动的文档视图：把所有页面自上而下堆成一条长文档，滚轮一路滚到底就读完了。
///
/// 页面位图**按需渲染**：只有"当前可见页 ± <see cref="PrefetchRadius"/> 页"才会向窗口
/// 要位图（<see cref="PageNeeded"/>），因此 100 页文档不会一次性渲染 100 张图。
/// 每一页自带一个 <see cref="DocumentOverlayVisual"/> 画译文遮盖与回填，
/// 左右两栏共用窗口渲染出来的同一份 <see cref="DocumentBitmap"/>。
/// </summary>
public partial class DocumentPageView : UserControl
{
    /// <summary>没有页面时占位用的 A4 尺寸（DIP），避免空白面板塌成 0 高。</summary>
    private const double DefaultPageWidth = 816;

    private const double DefaultPageHeight = 1056;

    /// <summary>位图与 PDF 点的换算基准：96 DPI ÷ 72 点。</summary>
    private const double DipPerPoint = 96.0 / 72.0;

    /// <summary>可见页上下各预取多少页。</summary>
    private const int PrefetchRadius = 1;

    private readonly List<PageSlot> _slots = [];
    private readonly HashSet<int> _requested = [];
    private readonly HashSet<int> _resident = [];
    private DocumentLayout? _layout;
    private double _zoom = 1;
    private double _bodyFontSize = 10;
    private double _pageWidthPoints;
    private double _pageHeightPoints;
    private bool _translated;
    private bool _suppressScroll;
    private int _visiblePage = 1;

    /// <summary>创建页面视图。</summary>
    public DocumentPageView()
    {
        InitializeComponent();
        PageScroll.ScrollChanged += OnScrollChanged;
    }

    /// <summary>某一页需要位图（窗口据此异步渲染后调 <see cref="SetPageBitmap"/>）。</summary>
    internal event Action<int>? PageNeeded;

    /// <summary>可见页变化（页码指示与缩略图选中用）。</summary>
    internal event Action<int>? VisiblePageChanged;

    /// <summary>滚动视口，窗口用它做两栏同步。</summary>
    internal ScrollViewer Viewport => PageScroll;

    /// <summary>当前最靠上的可见页号。</summary>
    internal int VisiblePage => _visiblePage;
    internal int ResidentPageCount => _resident.Count;
    internal void RequestCurrentPages() => RequestVisiblePages(force: false);

    /// <summary>重试此段。</summary>
    internal event Action<DocumentBlock>? RetryRequested;

    /// <summary>清空所有页面（重新打开文档或关闭窗口时调用）。</summary>
    internal void Clear()
    {
        foreach (var slot in _slots)
        {
            slot.Overlay.RetryRequested -= OnSlotRetryRequested;
        }

        _slots.Clear();
        _requested.Clear();
        _resident.Clear();
        _layout = null;
        _pageWidthPoints = 0;
        _pageHeightPoints = 0;
        _visiblePage = 1;
        PageStack.Children.Clear();
    }

    /// <summary>
    /// 建立/扩展页面堆栈。文档打开后调用，翻译过程中页数逐步确定时可以重复调用——
    /// 只会**追加**新页，不会重建已有页（重建会把已经渲染好的位图与滚动位置一起丢掉）。
    /// </summary>
    internal void SetDocument(int pageCount, double pageWidthPoints, double pageHeightPoints)
    {
        if (pageCount <= 0)
        {
            return;
        }

        _pageWidthPoints = pageWidthPoints > 0 ? pageWidthPoints : _pageWidthPoints;
        _pageHeightPoints = pageHeightPoints > 0 ? pageHeightPoints : _pageHeightPoints;
        if (_pageWidthPoints <= 0)
        {
            _pageWidthPoints = 612;
        }

        if (_pageHeightPoints <= 0)
        {
            _pageHeightPoints = 792;
        }

        var changed = false;
        while (_slots.Count < pageCount)
        {
            var number = _slots.Count + 1;
            var slot = CreateSlot(number);
            _slots.Add(slot);
            PageStack.Children.Add(slot.Container);
            changed = true;
        }

        if (changed)
        {
            ApplyZoomToSlots();
            RequestVisiblePages(force: true);
        }
    }

    /// <summary>设置显示缩放（0.75–2.0 档位），按页面点尺寸重新计算每页画布大小。</summary>
    internal void SetZoom(double zoom)
    {
        var target = zoom > 0 ? zoom : 1;
        if (Math.Abs(_zoom - target) < 0.001) return;
        var position = PageScroll.VerticalOffset / Math.Max(0.01, _zoom);
        _zoom = target;
        _requested.Clear();
        ApplyZoomToSlots();
        foreach (var number in _resident) ApplySlotOverlay(_slots[number - 1]);
        PageScroll.ScrollToVerticalOffset(position * _zoom);
        RequestVisiblePages(force: true);
    }

    /// <summary>放入某一页的位图。</summary>
    internal void SetPageBitmap(int pageNumber, DocumentBitmap? bitmap)
    {
        if (TryGetSlot(pageNumber) is not { } slot)
        {
            return;
        }

        if (!NeedsPage(pageNumber))
        {
            _requested.Remove(pageNumber);
            return;
        }
        _resident.Add(pageNumber);
        slot.Image = CreateBitmap(bitmap);
        slot.Source = bitmap;
        if (bitmap is not null)
        {
            if (bitmap.PageWidthPoints > 0)
            {
                _pageWidthPoints = bitmap.PageWidthPoints;
            }

            if (bitmap.PageHeightPoints > 0)
            {
                _pageHeightPoints = bitmap.PageHeightPoints;
            }

            slot.Hint.Visibility = Visibility.Collapsed;
        }

        ApplySlotGeometry(slot);
        ApplySlotOverlay(slot);
    }

    /// <summary>更新某一页的覆盖层内容（译文、失败标记、统一缩放档）。</summary>
    internal void SetPageContent(
        DocumentLayout? layout,
        DocumentPageInfo? page,
        double fontScale,
        double bodyFontSize,
        bool translated)
    {
        _layout = layout;
        _uniformScale = fontScale is > 0 and <= 1.0 ? fontScale : 1.0;
        _bodyFontSize = bodyFontSize > 0 ? bodyFontSize : 10;
        _translated = translated;
        foreach (var number in _resident) ApplySlotOverlay(_slots[number - 1]);
    }

    private double _uniformScale = 1;

    /// <summary>显示某一页的提示文字（读取中、渲染失败、该页尚无文字等）。</summary>
    internal void ShowHint(int pageNumber, string hint)
    {
        if (TryGetSlot(pageNumber) is not { } slot)
        {
            return;
        }

        slot.Hint.Text = hint;
        slot.Hint.Visibility = Visibility.Visible;
    }

    /// <summary>滚动到指定页（页码框、缩略图、翻页快捷键都走这里）。</summary>
    internal void ScrollToPage(int pageNumber)
    {
        if (TryGetSlot(pageNumber) is not { } slot)
        {
            return;
        }

        _suppressScroll = true;
        try
        {
            // 页顶内边距已由 ScrollViewer 设置。再次扣除会落在上一页末尾。
            PageScroll.ScrollToVerticalOffset(Math.Max(0, slot.Container.TranslatePoint(
                new System.Windows.Point(0, 0),
                PageStack).Y));
        }
        finally
        {
            _suppressScroll = false;
        }

        _visiblePage = pageNumber;
        VisiblePageChanged?.Invoke(pageNumber);
        RequestVisiblePages(force: false);
    }

    /// <summary>重试此段（转发给每一页的遮罩层）。</summary>
    private void OnSlotRetryRequested(DocumentBlock block) => RetryRequested?.Invoke(block);

    private PageSlot CreateSlot(int pageNumber)
    {
        var hint = new TextBlock
        {
            Margin = new Thickness(32),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            FontSize = 13,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Text = string.Empty,
            Visibility = Visibility.Collapsed
        };
        hint.SetResourceReference(ForegroundProperty, "MutedTextBrush");

        var overlay = new DocumentOverlayVisual();
        overlay.RetryRequested += OnSlotRetryRequested;

        var content = new Grid();
        content.Children.Add(overlay);
        content.Children.Add(hint);

        var surface = new Border
        {
            Width = DefaultPageWidth,
            Height = DefaultPageHeight,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Top,
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
            Child = content
        };
        surface.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        surface.SetResourceReference(BorderBrushProperty, "BorderBrush");

        var container = new Grid { Margin = new Thickness(16, 0, 16, 14) };
        container.Children.Add(surface);
        return new PageSlot(pageNumber, container, surface, overlay, hint);
    }

    private void ApplyZoomToSlots()
    {
        foreach (var slot in _slots)
        {
            ApplySlotGeometry(slot);
        }
    }

    private void ApplySlotGeometry(PageSlot slot)
    {
        var dipPerPoint = DipPerPoint * _zoom;
        var bitmap = slot.Source;
        var width = bitmap is not null && bitmap.PageWidthPoints > 0
            ? bitmap.PageWidthPoints * dipPerPoint
            : _pageWidthPoints * dipPerPoint;
        var height = bitmap is not null && bitmap.PageHeightPoints > 0
            ? bitmap.PageHeightPoints * dipPerPoint
            : _pageHeightPoints * dipPerPoint;
        slot.Surface.Width = Math.Max(1, width);
        slot.Surface.Height = Math.Max(1, height);
        slot.Overlay.Width = slot.Surface.Width;
        slot.Overlay.Height = slot.Surface.Height;
    }

    private void ApplySlotOverlay(PageSlot slot)
    {
        var page = _layout?.Pages.FirstOrDefault(
            item => item.PageNumber == slot.PageNumber);
        slot.Overlay.ShowPage(
            slot.Image,
            _translated ? _layout : null,
            _translated ? page : null,
            DipPerPoint * _zoom,
            _uniformScale,
            _bodyFontSize,
            _translated);
    }

    private PageSlot? TryGetSlot(int pageNumber) =>
        pageNumber >= 1 && pageNumber <= _slots.Count
            ? _slots[pageNumber - 1]
            : null;

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 && e.ExtentHeightChange == 0)
        {
            return;
        }

        var page = ResolveVisiblePage();
        if (page != _visiblePage && !_suppressScroll)
        {
            _visiblePage = page;
            VisiblePageChanged?.Invoke(page);
        }
        else
        {
            _visiblePage = page;
        }

        RequestVisiblePages(force: false);
    }

    /// <summary>视口顶部落在哪一页上。</summary>
    private int ResolveVisiblePage()
    {
        if (_slots.Count == 0)
        {
            return 1;
        }

        var offset = PageScroll.VerticalOffset;
        if (offset < 1) return 1;
        var lo = 0;
        var hi = _slots.Count - 1;
        while (lo < hi)
        {
            var index = lo + (hi - lo) / 2;
            var top = _slots[index].Container
                .TranslatePoint(new System.Windows.Point(0, 0), PageStack).Y;
            var bottom = top + _slots[index].Container.ActualHeight;
            if (offset < bottom - 1) hi = index;
            else lo = index + 1;
        }
        return _slots[lo].PageNumber;
    }

    internal bool NeedsPage(int number) =>
        number >= _visiblePage - PrefetchRadius &&
        number <= _visiblePage + PrefetchRadius + AdditionalVisiblePages;

    private int AdditionalVisiblePages => Math.Clamp(
        (int)(PageScroll.ViewportHeight / Math.Max(1, _pageHeightPoints * DipPerPoint * _zoom)), 0, 8);

    private void Release(PageSlot slot)
    {
        slot.Source = null;
        slot.Image = null;
        slot.Hint.Text = string.Empty;
        slot.Hint.Visibility = Visibility.Collapsed;
        slot.Overlay.ShowPage(null, null, null, 1, 1, 10, false);
    }

    /// <summary>为可见页（及其前后各 <see cref="PrefetchRadius"/> 页）索取位图。</summary>
    private void RequestVisiblePages(bool force)
    {
        if (_slots.Count == 0)
        {
            return;
        }

        var first = Math.Max(1, _visiblePage - PrefetchRadius);
        var last = Math.Min(_slots.Count, _visiblePage + PrefetchRadius + AdditionalVisiblePages);
        foreach (var number in _resident.Where(n => n < first || n > last).ToArray())
        {
            Release(_slots[number - 1]);
            _resident.Remove(number);
        }
        _requested.RemoveWhere(n => n < first || n > last);
        for (var number = first; number <= last; number++)
        {
            var slot = _slots[number - 1];
            if (slot.Source is not null && !force)
            {
                continue;
            }

            if (!_requested.Add(number))
            {
                continue;
            }

            PageNeeded?.Invoke(number);
        }
    }

    /// <summary>位图已失效（重新翻译/换缩放）时允许重新索取。</summary>
    internal void InvalidateBitmaps()
    {
        _requested.Clear();
        foreach (var number in _resident) Release(_slots[number - 1]);
        _resident.Clear();
    }

    /// <summary>把 BGRA32 裸像素转成冻结的 WriteableBitmap（必须在 UI 线程调用）。</summary>
    internal static WriteableBitmap? CreateBitmap(DocumentBitmap? bitmap)
    {
        if (bitmap is null ||
            bitmap.WidthPixels <= 0 ||
            bitmap.HeightPixels <= 0 ||
            bitmap.Stride < bitmap.WidthPixels * 4 ||
            bitmap.Pixels.LongLength < (long)bitmap.Stride * bitmap.HeightPixels)
        {
            return null;
        }

        var image = new WriteableBitmap(
            bitmap.WidthPixels,
            bitmap.HeightPixels,
            96,
            96,
            PixelFormats.Bgra32,
            null);
        image.WritePixels(
            new Int32Rect(0, 0, bitmap.WidthPixels, bitmap.HeightPixels),
            bitmap.Pixels,
            bitmap.Stride,
            0);
        image.Freeze();
        return image;
    }

    /// <summary>一页的显示元素。</summary>
    private sealed class PageSlot(
        int pageNumber,
        Grid container,
        Border surface,
        DocumentOverlayVisual overlay,
        TextBlock hint)
    {
        public int PageNumber { get; } = pageNumber;

        public Grid Container { get; } = container;

        public Border Surface { get; } = surface;

        public DocumentOverlayVisual Overlay { get; } = overlay;

        public TextBlock Hint { get; } = hint;

        /// <summary>当前使用的位图；为 null 表示还没渲染出来。</summary>
        public DocumentBitmap? Source { get; set; }

        public WriteableBitmap? Image { get; set; }
    }
}
