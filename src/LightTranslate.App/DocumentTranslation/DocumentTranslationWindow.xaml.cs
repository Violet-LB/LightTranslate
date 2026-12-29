using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace LightTranslate.App;

/// <summary>
/// 文档对照翻译窗口。PDF 按页显示：左原文页图、右译文页（遮盖 + 按块回填）；
/// Markdown 用流式列表左右对照。翻译由 <see cref="IDocumentTranslationService"/>
/// 在后台流式推进，窗口只消费进度快照，不在 UI 线程做渲染。
/// </summary>
public partial class DocumentTranslationWindow : Window
{
    /// <summary>位图与 PDF 点的换算基准：96 DPI ÷ 72 点。</summary>
    private const double DipPerPoint = 96.0 / 72.0;

    /// <summary>渲染倍率上限：200% 缩放叠加高 DPI 时不能无限放大位图。</summary>
    private const double MaxRenderScale = 3.0;

    private const int MaxCachedPages = 3;

    private const int MaxThumbnails = 400;

    private const double ThumbnailWidthDip = 62;

    private const double MinimumThumbnailScale = 0.06;

    private const double MaximumThumbnailScale = 0.4;

    private static readonly double[] ZoomSteps = [0.75, 1, 1.25, 1.5, 2];

    private static readonly HashSet<DocumentTranslationWindow> OpenWindows = [];

    private readonly IDocumentTranslationService _translationService;
    private readonly IDocumentPageRenderer _pageRenderer;
    private readonly Func<DocumentExportRequest, CancellationToken, Task<DocumentExportResult>> _exportAsync;
    private readonly Func<DocumentExportFormat> _defaultFormat;
    private readonly Func<DocumentDualLayout> _defaultDualLayout;
    private readonly ObservableCollection<IssueItem> _issues = [];
    private readonly ObservableCollection<ThumbnailItem> _thumbnails = [];
    private readonly Dictionary<string, DocumentBitmap> _pageCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _pageCacheOrder = new();
    // 翻译完成后用"导出的译文 PDF"作为右栏页面，而不是原页+遮盖，和最终成品完全一致。
    private readonly Dictionary<string, DocumentBitmap> _previewCache = new(StringComparer.Ordinal);
    private string? _previewPath;
    private bool _previewBuilding;
    private bool _previewAttempted;
    private readonly HashSet<string> _retrying = new(StringComparer.Ordinal);

    private DocumentLayout? _layout;
    private DocumentKind _kind = DocumentKind.Pdf;
    private string _path = string.Empty;
    private string _documentTitle = string.Empty;
    private DocumentViewMode _preferenceMode = DocumentViewMode.SideBySide;
    private DocumentViewMode _viewMode = DocumentViewMode.SideBySide;
    private bool _viewModeChosen;
    private double _zoom = 1;
    private bool _fitWidth = true;
    private double _uniformFontScale = 1;
    private double _bodyFontSize = 10;
    private int _currentPage = 1;
    private int _displayedPage;
    private int _knownPageCount;
    private double _pageWidthPoints = 612;
    private double _pageHeightPoints = 792;

    /// <summary>页面堆栈当前建立的页数与页尺寸（点），用于判断是否需要重建。</summary>
    private int _pageStackCount;
    private double _pageStackWidth;
    private double _pageStackHeight;

    /// <summary>滚轮一格滚动的距离（DIP）。约等于三行正文，滚动手感与浏览器接近。</summary>
    private const double WheelScrollStep = 120;
    private double _thumbnailScale;
    private bool _thumbnailRunning;
    private DocumentTranslationProgress _statistics = DocumentTranslationProgress.Empty;
    private CancellationTokenSource? _translation;
    private CancellationTokenSource? _export;
    private CancellationTokenSource? _lifetime;
    private int _openVersion;
    private double _requestedScale = -1;
    private bool _requestedReady;
    private bool _syncingScroll;
    private bool _syncingZoom;
    private bool _syncingThumbnail;
    private bool _issuesExpanded = true;
    private string _issueSignature = string.Empty;
    private bool _closed;

    /// <summary>创建文档对照翻译窗口。</summary>
    public DocumentTranslationWindow(
        IDocumentTranslationService translationService,
        IDocumentPageRenderer pageRenderer,
        Func<DocumentExportRequest, CancellationToken, Task<DocumentExportResult>> exportAsync,
        Func<DocumentExportFormat> defaultFormat,
        Func<DocumentViewMode> defaultViewMode,
        Func<DocumentDualLayout> defaultDualLayout)
    {
        _translationService = translationService;
        _pageRenderer = pageRenderer;
        _exportAsync = exportAsync;
        _defaultFormat = defaultFormat;
        _defaultDualLayout = defaultDualLayout;
        _preferenceMode = defaultViewMode();
        _viewMode = _preferenceMode;
        InitializeComponent();
        IssueList.ItemsSource = _issues;
        ThumbnailList.ItemsSource = _thumbnails;
        SourcePane.Viewport.ScrollChanged += SourcePane_OnScrollChanged;
        TranslationPane.Viewport.ScrollChanged += TranslationPane_OnScrollChanged;
        SourcePane.RetryRequested += RetryRequested;
        TranslationPane.RetryRequested += RetryRequested;
        SourcePane.PageNeeded += Pane_OnPageNeeded;
        TranslationPane.PageNeeded += Pane_OnPageNeeded;
        SourcePane.VisiblePageChanged += Pane_OnVisiblePageChanged;
        TranslationPane.VisiblePageChanged += Pane_OnVisiblePageChanged;
        FlowView.RetryRequested += RetryRequested;
        SourcePane.SizeChanged += (_, _) => FitWidth();
        TranslationPane.SizeChanged += (_, _) => FitWidth();
        SyncZoomBox(1);
        Loaded += Window_OnLoaded;
        ApplyViewMode();
        UpdateControls();
        UpdateProgressUi();
        RefreshHeader();
    }

    /// <summary>当前窗口绑定的文档绝对路径；未打开时为 string.Empty。</summary>
    public string DocumentPath => _path;
    internal event Action<Core.Reading.ReadingSnapshot>? ReadingRequested;

    private void OpenReading_Click(object sender, RoutedEventArgs e)
    {
        if (_layout is null || _translation is not null || _retrying.Count > 0) return;
        var current = Core.Reading.ReadingGuide.VisibleBlocks(_layout)
            .FirstOrDefault(b => b.PageNumber == _currentPage);
        ReadingRequested?.Invoke(new Core.Reading.ReadingSnapshot
        {
            Layout = _layout, CurrentBlockId = current?.Id ?? ""
        });
    }

    /// <summary>打开文档并开始翻译。重复调用（同一路径、正在翻译）只做激活。</summary>
    public void OpenDocument(string path)
    {
        if (_closed)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OpenDocument(path));
            return;
        }

        EnsureDispatcherContext();
        _ = OpenDocumentAsync(path);
    }

    /// <summary>设置页保存后同步默认视图；不覆盖用户在本窗口手动切换过的视图。</summary>
    public void ApplyPreferences(DocumentViewMode defaultViewMode)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyPreferences(defaultViewMode));
            return;
        }

        _preferenceMode = defaultViewMode;
        if (_viewModeChosen || _viewMode == defaultViewMode)
        {
            return;
        }

        _viewMode = defaultViewMode;
        ApplyViewMode();
    }

    /// <summary>激活已经打开该路径的窗口；没有则返回 false。</summary>
    public static bool TryActivate(string path)
    {
        var existing = FindWindow(path);
        if (existing is null)
        {
            return false;
        }

        if (!existing.Dispatcher.CheckAccess())
        {
            existing.Dispatcher.BeginInvoke(() => existing.BringToFront());
            return true;
        }

        existing.BringToFront();
        return true;
    }

    /// <summary>
    /// 保证 await 之后回到 UI 线程：调用方可能不在 WPF 事件上下文里（测试宿主、后台线程）。
    /// </summary>
    private void EnsureDispatcherContext()
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher));
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closed = true;
        _openVersion++;
        
        _translation?.Cancel();
        _export?.Cancel();
        _lifetime?.Cancel();
        _pageCache.Clear();
        _pageCacheOrder.Clear();
        DeletePreviewFile();
        _thumbnails.Clear();
        _issues.Clear();
        OpenWindows.Remove(this);
        SourcePane.Clear();
        TranslationPane.Clear();
        FlowView.Reset(string.Empty);
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _translation?.Dispose();
        _export?.Dispose();
        _lifetime?.Dispose();
        _translation = null;
        _export = null;
        _lifetime = null;
        OpenWindows.Remove(this);
        base.OnClosed(e);
    }

    private static DocumentTranslationWindow? FindWindow(string path)
    {
        var full = FullPath(path);
        foreach (var window in OpenWindows)
        {
            if (string.Equals(window._path, full, StringComparison.OrdinalIgnoreCase))
            {
                return window;
            }
        }

        return null;
    }

    private static string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path ?? string.Empty;
        }
    }

    private static DocumentKind? KindFor(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return DocumentKind.Pdf;
        }

        if (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".mdown", StringComparison.OrdinalIgnoreCase))
        {
            return DocumentKind.Markdown;
        }

        return null;
    }

    private async Task OpenDocumentAsync(string path, bool restart = false)
    {
        if (_closed)
        {
            return;
        }

        var full = FullPath(path);
        if (full.Length == 0)
        {
            return;
        }

        if (!File.Exists(full))
        {
            SetStatus(
                string.Format(
                    CultureInfo.CurrentCulture,
                    DocumentTranslationStrings.StatusFileMissingFormat,
                    full),
                true);
            return;
        }

        var kind = KindFor(full);
        if (kind is null)
        {
            SetStatus(DocumentTranslationStrings.StatusUnsupported, true);
            return;
        }

        if (!restart &&
            string.Equals(full, _path, StringComparison.OrdinalIgnoreCase) &&
            (_layout is not null || _translation is not null))
        {
            BringToFront();
            return;
        }

        var other = FindWindow(full);
        if (other is not null && !ReferenceEquals(other, this))
        {
            other.BringToFront();
            SetStatus(DocumentTranslationStrings.StatusAlreadyOpen, true);
            return;
        }

        var version = ++_openVersion;
        ResetDocument();
        OpenWindows.Add(this);
        _path = full;
        _kind = kind.Value;
        _documentTitle = Path.GetFileNameWithoutExtension(full);
        // Markdown 里的图片是相对路径，必须先把所在目录交给流式列表。
        FlowView.Reset(Path.GetDirectoryName(full) ?? string.Empty);
        _lifetime = new CancellationTokenSource();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _translation = cancellation;
        ApplyViewMode();
        RefreshHeader();
        UpdateControls();
        SetStatus(DocumentTranslationStrings.StatusReading);
        EnsurePageStack();
        var progress = new CoalescingDocumentProgress(
            Dispatcher,
            batch =>
            {
                if (version == _openVersion)
                {
                    ApplyUpdates(batch);
                }
            });
        try
        {
            var result = await _translationService.TranslateAsync(
                full,
                progress,
                cancellation.Token);
            progress.Flush();
            if (_closed || version != _openVersion)
            {
                return;
            }

            if (!result.Succeeded)
            {
                SetStatus(
                    result.Message.Length > 0
                        ? result.Message
                        : DocumentTranslationStrings.StatusTranslateFailed,
                    true);
                return;
            }

            if (result.Layout is not null)
            {
                ApplyFinalLayout(result.Layout);
                if (cancellation.IsCancellationRequested || result.Message.Length > 0)
                    SetStatus(result.Message.Length > 0 ? result.Message : DocumentTranslationStrings.StatusCancelled, true);
                else if (result.Layout.Blocks.Any(b => b.Status == DocumentBlockStatus.Done))
                    _ = BuildPreviewAsync();
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closed && version == _openVersion)
            {
                SetStatus(DocumentTranslationStrings.StatusCancelled, true);
            }
        }
        catch (Exception)
        {
            if (!_closed && version == _openVersion)
            {
                SetStatus(DocumentTranslationStrings.StatusTranslateFailed, true);
            }
        }
        finally
        {
            progress.Flush();
            if (ReferenceEquals(_translation, cancellation))
            {
                _translation = null;
                cancellation.Dispose();
                if (!_closed && version == _openVersion)
                {
                    UpdateControls();
                }
            }
        }
    }

    private void ResetDocument()
    {
        _translation?.Cancel();
        _translation?.Dispose();
        _translation = null;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        
        _pageCache.Clear();
        _pageCacheOrder.Clear();
        DeletePreviewFile();
        _thumbnails.Clear();
        _issues.Clear();
        _retrying.Clear();
        _issueSignature = string.Empty;
        _layout = null;
        _documentTitle = string.Empty;
        _path = string.Empty;
        _statistics = DocumentTranslationProgress.Empty;
        _fitWidth = true;
        _zoom = 1;
        FlowView.SetReadingScale(1);
        SyncZoomBox(1);
        _currentPage = 1;
        _displayedPage = 0;
        _pageStackCount = 0;
        _pendingPageRequests.Clear();
        _knownPageCount = 0;
        _uniformFontScale = 1;
        _bodyFontSize = 10;
        _thumbnailScale = 0;
        _thumbnailRunning = false;
        
        _requestedScale = -1;
        _requestedReady = false;
        _previewAttempted = false;
        _previewBuilding = false;
        _issuesExpanded = true;
        IssuePanel.Visibility = Visibility.Collapsed;
        FlowView.Reset(string.Empty);
        SourcePane.Clear();
        TranslationPane.Clear();
        UpdateProgressUi();
        UpdateControls();
    }

    private void ApplyFinalLayout(DocumentLayout layout)
    {
        _layout = layout;
        _documentTitle = layout.Title.Length > 0 ? layout.Title : _documentTitle;
        _knownPageCount = Math.Max(1, layout.PageCount);
        _bodyFontSize = layout.BodyFontSize > 0 ? layout.BodyFontSize : _bodyFontSize;
        _uniformFontScale = DocumentOverlayPolicy.ComputeUniformFontScale(layout);
        if (_kind == DocumentKind.Markdown)
        {
            FlowView.UpdateBlocks(layout.Blocks);
        }

        RefreshHeader();
        EnsurePageStack();
        FitWidth();
        RefreshPaneContent();
        EnsureThumbnails();
        UpdatePagingControls();
        RefreshIssues(true);
        SetStatus(
            layout.Warnings.Count > 0
                ? string.Join(" ", layout.Warnings)
                : DocumentTranslationStrings.StatusCompleted,
            layout.Warnings.Count > 0);
    }

    private void ApplyUpdates(IReadOnlyList<DocumentStatusUpdate> batch)
    {
        if (_closed || batch.Count == 0)
        {
            return;
        }

        var blocks = new Dictionary<string, DocumentBlock>(StringComparer.Ordinal);
        var pages = new SortedSet<int>();
        foreach (var update in batch)
        {
            _statistics = update.Progress;
            blocks[update.Block.Id] = update.Block;
            pages.Add(update.Block.PageNumber);
        }

        if (pages.Count > 0 && pages.Max > _knownPageCount)
        {
            _knownPageCount = pages.Max;
        }

        MergeBlocks(blocks.Values);
        MergePages(pages);
        // 页数在翻译过程中逐步确定：一有新页就把它追加进堆栈（不会重建已有页）。
        EnsurePageStack();
        UpdateProgressUi();
        UpdateControls();
        RefreshHeader();
        if (_statistics.Translating > 0 &&
            _statistics.Completed == 0 &&
            _statistics.Failed == 0)
        {
            SetStatus(DocumentTranslationStrings.StatusTranslating);
        }

        if (_kind == DocumentKind.Markdown)
        {
            FlowView.UpdateBlocks(blocks.Values);
            return;
        }

        EnsureThumbnails();
        if (blocks.Values.Any(block => block.PageNumber == _currentPage))
        {
            RefreshPaneContent();
        }

        RefreshIssues(false);
    }

    /// <summary>把块合进当前布局：已有 id 就地替换，新 id 追加后按阅读顺序排序。</summary>
    private void MergeBlocks(IEnumerable<DocumentBlock> blocks)
    {
        var layout = _layout ?? CreateLiveLayout();
        var replacements = new Dictionary<string, DocumentBlock>(StringComparer.Ordinal);
        foreach (var block in blocks)
        {
            replacements[block.Id] = block;
        }

        var merged = new List<DocumentBlock>(layout.Blocks.Count + replacements.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in layout.Blocks)
        {
            seen.Add(block.Id);
            merged.Add(replacements.TryGetValue(block.Id, out var replaced) ? replaced : block);
        }

        foreach (var pair in replacements)
        {
            if (!seen.Contains(pair.Key))
            {
                merged.Add(pair.Value);
            }
        }

        merged.Sort((left, right) => left.ReadingOrder.CompareTo(right.ReadingOrder));
        _layout = layout with { Blocks = merged };
    }

    private void MergePages(IEnumerable<int> pageNumbers)
    {
        var layout = _layout;
        if (layout is null)
        {
            return;
        }

        var known = layout.Pages
            .Select(page => page.PageNumber)
            .ToHashSet();
        var added = pageNumbers
            .Where(number => known.Add(number))
            .OrderBy(number => number)
            .Select(number => new DocumentPageInfo(
                number,
                new ScreenRect(0, 0, _pageWidthPoints, _pageHeightPoints)))
            .ToArray();
        if (added.Length == 0)
        {
            return;
        }

        _layout = layout with
        {
            Pages = layout.Pages
                .Concat(added)
                .OrderBy(page => page.PageNumber)
                .ToArray()
        };
    }

    private DocumentLayout CreateLiveLayout() => new()
    {
        Kind = _kind,
        Title = _documentTitle,
        SourcePath = _path
    };

    private DocumentPageInfo? FindPage(int pageNumber)
    {
        var found = _layout?.Pages.FirstOrDefault(page => page.PageNumber == pageNumber);
        if (found is not null)
        {
            return found;
        }

        return pageNumber >= 1 && pageNumber <= Math.Max(1, _knownPageCount)
            ? new DocumentPageInfo(
                pageNumber,
                new ScreenRect(0, 0, _pageWidthPoints, _pageHeightPoints))
            : null;
    }

    private bool _pageRequestRunning;
    private readonly Queue<int> _pendingPageRequests = new();

    /// <summary>
    /// 建立页面堆栈（连续上下滚动）。
    ///
    /// 页面尺寸优先用布局里的真实页宽高；拿不到时用常见值兜底，
    /// 等第一页位图渲染回来后会按位图的真实点尺寸自我纠正。
    /// </summary>
    private void EnsurePageStack()
    {
        if (_closed || _kind != DocumentKind.Pdf || _path.Length == 0)
        {
            return;
        }

        var count = Math.Max(_knownPageCount, _layout?.PageCount ?? 0);
        if (count <= 0)
        {
            return;
        }

        var size = ResolvePageSize();
        if (count == _pageStackCount &&
            Math.Abs(size.Width - _pageStackWidth) < 0.01 &&
            Math.Abs(size.Height - _pageStackHeight) < 0.01)
        {
            return;
        }

        _pageStackCount = count;
        _pageStackWidth = size.Width;
        _pageStackHeight = size.Height;
        SourcePane.SetDocument(count, size.Width, size.Height);
        TranslationPane.SetDocument(count, size.Width, size.Height);
        SourcePane.SetZoom(_zoom);
        TranslationPane.SetZoom(_zoom);
    }

    private (double Width, double Height) ResolvePageSize()
    {
        var page = FindPage(_currentPage) ?? _layout?.Pages.FirstOrDefault();
        var width = page?.Width ?? 0;
        var height = page?.Height ?? 0;
        if (width <= 0)
        {
            width = _pageWidthPoints > 0 ? _pageWidthPoints : 612;
        }

        if (height <= 0)
        {
            height = _pageHeightPoints > 0 ? _pageHeightPoints : 792;
        }

        return (width, height);
    }

    /// <summary>某一页滚进视口：渲染它，渲染结果推给左右两栏。</summary>
    private async void Pane_OnPageNeeded(int page)
    {
        if (_closed || _kind != DocumentKind.Pdf)
        {
            return;
        }

        if (!_pendingPageRequests.Contains(page)) _pendingPageRequests.Enqueue(page);
        if (_pageRequestRunning)
        {
            // 正在渲染别页：排队，等当前这次渲染结束后继续。
            // 这里**不能**直接返回丢弃：视图已经把该页标记为"已请求"，
            // 丢掉就再也不会重新索取，那些页会永远停在空白状态。
            return;
        }

        _pageRequestRunning = true;
        try
        {
            while (!_closed && _pendingPageRequests.Count > 0)
            {
                var next = _pendingPageRequests.Dequeue();
                if (!SourcePane.NeedsPage(next) && !TranslationPane.NeedsPage(next)) continue;
                await RenderAndPushPageAsync(next);
            }
        }
        finally
        {
            _pageRequestRunning = false;
            _pendingPageRequests.Clear();
        }
    }

    private async Task RenderAndPushPageAsync(int page)
    {
        var scale = ResolveRenderScale();
        if (Math.Abs(scale - _requestedScale) >= 0.001)
        {
            // 缩放档变了：已有缓存与已推给视图的位图都失效。
            _requestedScale = scale;
            _previewCache.Clear();
            SourcePane.InvalidateBitmaps();
            TranslationPane.InvalidateBitmaps();
        }

        var token = _lifetime?.Token ?? CancellationToken.None;
        var source = TryGetCachedPage(page, scale);
        if (source is null)
        {
            source = await RenderPageAsync(_path, _kind, page, scale, token);
            if (_closed || token.IsCancellationRequested || source is null || Math.Abs(scale - ResolveRenderScale()) > 0.001)
            {
                return;
            }

            CachePage(page, scale, source);
        }

        var translated = source;
        var expectedPreview = _previewPath;
        if (_previewPath is not null)
        {
            translated = TryGetCachedPreviewPage(page, scale);
            if (translated is null)
            {
                translated = await RenderPageAsync(
                    _previewPath,
                    DocumentKind.Pdf,
                    page,
                    scale,
                    token);
                if (token.IsCancellationRequested || expectedPreview != _previewPath) return;
                if (translated is not null)
                {
                    CachePreviewPage(page, scale, translated);
                }
            }

            translated ??= source;
        }
        if (token.IsCancellationRequested || Math.Abs(scale - ResolveRenderScale()) > 0.001) return;

        // RenderPageAsync 内部走 Task.Run，await 之后可能回到线程池线程；
        // WPF 的 DependencyObject 只能在创建它的线程上访问，必须切回 UI 线程。
        if (Dispatcher.CheckAccess())
        {
            PushPageBitmap(page, source, translated);
            return;
        }

        Dispatcher.Invoke(() =>
        {
            if (!_closed)
            {
                PushPageBitmap(page, source, translated);
            }
        });
    }

    private void PushPageBitmap(
        int page,
        DocumentBitmap source,
        DocumentBitmap translated)
    {
        if (source.PageWidthPoints > 0)
        {
            _pageWidthPoints = source.PageWidthPoints;
        }

        if (source.PageHeightPoints > 0)
        {
            _pageHeightPoints = source.PageHeightPoints;
        }

        if (_thumbnailScale <= 0)
        {
            _thumbnailScale = Math.Clamp(
                ThumbnailWidthDip / Math.Max(1, _pageWidthPoints),
                MinimumThumbnailScale,
                MaximumThumbnailScale);
        }

        SourcePane.SetPageBitmap(page, source);
        TranslationPane.SetPageBitmap(page, translated);
        _displayedPage = page;
        _requestedReady = true;
        UpdateThumbnailSelection();
        EnsureThumbnails();
        RefreshPaneContent();
    }

    private void DeletePreviewFile()
    {
        var path = _previewPath;
        _previewPath = null;
        _previewCache.Clear();
        ReleasePreview(path);
    }

    private static void ReleasePreview(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时文件删不掉不影响显示。
        }
    }

    /// <summary>
    /// 翻译完成后用导出的"仅译文 PDF"作为右栏页图：与最终成品走完全相同的重建/排版，
    /// 不再用"原页 + 遮盖 + 回填"的近似预览（遮盖会盖住插图、字体也会退回系统字体）。
    /// </summary>
    private async Task BuildPreviewAsync()
    {
        if (_previewBuilding || _previewAttempted || _closed || _kind != DocumentKind.Pdf ||
            _layout is null)
        {
            return;
        }

        _previewAttempted = true;
        _previewBuilding = true;
        var version = _openVersion;
        string? pending = null;
        var token = _lifetime?.Token ?? CancellationToken.None;
        try
        {
            SetStatus("正在按成品排印重建译文页…");
            var directory = Path.Combine(
                Path.GetTempPath(),
                "LightTranslate",
                "reader-preview");
            Directory.CreateDirectory(directory);
            var path = pending = Path.Combine(
                directory,
                $"preview-{_openVersion}-{Guid.NewGuid():N}.pdf");
            var result = await _exportAsync(
                new DocumentExportRequest(
                    _layout,
                    DocumentExportFormat.Pdf,
                    DocumentExportContent.TranslationOnly,
                    path),
                token);
            if (_closed || version != _openVersion || token.IsCancellationRequested)
            {
                return;
            }

            if (!result.Succeeded || !File.Exists(path))
            {
                SetStatus(
                    $"重建译文页失败：{result.Message}（右栏继续使用遮盖预览）",
                    true);
                return;
            }

            DeletePreviewFile();
            _previewPath = path;
            pending = null;
            _previewCache.Clear();
            SourcePane.InvalidateBitmaps();
            TranslationPane.InvalidateBitmaps();
            RefreshPaneContent();
            SourcePane.RequestCurrentPages();
            TranslationPane.RequestCurrentPages();
            SetStatus("译文页已按导出成品重建。");
        }
        catch (OperationCanceledException)
        {
            // 关闭窗口/换文档：静默结束。
        }
        catch (Exception exception)
        {
            if (!_closed && version == _openVersion)
            {
                SetStatus($"重建译文页失败：{exception.Message}", true);
            }
        }
        finally
        {
            ReleasePreview(pending);
            if (version == _openVersion) _previewBuilding = false;
        }
    }

    private async Task<DocumentBitmap?> RenderPageAsync(
        int page,
        double scale,
        CancellationToken cancellationToken) =>
        await RenderPageAsync(_path, _kind, page, scale, cancellationToken);

    private async Task<DocumentBitmap?> RenderPageAsync(
        string path,
        DocumentKind kind,
        int page,
        double scale,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(
                () => _pageRenderer.RenderPage(path, kind, page, scale),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            // 渲染失败只影响这一页的显示，不能打断翻译。
            return null;
        }
    }

    private double ResolveRenderScale()
    {
        var dpi = 1.0;
        try
        {
            dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        }
        catch (InvalidOperationException)
        {
            dpi = 1.0;
        }

        return Math.Clamp(
            DipPerPoint * _zoom * Math.Max(1, dpi),
            DipPerPoint * ZoomSteps[0],
            MaxRenderScale);
    }

    private void RefreshPaneContent()
    {
        if (_kind != DocumentKind.Pdf)
        {
            return;
        }

        // 两栏把整篇文档的覆盖层一起更新：堆栈里每一页都要有自己那份遮盖与译文。
        SourcePane.SetPageContent(null, null, 1, _bodyFontSize, false);
        // 译文页重建完成后，右栏直接显示成品页面，不再叠加遮盖/回填文字。
        var useOverlay = _previewPath is null;
        TranslationPane.SetPageContent(
            useOverlay ? _layout : null,
            null,
            _uniformFontScale,
            _bodyFontSize,
            useOverlay);
        if (_translation is not null)
        {
            // 翻译还没结束时，给"还没有任何块的页"提示一句，避免看起来像渲染失败。
            var pending = FindPage(_currentPage);
            var hasBlocks = _layout is not null &&
                pending is not null &&
                _layout.Blocks.Any(block => block.PageNumber == pending.PageNumber);
            if (!hasBlocks)
            {
                TranslationPane.ShowHint(
                    _currentPage,
                    DocumentTranslationStrings.PagePendingHint);
            }
        }
    }

    private static string CacheKey(int page, double scale) =>
        string.Create(CultureInfo.InvariantCulture, $"{page}|{scale:0.###}");

    private DocumentBitmap? TryGetCachedPage(int page, double scale) =>
        _pageCache.TryGetValue(CacheKey(page, scale), out var bitmap) ? bitmap : null;

    private DocumentBitmap? TryGetCachedPreviewPage(int page, double scale) =>
        _previewCache.TryGetValue(CacheKey(page, scale), out var bitmap) ? bitmap : null;

    private void CachePreviewPage(int page, double scale, DocumentBitmap bitmap)
    {
        _previewCache[CacheKey(page, scale)] = bitmap;
        if (_previewCache.Count > MaxCachedPages) _previewCache.Remove(_previewCache.Keys.First());
    }

    private void CachePage(int page, double scale, DocumentBitmap bitmap)
    {
        var key = CacheKey(page, scale);
        if (_pageCache.ContainsKey(key))
        {
            return;
        }

        _pageCache[key] = bitmap;
        _pageCacheOrder.Enqueue(key);
        while (_pageCacheOrder.Count > MaxCachedPages)
        {
            _pageCache.Remove(_pageCacheOrder.Dequeue());
        }
    }

    private void EnsureThumbnails()
    {
        // 按用户要求：底部缩略图条整块去掉，把高度留给正文；也不再做缩略图渲染。
        ThumbnailBar.Visibility = Visibility.Collapsed;
        return;

#pragma warning disable CS0162
        var target = Math.Min(Math.Max(1, _knownPageCount), MaxThumbnails);
        var height = Math.Clamp(
            ThumbnailWidthDip * (_pageHeightPoints / Math.Max(1, _pageWidthPoints)),
            40,
            84);
        while (_thumbnails.Count < target)
        {
            _thumbnails.Add(new ThumbnailItem(_thumbnails.Count + 1, ThumbnailWidthDip, height));
        }

        if (_thumbnails.Count == 0)
        {
            return;
        }

        ThumbnailBar.Visibility = Visibility.Visible;
        StartThumbnailRendering();
    }

    private void StartThumbnailRendering()
    {
        var lifetime = _lifetime;
        if (_thumbnailRunning || lifetime is null || _thumbnails.Count == 0)
        {
            return;
        }

        _thumbnailRunning = true;
        _ = RenderThumbnailsAsync(lifetime.Token);
    }

    private async Task RenderThumbnailsAsync(CancellationToken cancellationToken)
    {
        var version = _openVersion;
        try
        {
            while (!cancellationToken.IsCancellationRequested && !_closed && version == _openVersion)
            {
                var next = _thumbnails.FirstOrDefault(item => !item.Attempted);
                if (next is null)
                {
                    break;
                }

                next.Attempted = true;
                var bitmap = await RenderPageAsync(next.PageNumber, _thumbnailScale, cancellationToken);
                if (cancellationToken.IsCancellationRequested || _closed || version != _openVersion)
                {
                    break;
                }

                if (bitmap is not null)
                {
                    next.Image = DocumentPageView.CreateBitmap(bitmap);
                }

                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException)
        {
            // 关闭窗口或切换文档。
        }
        finally
        {
            if (version == _openVersion)
            {
                _thumbnailRunning = false;
            }
        }
    }

    private void UpdateThumbnailSelection()
    {
        if (_thumbnails.Count == 0)
        {
            return;
        }

        var index = Math.Clamp(_currentPage - 1, 0, _thumbnails.Count - 1);
        if (ThumbnailList.SelectedIndex == index)
        {
            return;
        }

        _syncingThumbnail = true;
        try
        {
            ThumbnailList.SelectedIndex = index;
            ThumbnailList.ScrollIntoView(_thumbnails[index]);
        }
        finally
        {
            _syncingThumbnail = false;
        }
    }

    private void GoToPage(int page)
    {
        if (_closed || _kind != DocumentKind.Pdf || _path.Length == 0)
        {
            return;
        }

        var target = Math.Clamp(page, 1, Math.Max(1, _knownPageCount));
        _currentPage = target;
        SourcePane.ScrollToPage(target);
        TranslationPane.ScrollToPage(target);
        UpdatePagingControls();
        UpdateThumbnailSelection();
    }

    private void FitWidth()
    {
        if (!_fitWidth || _kind != DocumentKind.Pdf || _knownPageCount == 0) return;
        var width = _viewMode == DocumentViewMode.TranslationOnly
            ? TranslationPane.ActualWidth : SourcePane.ActualWidth;
        if (_viewMode == DocumentViewMode.SideBySide) width = Math.Min(width, TranslationPane.ActualWidth);
        if (width < 120) return;
        var scale = Math.Clamp((width - 53) / (ResolvePageSize().Width * DipPerPoint), 0.25, 2);
        _syncingZoom = true;
        ZoomBox.SelectedItem = FitItem;
        _syncingZoom = false;
        if (Math.Abs(scale - _zoom) < 0.002) return;
        _zoom = scale;
        SourcePane.SetZoom(_zoom);
        TranslationPane.SetZoom(_zoom);
    }

    private void SetZoom(double zoom, bool fromUser)
    {
        _fitWidth = false;
        var nearest = ZoomSteps[0];
        foreach (var step in ZoomSteps)
        {
            if (Math.Abs(step - zoom) < Math.Abs(nearest - zoom))
            {
                nearest = step;
            }
        }

        if (Math.Abs(nearest - _zoom) < 0.001 && _requestedReady)
        {
            if (fromUser)
            {
                SyncZoomBox(nearest);
            }

            return;
        }

        _zoom = nearest;
        if (fromUser)
        {
            SyncZoomBox(nearest);
        }

        FlowView.SetReadingScale(_zoom);
        if (_kind == DocumentKind.Pdf && _path.Length > 0)
        {
            SourcePane.SetZoom(_zoom);
            TranslationPane.SetZoom(_zoom);
        }
    }

    private void StepZoom(int direction)
    {
        var index = Array.IndexOf(ZoomSteps, _zoom);
        if (index < 0)
        {
            var next = direction > 0 ? ZoomSteps.FirstOrDefault(s => s > _zoom, ZoomSteps[^1])
                : ZoomSteps.LastOrDefault(s => s < _zoom, ZoomSteps[0]);
            SetZoom(next, true);
            return;
        }

        SetZoom(ZoomSteps[Math.Clamp(index + direction, 0, ZoomSteps.Length - 1)], true);
    }

    private void SyncZoomBox(double zoom)
    {
        var index = Array.IndexOf(ZoomSteps, zoom);
        if (index < 0 || ZoomBox.SelectedIndex == index)
        {
            return;
        }

        _syncingZoom = true;
        try
        {
            ZoomBox.SelectedIndex = index;
        }
        finally
        {
            _syncingZoom = false;
        }
    }

    private void ApplyViewMode()
    {
        var opened = _path.Length > 0;
        var markdown = opened && _kind == DocumentKind.Markdown;
        var showPages = opened && !markdown;
        var showSource = showPages && _viewMode != DocumentViewMode.TranslationOnly;
        var showTranslation = showPages && _viewMode != DocumentViewMode.SourceOnly;

        SourcePaneHost.Visibility = showSource ? Visibility.Visible : Visibility.Collapsed;
        TranslationPaneHost.Visibility = showTranslation ? Visibility.Visible : Visibility.Collapsed;
        Splitter.Visibility = showSource && showTranslation
            ? Visibility.Visible
            : Visibility.Collapsed;
        // 单档（只看原文 / 只看译文）时把中间那列也收成 0：页视图本来就把页面水平居中，
        // 留着 10px 的栏缝会让剩下的那一页偏移半格，用户看到的就是"没居中"。
        GutterColumn.Width = showSource && showTranslation
            ? new GridLength(10)
            : new GridLength(0);
        // Markdown 的流式列表横跨三列，两列都要有宽度，否则列表会挤成一条。
        SourceColumn.Width = markdown || showSource
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        TranslationColumn.Width = markdown || showTranslation
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        FlowHost.Visibility = markdown ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = opened ? Visibility.Collapsed : Visibility.Visible;
        PagingPanel.Visibility = showPages ? Visibility.Visible : Visibility.Collapsed;
        FitItem.Visibility = showPages ? Visibility.Visible : Visibility.Collapsed;
        ThumbnailBar.Visibility = Visibility.Collapsed;
        SetContent(
            TranslationOnlyButton,
            _viewMode == DocumentViewMode.TranslationOnly
                ? "左右对照"
                : "仅译文");
        FlowView.SetMode(_viewMode);
        UpdateModeButtons();
    }

    private void UpdateModeButtons()
    {
        StyleModeButton(ModeButtonSideBySide, DocumentViewMode.SideBySide);
        StyleModeButton(ModeButtonTranslation, DocumentViewMode.TranslationOnly);
        StyleModeButton(ModeButtonSource, DocumentViewMode.SourceOnly);
    }

    private void StyleModeButton(Button button, DocumentViewMode mode)
    {
        var selected = _viewMode == mode;
        button.SetResourceReference(
            Control.BackgroundProperty,
            selected ? "ReaderActive" : "ReaderPanel");
        button.SetResourceReference(
            Control.ForegroundProperty,
            selected ? "AccentTextBrush" : "TextBrush");
        button.SetResourceReference(
            Control.BorderBrushProperty,
            selected ? "ReaderTint" : "ReaderPanel");
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void RefreshHeader()
    {
        if (_path.Length == 0)
        {
            SetText(TitleText, DocumentTranslationStrings.WindowTitle);
            SetText(SubtitleText, DocumentTranslationStrings.HeaderIdle);
            Title = DocumentTranslationStrings.WindowTitle;
            return;
        }

        var title = _layout is not null && _layout.Title.Length > 0
            ? _layout.Title
            : _documentTitle;
        SetText(TitleText, title);
        Title = title + " · 轻译";
        var kind = _kind == DocumentKind.Pdf ? "PDF" : "Markdown";
        var pages = _kind == DocumentKind.Pdf
            ? string.Format(
                CultureInfo.CurrentCulture,
                DocumentTranslationStrings.PageCountFormat,
                Math.Max(1, _knownPageCount))
            : DocumentTranslationStrings.MarkdownPageCount;
        SetText(SubtitleText, $"{Path.GetFileName(_path)} · {kind} · {pages}");
    }

    private void UpdateControls()
    {
        var translating = _translation is not null;
        OpenReadingButton.IsEnabled = !translating && _layout is not null && _retrying.Count == 0;
        CancelButton.Visibility = translating ? Visibility.Visible : Visibility.Collapsed;
        RetranslateButton.IsEnabled = !translating && _layout is not null;
        ExportButton.IsEnabled = !translating && _layout is not null && _export is null;
        SetContent(ExportButton, _export is null
            ? DocumentTranslationStrings.Export
            : DocumentTranslationStrings.Exporting);
        OpenFileButton.IsEnabled = _export is null;
        UpdatePagingControls();
    }

    private void UpdatePagingControls()
    {
        var total = Math.Max(1, _knownPageCount);
        _currentPage = Math.Clamp(_currentPage, 1, total);
        SetText(
            PageCountText,
            string.Format(
                CultureInfo.CurrentCulture,
                DocumentTranslationStrings.PageCountFormat,
                total));
        var pageText = _currentPage.ToString(CultureInfo.CurrentCulture);
        if (!PageNumberBox.IsKeyboardFocusWithin &&
            !string.Equals(PageNumberBox.Text, pageText, StringComparison.Ordinal))
        {
            PageNumberBox.Text = pageText;
        }
    }

    private void UpdateProgressUi()
    {
        var statistics = _statistics;
        if (statistics.Total == 0)
        {
            SetText(ProgressText, string.Empty);
            ProgressTrack.Visibility = Visibility.Collapsed;
            return;
        }

        // 进度条要能"一眼看出还剩多少"：百分比 + 分数。翻完之后切换成"翻译完成"
        // 的收尾文案，并保持进度条可见——页面本来就是边翻边出现的，
        // 让进度条停在 100% 比让它消失更不容易被误解成"卡住了"。
        var done = statistics.Pending == 0;
        if (done)
        {
            SetText(
                ProgressText,
                string.Format(
                    CultureInfo.CurrentCulture,
                    DocumentTranslationStrings.ProgressDoneFormat,
                    statistics.Total,
                    statistics.Failed,
                    statistics.Skipped));
        }
        else
        {
            var percent = (int)Math.Round(Math.Min(1, statistics.Fraction) * 100);
            SetText(
                ProgressText,
                string.Format(
                    CultureInfo.CurrentCulture,
                    DocumentTranslationStrings.ProgressFormat,
                    percent,
                    statistics.Total - statistics.Pending,
                    statistics.Total,
                    statistics.Failed,
                    statistics.Skipped));
        }

        // 翻译完成后不再保留绿色进度条/进度文案：把上方空间全部还给正文。
        ProgressText.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        ProgressTrack.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        if (!done)
        {
            ProgressFill.SetResourceReference(BackgroundProperty, "AccentBrush");
            UpdateProgressFill();
        }
    }

    private void UpdateProgressFill()
    {
        var fraction = _statistics.Total == 0 ? 0 : _statistics.Fraction;
        ProgressFill.Width = Math.Max(0, Math.Min(1, fraction)) * ProgressTrack.ActualWidth;
    }

    private void RefreshIssues(bool force)
    {
        var layout = _layout;
        if (layout is null)
        {
            return;
        }

        var items = new List<IssueItem>();
        foreach (var block in layout.Blocks)
        {
            if (block.Status == DocumentBlockStatus.Failed)
            {
                items.Add(IssueItem.Failure(block));
            }
        }

        // 溢出只在"当前页"实时计算（节流刷新时算全文档太贵）；整篇翻译结束后算一次全量。
        foreach (var block in layout.Blocks)
        {
            if (block.Status != DocumentBlockStatus.Done ||
                !DocumentOverlayPolicy.ShouldCover(block) ||
                (!force && block.PageNumber != _currentPage))
            {
                continue;
            }

            if (DocumentOverlayPolicy.IsOverflowing(
                    block,
                    block.Translation ?? string.Empty,
                    _uniformFontScale))
            {
                items.Add(IssueItem.Overflow(block));
            }
        }

        var signature = string.Join('|', items.Select(item => item.Signature));
        if (!force && string.Equals(signature, _issueSignature, StringComparison.Ordinal))
        {
            return;
        }

        _issueSignature = signature;
        _issues.Clear();
        foreach (var item in items)
        {
            _issues.Add(item);
        }

        // 按用户要求：问题段落面板整块去掉，不再占用/遮挡阅读视野。
        // 失败块仍有页内红框与提示，译文溢出仍有页内黄色提示，不影响定位。
        IssuePanel.Visibility = Visibility.Collapsed;
        SetText(
            IssueTitle,
            string.Format(
                CultureInfo.CurrentCulture,
                DocumentTranslationStrings.IssuesTitleFormat,
                _issues.Count));
        IssueScroll.Visibility = Visibility.Collapsed;
        SetContent(
            IssueToggleButton,
            _issuesExpanded
                ? DocumentTranslationStrings.IssuesCollapse
                : DocumentTranslationStrings.IssuesExpand);
    }

    private async Task RetryBlockAsync(DocumentBlock block)
    {
        var lifetime = _lifetime;
        if (_closed || lifetime is null || _path.Length == 0 || !_retrying.Add(block.Id))
        {
            return;
        }

        UpdateControls();
        ApplyBlockUpdate(block with
        {
            Status = DocumentBlockStatus.Translating,
            FailureMessage = string.Empty
        });
        try
        {
            var result = await _translationService.RetranslateBlockAsync(
                block,
                _documentTitle,
                lifetime.Token);
            if (_closed || lifetime != _lifetime)
            {
                return;
            }

            ApplyBlockUpdate(result.Succeeded
                ? block with
                {
                    Translation = result.Translation,
                    Status = DocumentBlockStatus.Done,
                    FailureMessage = string.Empty
                }
                : block with
                {
                    Status = DocumentBlockStatus.Failed,
                    FailureMessage = result.FailureMessage
                });
            SetStatus(
                result.Succeeded
                    ? DocumentTranslationStrings.StatusRetried
                    : DescribeFailure(result.FailureMessage),
                !result.Succeeded);
        }
        catch (OperationCanceledException)
        {
            // 关闭窗口或切换文档。
        }
        catch (Exception)
        {
            if (!_closed)
            {
                SetStatus(DocumentTranslationStrings.StatusRetryFailed, true);
            }
        }
        finally
        {
            if (lifetime == _lifetime)
            {
                _retrying.Remove(block.Id);
                UpdateControls();
            }
        }
    }

    private void RetryRequested(DocumentBlock block) => _ = RetryBlockAsync(block);

    private void ApplyBlockUpdate(DocumentBlock block)
    {
        var layout = _layout;
        if (layout is null)
        {
            return;
        }

        _layout = layout.WithBlocks([block]);
        if (_kind == DocumentKind.Markdown)
        {
            FlowView.UpdateBlocks([block]);
            return;
        }

        if (block.PageNumber == _currentPage)
        {
            RefreshPaneContent();
        }

        RefreshIssues(false);
    }

    private async Task ExportAsync()
    {
        var layout = _layout;
        if (layout is null || _export is not null)
        {
            SetStatus(DocumentTranslationStrings.ExportNeedsTranslation, true);
            return;
        }

        var content = _viewMode == DocumentViewMode.TranslationOnly
            ? DocumentExportContent.TranslationOnly
            : DocumentExportContent.Bilingual;
        var format = _defaultFormat();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = DocumentTranslationStrings.ExportDialogTitle,
            FileName = DocumentExportPolicy.SuggestFileName(layout.SourcePath, format, content),
            Filter = DocumentExportPolicy.FileDialogFilter,
            FilterIndex = format == DocumentExportFormat.Pdf ? 1 : 2,
            DefaultExt = DocumentExportPolicy.ExtensionFor(format),
            AddExtension = true,
            OverwritePrompt = true
        };
        var directory = Path.GetDirectoryName(layout.SourcePath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            dialog.InitialDirectory = directory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var target = dialog.FileName;
        using var cancellation = new CancellationTokenSource();
        _export = cancellation;
        UpdateControls();
        try
        {
            var result = await _exportAsync(
                new DocumentExportRequest(
                    layout,
                    DocumentExportPolicy.FormatFromPath(target),
                    content,
                    target,
                    DualLayout: content == DocumentExportContent.Bilingual
                        ? _defaultDualLayout()
                        : DocumentDualLayout.SideBySide),
                cancellation.Token);
            if (_closed)
            {
                return;
            }

            SetStatus(
                result.Succeeded
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        DocumentTranslationStrings.ExportSucceededFormat,
                        result.TargetPath)
                    : result.Message.Length > 0
                        ? result.Message
                        : DocumentTranslationStrings.ExportFailed,
                !result.Succeeded);
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                SetStatus(DocumentTranslationStrings.ExportCancelled, true);
            }
        }
        catch (Exception)
        {
            if (!_closed)
            {
                SetStatus(DocumentTranslationStrings.ExportFailed, true);
            }
        }
        finally
        {
            if (ReferenceEquals(_export, cancellation))
            {
                _export = null;
                if (!_closed)
                {
                    UpdateControls();
                }
            }
        }
    }

    private void SetStatus(string text, bool warning = false)
    {
        StatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            warning ? "DangerBrush" : "MutedTextBrush");
        SetText(StatusText, text);
    }

    private static string DescribeFailure(string message) =>
        string.Format(
            CultureInfo.CurrentCulture,
            DocumentTranslationStrings.FailureFormat,
            message.Length > 0 ? message : DocumentTranslationStrings.FailureFallback);

    private static void SetText(TextBlock target, string text)
    {
        if (!string.Equals(target.Text, text, StringComparison.Ordinal))
        {
            target.Text = text;
        }
    }

    private static void SetContent(ContentControl target, string text)
    {
        if (!Equals(target.Content, text))
        {
            target.Content = text;
        }
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void SyncScroll(ScrollViewer from, ScrollViewer to)
    {
        if (_syncingScroll || _viewMode != DocumentViewMode.SideBySide)
        {
            return;
        }

        if (SourcePaneHost.Visibility != Visibility.Visible ||
            TranslationPaneHost.Visibility != Visibility.Visible)
        {
            return;
        }

        _syncingScroll = true;
        try
        {
            if (Math.Abs(to.VerticalOffset - from.VerticalOffset) > 0.5)
            {
                to.ScrollToVerticalOffset(from.VerticalOffset);
            }

            if (Math.Abs(to.HorizontalOffset - from.HorizontalOffset) > 0.5)
            {
                to.ScrollToHorizontalOffset(from.HorizontalOffset);
            }
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void Window_OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_OnLoaded;
        WindowPlacementService.ClampCurrentWindowToWorkArea(this);
        EnsurePageStack();
    }

    private void SourcePane_OnScrollChanged(object sender, ScrollChangedEventArgs e) =>
        SyncScroll(SourcePane.Viewport, TranslationPane.Viewport);

    private void TranslationPane_OnScrollChanged(object sender, ScrollChangedEventArgs e) =>
        SyncScroll(TranslationPane.Viewport, SourcePane.Viewport);

    /// <summary>连续滚动时页码框跟着"当前最靠上的可见页"走。</summary>
    private void Pane_OnVisiblePageChanged(int page)
    {
        if (_closed || _syncingScroll || page == _currentPage)
        {
            return;
        }

        _currentPage = page;
        UpdatePagingControls();
        UpdateThumbnailSelection();
    }

    private void ProgressTrack_OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateProgressFill();

    private async void OpenFileButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = DocumentTranslationStrings.OpenFileDialogTitle,
            Filter = DocumentTranslationStrings.OpenFileFilter,
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await OpenDocumentAsync(dialog.FileName);
    }

    private async void ExportButton_OnClick(object sender, RoutedEventArgs e) =>
        await ExportAsync();

    private void TranslationOnlyButton_OnClick(object sender, RoutedEventArgs e)
    {
        _viewModeChosen = true;
        _viewMode = _viewMode == DocumentViewMode.TranslationOnly
            ? DocumentViewMode.SideBySide
            : DocumentViewMode.TranslationOnly;
        ApplyViewMode();
        SetStatus(string.Format(
            CultureInfo.CurrentCulture,
            DocumentTranslationStrings.ViewModeFormat,
            DocumentViewModePolicy.Describe(_viewMode)));
    }

    private void ModeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
        {
            return;
        }

        _viewModeChosen = true;
        _viewMode = DocumentViewModePolicy.Parse(tag);
        ApplyViewMode();
        SetStatus(string.Format(
            CultureInfo.CurrentCulture,
            DocumentTranslationStrings.ViewModeFormat,
            DocumentViewModePolicy.Describe(_viewMode)));
    }

    private void ZoomBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingZoom && ZoomBox.SelectedItem == FitItem && FitItem is not null)
        {
            _fitWidth = true;
            FitWidth();
            return;
        }
        if (_syncingZoom ||
            ZoomBox.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            !double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom))
        {
            return;
        }

        SetZoom(zoom, false);
    }

    private void PageNumberBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        JumpToTypedPage();
    }

    private void PageNumberBox_OnLostFocus(object sender, RoutedEventArgs e) =>
        JumpToTypedPage();

    /// <summary>把页码框里的数字跳过去；内容不是数字时把框内容恢复成当前页。</summary>
    private void JumpToTypedPage()
    {
        if (!int.TryParse(
                PageNumberBox.Text.Trim(),
                NumberStyles.Integer,
                CultureInfo.CurrentCulture,
                out var page))
        {
            UpdatePagingControls();
            return;
        }

        GoToPage(page);
    }

    private void ThumbnailList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingThumbnail || ThumbnailList.SelectedIndex < 0)
        {
            return;
        }

        GoToPage(ThumbnailList.SelectedIndex + 1);
    }

    private void RetranslateButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_path.Length == 0 || _translation is not null)
        {
            return;
        }

        _ = OpenDocumentAsync(_path, true);
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e)
    {
        var pending = _translation;
        if (pending is null)
        {
            return;
        }

        SetStatus(DocumentTranslationStrings.StatusCancelled, true);
        pending.Cancel();
    }

    private void IssueToggleButton_OnClick(object sender, RoutedEventArgs e)
    {
        _issuesExpanded = !_issuesExpanded;
        IssueScroll.Visibility = _issuesExpanded ? Visibility.Visible : Visibility.Collapsed;
        SetContent(
            IssueToggleButton,
            _issuesExpanded
                ? DocumentTranslationStrings.IssuesCollapse
                : DocumentTranslationStrings.IssuesExpand);
    }

    private void IssueRetryButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IssueItem item })
        {
            _ = RetryBlockAsync(item.Block);
        }
    }

    private void IssuePageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IssueItem item })
        {
            GoToPage(item.PageNumber);
        }
    }

    private async void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.O:
                    e.Handled = true;
                    await OpenDocumentPickerAsync();
                    return;
                case Key.E:
                    e.Handled = true;
                    await ExportAsync();
                    return;
                case Key.D1 or Key.NumPad1:
                    e.Handled = true;
                    _viewModeChosen = true;
                    _viewMode = DocumentViewMode.SideBySide;
                    ApplyViewMode();
                    return;
                case Key.D2 or Key.NumPad2:
                    e.Handled = true;
                    _viewModeChosen = true;
                    _viewMode = DocumentViewMode.TranslationOnly;
                    ApplyViewMode();
                    return;
                case Key.D3 or Key.NumPad3:
                    e.Handled = true;
                    _viewModeChosen = true;
                    _viewMode = DocumentViewMode.SourceOnly;
                    ApplyViewMode();
                    return;
                case Key.D0 or Key.NumPad0:
                    e.Handled = true;
                    SetZoom(1, true);
                    return;
                case Key.OemPlus or Key.Add:
                    e.Handled = true;
                    StepZoom(1);
                    return;
                case Key.OemMinus or Key.Subtract:
                    e.Handled = true;
                    StepZoom(-1);
                    return;
            }

            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None || _kind != DocumentKind.Pdf)
        {
            return;
        }

        if (e.Key == Key.PageUp)
        {
            e.Handled = true;
            GoToPage(_currentPage - 1);
        }
        else if (e.Key == Key.PageDown)
        {
            e.Handled = true;
            GoToPage(_currentPage + 1);
        }
    }

    private async Task OpenDocumentPickerAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = DocumentTranslationStrings.OpenFileDialogTitle,
            Filter = DocumentTranslationStrings.OpenFileFilter,
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            await OpenDocumentAsync(dialog.FileName);
        }
    }

    private void Window_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Ctrl + 滚轮 = 缩放（既有行为）。
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            StepZoom(e.Delta > 0 ? 1 : -1);
            return;
        }

        // 普通滚轮不拦截：直接交给页内 ScrollViewer 滚动连续文档。左右两栏的
        // ScrollChanged 已互相同步，滚轮在左栏还是右栏都会一起动；到页底继续滚
        // 会自然进入下一页，不再用 120px 的手动步进和 ScrollViewer 抢事件。
    }

    /// <summary>当前是否处于"可以翻页"的页视图（PDF、已打开、多于 1 页）。</summary>
    private bool CanScrollPages() =>
        !_closed && _path.Length > 0 && _kind == DocumentKind.Pdf && _knownPageCount > 1;

    /// <summary>按滚轮方向滚动可视页视图；已经在顶/底时返回 false。</summary>
    private bool TryScrollViewport(int step)
    {
        var view = _viewMode == DocumentViewMode.SourceOnly
            ? SourcePane
            : TranslationPane;
        if (view.Visibility != Visibility.Visible)
        {
            return false;
        }

        var scroll = view.Viewport;
        var target = scroll.VerticalOffset + (step * WheelScrollStep);
        var limit = Math.Max(0, scroll.ScrollableHeight);
        target = Math.Clamp(target, 0, limit);
        if (Math.Abs(target - scroll.VerticalOffset) < 0.5)
        {
            return false;
        }

        scroll.ScrollToVerticalOffset(target);
        return true;
    }

    /// <summary>问题段落列表中的一项（翻译失败，或译文可能超出原框）。</summary>
    public sealed class IssueItem
    {
        private IssueItem(DocumentBlock block, bool failure, string statusText)
        {
            Block = block;
            PageNumber = block.PageNumber;
            IsFailure = failure;
            StatusText = statusText;
            PageLabel = string.Format(
                CultureInfo.CurrentCulture,
                DocumentTranslationStrings.PageNumberFormat,
                block.PageNumber);
            var text = block.Text.Replace('\n', ' ').Trim();
            Preview = text.Length <= 90 ? text : text[..90] + "…";
            Signature = $"{block.Id}|{(int)block.Status}|{block.FailureMessage}";
        }

        public DocumentBlock Block { get; }

        public int PageNumber { get; }

        public bool IsFailure { get; }

        public string StatusText { get; }

        public string PageLabel { get; }

        public string Preview { get; }

        public Visibility RetryVisibility =>
            IsFailure ? Visibility.Visible : Visibility.Collapsed;

        internal string Signature { get; }

        internal static IssueItem Failure(DocumentBlock block) =>
            new(
                block,
                true,
                string.Format(
                    CultureInfo.CurrentCulture,
                    DocumentTranslationStrings.FailureFormat,
                    block.FailureMessage.Length > 0
                        ? block.FailureMessage
                        : DocumentTranslationStrings.FailureFallback));

        internal static IssueItem Overflow(DocumentBlock block) =>
            new(block, false, DocumentTranslationStrings.OverflowHint);
    }

    /// <summary>缩略图条里的一项。</summary>
    public sealed class ThumbnailItem : INotifyPropertyChanged
    {
        private ImageSource? _image;

        internal ThumbnailItem(int pageNumber, double width, double height)
        {
            PageNumber = pageNumber;
            ThumbnailWidth = width;
            ThumbnailHeight = height;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public int PageNumber { get; }

        public double ThumbnailWidth { get; }

        public double ThumbnailHeight { get; }

        public string PageLabel => PageNumber.ToString(CultureInfo.CurrentCulture);

        public ImageSource? Image
        {
            get => _image;
            internal set
            {
                _image = value;
                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(nameof(Image)));
            }
        }

        internal bool Attempted { get; set; }
    }

    /// <summary>把后台线程高频推来的块状态合并成每 120 ms 一次 UI 刷新。</summary>
    private sealed class CoalescingDocumentProgress : IProgress<DocumentStatusUpdate>
    {
        private readonly Dispatcher _dispatcher;
        private readonly Action<IReadOnlyList<DocumentStatusUpdate>> _flush;
        private readonly ConcurrentQueue<DocumentStatusUpdate> _queue = new();
        private readonly DispatcherTimer _timer;
        private int _scheduled;

        internal CoalescingDocumentProgress(
            Dispatcher dispatcher,
            Action<IReadOnlyList<DocumentStatusUpdate>> flush)
        {
            _dispatcher = dispatcher;
            _flush = flush;
            _timer = new DispatcherTimer(
                DispatcherPriority.Background,
                dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(
                    DocumentTranslationPolicy.ProgressThrottleMs)
            };
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                Flush();
            };
        }

        public void Report(DocumentStatusUpdate value)
        {
            _queue.Enqueue(value);
            if (Interlocked.Exchange(ref _scheduled, 1) == 1)
            {
                return;
            }

            _dispatcher.BeginInvoke(
                () =>
                {
                    if (_queue.IsEmpty)
                    {
                        Interlocked.Exchange(ref _scheduled, 0);
                        return;
                    }

                    _timer.Stop();
                    _timer.Start();
                },
                DispatcherPriority.Background);
        }

        internal void Flush()
        {
            var batch = new List<DocumentStatusUpdate>();
            while (_queue.TryDequeue(out var update))
            {
                batch.Add(update);
            }

            Interlocked.Exchange(ref _scheduled, 0);
            if (batch.Count > 0)
            {
                _flush(batch);
            }

            if (!_queue.IsEmpty && Interlocked.Exchange(ref _scheduled, 1) == 0)
            {
                _timer.Stop();
                _timer.Start();
            }
        }
    }
}
