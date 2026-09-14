using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Core.Vocabulary;

namespace LightTranslate.App;

public partial class TranslationCardWindow : Window
{
    private const double DefaultCardWidth = 430;
    private const double AutomaticContentMaxHeight = 236;
    private const double LoadingCardMinimumHeight = 154;
    private const double CompletedCardMinimumHeight = 300;
    private const double ExpandedCardMinimumHeight = 440;
    private const double MinimumVocabularyRegionHeight = 150;
    private const double DefaultVocabularyRegionHeight = 238;
    private const double DefaultVocabularyExpansion = 220;

    [Flags]
    private enum ResizeEdge
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8
    }

    private enum CardStatusKind
    {
        Loading,
        Success,
        Error
    }

    private ScreenPoint _anchor;
    private string _copyText = string.Empty;
    private string _latexSourceText = string.Empty;
    private string _latexText = string.Empty;
    // 本卡独占持有的框选截图；只有 OnClosed / ResetAutomaticSize 会清零它。
    private byte[]? _latexPng;
    private bool _isCompletedState;
    private bool _isUserPositioned;
    private int _sizeModeVersion;
    private VocabularyEntryDraft? _vocabularyCandidate;
    private bool _isVocabularyPanelExpanded;
    private double _collapsedCardHeight;
    // 记忆尺寸按读时取值：组合根每次保存都整体替换快照，卡片永远读到最新值，
    // 不需要谁把开关变化推给已经存在的卡片。
    private readonly Func<RememberedCardSize> _rememberedCardSize;

    public TranslationCardWindow(
        Func<RememberedCardSize> rememberedCardSize)
    {
        _rememberedCardSize = rememberedCardSize;
        InitializeComponent();
        SourceInitialized += (_, _) =>
            WindowPlacementService.MakeNonActivating(this);
    }

    public event EventHandler? CloseRequested;

    public event EventHandler? CancelRequested;

    public event EventHandler? RetryRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler<VocabularyAddRequestedEventArgs>?
        VocabularyAddRequested;

    public event EventHandler? VocabularyBookRequested;

    public event EventHandler? PinChanged;

    public event EventHandler<LatexRequestedEventArgs>? LatexRequested;

    public event EventHandler<CardResizedEventArgs>? CardResized;

    // 钉住按钮就是状态真源，控制器只读它，不另存一份。
    public bool IsPinned => PinButton.IsChecked == true;

    // 已关闭的窗口不能再 Hide/Show，控制器靠它挡掉迟到的异步回写。
    public bool IsClosed { get; private set; }

    protected override void OnClosed(EventArgs e)
    {
        IsClosed = true;
        // Closed 是卡片移出集合的唯一入口，所有关闭路径都会经过这里，
        // 所以截图的清零只需要挂在这一处。
        ClearLatexSource();
        base.OnClosed(e);
    }

    public void ShowLoadingNear(
        ScreenPoint anchor,
        TranslationMode mode)
    {
        _anchor = anchor;
        _isUserPositioned = false;
        ResetAutomaticSize();
        HeaderText.Text = mode switch
        {
            TranslationMode.Word => "单词释义",
            TranslationMode.Paragraph => "段落翻译",
            _ => throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "不支持的翻译模式。")
        };
        SetStatus("正在翻译", CardStatusKind.Loading);
        SetTextContent("正在连接翻译服务…");
        _copyText = string.Empty;
        CancelButton.Visibility = Visibility.Visible;
        SettingsButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        PinButton.Visibility = Visibility.Collapsed;
        WindowPlacementService.PlaceAndShow(this, anchor);
    }

    public void ShowOcrLoadingNear(
        ScreenPoint anchor,
        bool screenshotWillBeSent)
    {
        _anchor = anchor;
        _isUserPositioned = false;
        ResetAutomaticSize();
        HeaderText.Text = "OCR 框选";
        SetStatus("正在本地识别", CardStatusKind.Loading);
        SetTextContent(
            screenshotWillBeSent
                ? "截图只在本机内存中处理；点击「转 LaTeX」时才会发送给当前翻译服务。"
                : "截图只在本机内存中处理，不会上传。");
        _copyText = string.Empty;
        CancelButton.Visibility = Visibility.Visible;
        SettingsButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        PinButton.Visibility = Visibility.Collapsed;
        WindowPlacementService.PlaceAndShow(this, anchor);
    }

    public void ShowStreaming(string partialText)
    {
        SetStatus("正在生成译文", CardStatusKind.Loading);
        SetTextContent(partialText);
        RefreshPlacement();
    }

    public void ShowStillTranslating()
    {
        SetStatus(
            "响应较慢，仍在翻译",
            CardStatusKind.Loading);
        CancelButton.Visibility = Visibility.Visible;
    }

    public void ShowParagraph(
        string result,
        VocabularyEntryDraft? vocabularyCandidate = null,
        bool isAlreadySaved = false)
    {
        HeaderText.Text = "段落翻译";
        SetStatus("翻译完成", CardStatusKind.Success);
        SetTextContent(result);
        _copyText = result;
        ShowCompletedActions(
            vocabularyCandidate,
            isAlreadySaved);
        RefreshPlacement();
        EnableResizingAfterLayout();
    }

    public void ShowWord(
        WordDefinition definition,
        VocabularyEntryDraft? vocabularyCandidate = null,
        bool isAlreadySaved = false)
    {
        HeaderText.Text = "单词释义";
        SetStatus("查询完成", CardStatusKind.Success);
        ResultText.Visibility = Visibility.Collapsed;
        WordPanel.Visibility = Visibility.Visible;
        WordText.Text = definition.Word;
        PhoneticText.Text = definition.Phonetic;
        SensesPanel.Children.Clear();

        var copyBuilder = new StringBuilder()
            .Append(definition.Word)
            .Append(' ')
            .AppendLine(definition.Phonetic);
        foreach (var sense in definition.Senses)
        {
            var meaningText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Foreground = (System.Windows.Media.Brush)FindResource(
                    "TextBrush"),
                FontFamily = new System.Windows.Media.FontFamily(
                    "Microsoft YaHei UI"),
                FontSize = 13.5,
                LineHeight = 23,
                VerticalAlignment = VerticalAlignment.Center,
                Text = string.Join("；", sense.Meanings)
            };
            var senseGrid = new Grid();
            senseGrid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = GridLength.Auto });
            senseGrid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var partOfSpeech = new Border
            {
                Margin = new Thickness(0, 1, 11, 0),
                Padding = new Thickness(7, 3, 7, 3),
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(8),
                Background = (System.Windows.Media.Brush)FindResource(
                    "AccentSoftBrush"),
                Child = new TextBlock
                {
                    Text = sense.PartOfSpeech,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (System.Windows.Media.Brush)FindResource(
                        "AccentBrush")
                }
            };
            Grid.SetColumn(meaningText, 1);
            senseGrid.Children.Add(partOfSpeech);
            senseGrid.Children.Add(meaningText);

            var row = new Border
            {
                Margin = new Thickness(0, 0, 0, 7),
                Padding = new Thickness(11, 9, 11, 9),
                CornerRadius = new CornerRadius(9),
                Background = (System.Windows.Media.Brush)FindResource(
                    "PanelBrush"),
                BorderThickness = new Thickness(0),
                Child = senseGrid
            };
            SensesPanel.Children.Add(row);
            copyBuilder
                .Append(sense.PartOfSpeech)
                .Append(' ')
                .AppendLine(string.Join("；", sense.Meanings));
        }

        _copyText = copyBuilder.ToString().TrimEnd();
        ShowCompletedActions(
            vocabularyCandidate,
            isAlreadySaved);
        RefreshPlacement();
        EnableResizingAfterLayout();
    }

    public void ShowError(
        string message,
        bool canRetry,
        bool canOpenSettings = false)
    {
        HeaderText.Text = "翻译未完成";
        SetStatus("需要处理", CardStatusKind.Error);
        SetTextContent(message);
        _copyText = string.Empty;
        _isCompletedState = false;
        LatexButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        PinButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = canRetry
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Configuration faults cannot be retried away, so the only useful
        // action is the one that fixes them. Without this the error card would
        // offer no action at all.
        SettingsButton.Visibility = canOpenSettings
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshPlacement();
    }

    // LaTeX 源随卡片走：文字是本次捕获的原文，截图来自 OCR 框选。
    // png 的所有权在此移交，调用方不应再持有或清零它。
    public void SetLatexSource(string text, byte[]? png)
    {
        ClearLatexSource();
        _latexSourceText = text ?? string.Empty;
        _latexPng = png;
    }

    public bool HasLatexSource =>
        _latexPng is not null ||
        !string.IsNullOrWhiteSpace(_latexSourceText);

    // OCR 只拿到截图、没有可用文字时走这里：卡片直接进入「可转 LaTeX」态。
    public void ShowLatexReady(string hint)
    {
        HeaderText.Text = "公式转 LaTeX";
        SetStatus("可以转换", CardStatusKind.Success);
        SetTextContent(hint);
        _copyText = string.Empty;
        CancelButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        SettingsButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        AddVocabularyButton.Visibility = Visibility.Collapsed;
        VocabularyShelf.Visibility = Visibility.Collapsed;
        PinButton.Visibility = Visibility.Visible;
        _isCompletedState = true;
        LatexButton.Visibility = HasLatexSource
            ? Visibility.Visible
            : Visibility.Collapsed;
        MinHeight = CompletedCardMinimumHeight;
        RefreshPlacement();
        // 纯公式卡也是完成态，同样该套用记忆尺寸并放开缩放。1.3.6 漏了这一步，
        // 而默认开启「发送截图给视觉模型」之后，这条路径正是公式裁选的常见落点。
        EnableResizingAfterLayout();
    }

    public void ShowLatexLoading()
    {
        LatexStatusText.Text = "正在转换…";
        LatexText.Text = "正在把公式转换为 LaTeX…";
        LatexCopyButton.Visibility = Visibility.Collapsed;
        LatexShelf.Visibility = Visibility.Visible;
        LatexButton.IsEnabled = false;
        SetStatus("正在转换", CardStatusKind.Loading);
        RefreshPlacement();
    }

    public void ShowLatex(string latex)
    {
        _latexText = latex;
        LatexText.Text = latex;
        LatexStatusText.Text = "LaTeX 源码";
        LatexCopyButton.Visibility = Visibility.Visible;
        LatexShelf.Visibility = Visibility.Visible;
        LatexButton.IsEnabled = true;
        SetStatus("已转换为 LaTeX", CardStatusKind.Success);
        RefreshPlacement();
    }

    public void ShowLatexFailure(string message)
    {
        LatexStatusText.Text = "转换未完成";
        LatexText.Text = message;
        LatexCopyButton.Visibility = Visibility.Collapsed;
        LatexShelf.Visibility = Visibility.Visible;
        LatexButton.IsEnabled = true;
        SetStatus(message, CardStatusKind.Error);
        RefreshPlacement();
    }

    // 视觉预算放不下截图：仍然是纯文字请求，必须让用户知道，但不能报成错误。
    public void ShowLatexNotice(string message)
    {
        LatexStatusText.Text = message;
        SetStatus(message, CardStatusKind.Loading);
    }

    private void ClearLatexSource()
    {
        if (_latexPng is not null)
        {
            CryptographicOperations.ZeroMemory(_latexPng);
            _latexPng = null;
        }

        _latexSourceText = string.Empty;
        _latexText = string.Empty;
        LatexStatusText.Text = "LaTeX 源码";
        LatexText.Text = string.Empty;
        LatexShelf.Visibility = Visibility.Collapsed;
        LatexCopyButton.Visibility = Visibility.Collapsed;
        LatexButton.Visibility = Visibility.Collapsed;
        LatexButton.IsEnabled = true;
    }

    private void LatexButton_OnClick(object sender, RoutedEventArgs e) =>
        LatexRequested?.Invoke(
            this,
            new LatexRequestedEventArgs(_latexSourceText, _latexPng));

    private void LatexCopyButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_latexText))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(_latexText);
            SetStatus("已复制 LaTeX", CardStatusKind.Success);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            SetStatus("剪贴板正忙，请重试", CardStatusKind.Error);
        }
    }

    private void SetTextContent(string text)
    {
        WordPanel.Visibility = Visibility.Collapsed;
        ResultText.Visibility = Visibility.Visible;
        ResultText.Text = text;
    }

    public void SetVocabularyEntries(
        IReadOnlyList<VocabularyEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        VocabularyCountText.Text = entries.Count == 0
            ? "生词本"
            : $"生词本 · {entries.Count}";
        VocabularyEmptyText.Visibility = entries.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        VocabularyPreviewItems.ItemsSource =
            entries.Take(5).ToArray();

        if (_vocabularyCandidate is not null)
        {
            SetVocabularySavedState(
                entries.Any(
                    entry => string.Equals(
                        entry.Term,
                        _vocabularyCandidate.Term,
                        StringComparison.OrdinalIgnoreCase)));
        }
    }

    public void ShowVocabularySaving(
        VocabularyEntryDraft draft)
    {
        if (!Equals(_vocabularyCandidate, draft))
        {
            return;
        }

        AddVocabularyButton.IsEnabled = false;
        AddVocabularyButton.Content = "正在保存…";
    }

    public void ShowVocabularySaved(
        VocabularyEntryDraft draft)
    {
        if (!Equals(_vocabularyCandidate, draft))
        {
            return;
        }

        SetVocabularySavedState(true);
        SetStatus("已加入生词本", CardStatusKind.Success);
    }

    public void ShowVocabularySaveError(
        VocabularyEntryDraft draft,
        string message)
    {
        if (!Equals(_vocabularyCandidate, draft))
        {
            return;
        }

        AddVocabularyButton.IsEnabled = true;
        AddVocabularyButton.Content = "重试加入";
        SetStatus(message, CardStatusKind.Error);
    }

    private void ShowCompletedActions(
        VocabularyEntryDraft? vocabularyCandidate,
        bool isAlreadySaved)
    {
        _vocabularyCandidate = vocabularyCandidate;
        CancelButton.Visibility = Visibility.Collapsed;
        SettingsButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        AddVocabularyButton.Visibility =
            vocabularyCandidate is null
                ? Visibility.Collapsed
                : Visibility.Visible;
        SetVocabularySavedState(isAlreadySaved);
        CopyButton.Visibility = Visibility.Visible;
        PinButton.Visibility = Visibility.Visible;
        VocabularyShelf.Visibility = Visibility.Visible;
        _isCompletedState = true;
        LatexButton.Visibility = HasLatexSource
            ? Visibility.Visible
            : Visibility.Collapsed;
        MinHeight = CompletedCardMinimumHeight;
    }

    private void ResetAutomaticSize()
    {
        _sizeModeVersion++;
        _vocabularyCandidate = null;
        _isCompletedState = false;
        ClearLatexSource();
        SetVocabularyPanelExpanded(
            isExpanded: false,
            adjustHeight: false);
        ResultRow.Height = GridLength.Auto;
        VocabularyRow.Height = GridLength.Auto;
        VocabularyShelf.Visibility = Visibility.Collapsed;
        AddVocabularyButton.Visibility = Visibility.Collapsed;
        ResizeLayer.Visibility = Visibility.Collapsed;
        // 只收敛可见性，不动 PinButton.IsChecked：程序化改 IsChecked 会触发
        // Unchecked → PinChanged，让控制器在「重置尺寸」的中间态里重入关闭/驱逐逻辑。
        PinButton.Visibility = Visibility.Collapsed;
        MinHeight = LoadingCardMinimumHeight;
        InteractionHintText.Text = "拖动移动";
        ResultScrollViewer.MaxHeight = AutomaticContentMaxHeight;
        SizeToContent = SizeToContent.Height;
        ClearValue(HeightProperty);
        Width = DefaultCardWidth;
    }

    private void SetVocabularySavedState(bool isSaved)
    {
        if (_vocabularyCandidate is null)
        {
            AddVocabularyButton.IsEnabled = false;
            AddVocabularyButton.Content = "加入生词本";
            return;
        }

        AddVocabularyButton.IsEnabled = !isSaved;
        AddVocabularyButton.Content = isSaved
            ? "已加入"
            : "加入生词本";
    }

    private void EnableResizingAfterLayout()
    {
        var sizeModeVersion = _sizeModeVersion;
        Dispatcher.BeginInvoke(
            () =>
            {
                // 判据是「已进入完成态」，不是「复制按钮可见」——后者只是它的
                // 一个巧合代理，换成没有译文可复制的卡片就会静默失配。
                if (sizeModeVersion != _sizeModeVersion ||
                    !_isCompletedState)
                {
                    return;
                }

                var resolved = CardSizePolicy.Resolve(
                    _rememberedCardSize(),
                    new CardSizeBounds(
                        MinWidth,
                        MaxWidth,
                        MinHeight,
                        MaxHeight),
                    WindowPlacementService.ResolveWorkAreaSizeInDips(
                        _anchor));

                // resolved 为 null 时这一段就是升级前的算术，逐字节一致。
                var completedWidth = resolved?.Width ?? Math.Clamp(
                    ActualWidth,
                    MinWidth,
                    MaxWidth);
                var completedHeight = resolved?.Height ?? Math.Clamp(
                    ActualHeight,
                    MinHeight,
                    MaxHeight);

                SizeToContent = SizeToContent.Manual;
                Width = completedWidth;
                Height = completedHeight;
                ResultRow.Height = new GridLength(
                    1,
                    GridUnitType.Star);
                ResultScrollViewer.MaxHeight =
                    double.PositiveInfinity;
                ResizeLayer.Visibility = Visibility.Visible;
                UpdateInteractionHint();

                // 只有真的套用了记忆尺寸才重新定位：上面这次改写让窗口比
                // PlaceAndShow 计算时更宽或更高，1100 宽的记忆尺寸可能整块
                // 伸出工作区右侧。开关关闭时不走这一步，行为与旧版一致。
                if (resolved is not null)
                {
                    RefreshPlacement();
                }
            },
            DispatcherPriority.ContextIdle);
    }

    private void SetStatus(
        string text,
        CardStatusKind kind)
    {
        StatusText.Text = text;
        StatusPill.Visibility = Visibility.Visible;

        var (background, border, foreground) = kind switch
        {
            CardStatusKind.Success => (
                "StatusSuccessBackground",
                "StatusSuccessBorder",
                "StatusSuccessForeground"),
            CardStatusKind.Error => (
                "StatusErrorBackground",
                "StatusErrorBorder",
                "StatusErrorForeground"),
            _ => (
                "StatusLoadingBackground",
                "StatusLoadingBorder",
                "StatusLoadingForeground")
        };

        StatusPill.Background =
            (System.Windows.Media.Brush)FindResource(background);
        StatusPill.BorderBrush =
            (System.Windows.Media.Brush)FindResource(border);
        StatusText.Foreground =
            (System.Windows.Media.Brush)FindResource(foreground);
        StatusDot.Fill =
            (System.Windows.Media.Brush)FindResource(foreground);
    }

    private void RefreshPlacement()
    {
        if (_isUserPositioned)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            () =>
            {
                if (!_isUserPositioned)
                {
                    WindowPlacementService.PlaceAndShow(
                        this,
                        _anchor);
                }
            },
            DispatcherPriority.Loaded);
    }

    private void DragSurface_OnMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            e.LeftButton != MouseButtonState.Pressed ||
            IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        var wasUserPositioned = _isUserPositioned;
        _isUserPositioned = true;
        try
        {
            DragMove();
            e.Handled = true;
        }
        catch (InvalidOperationException)
        {
            _isUserPositioned = wasUserPositioned;
        }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is
                System.Windows.Controls.Primitives.ButtonBase)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void ResizeThumb_OnDragStarted(
        object sender,
        DragStartedEventArgs e)
    {
        _isUserPositioned = true;
    }

    private void ResizeThumb_OnDragDelta(
        object sender,
        DragDeltaEventArgs e)
    {
        if (ResizeLayer.Visibility != Visibility.Visible ||
            sender is not Thumb { Tag: string edgeName } ||
            !TryParseResizeEdge(edgeName, out var edge))
        {
            return;
        }

        ResizeFromEdge(
            edge,
            e.HorizontalChange,
            e.VerticalChange);
    }

    // 只在拖动结束时上报一次：挂在 DragDelta 上会让 settings.json 变成
    // 每秒几十次的随机写。
    private void ResizeThumb_OnDragCompleted(
        object sender,
        DragCompletedEventArgs e)
    {
        if (!_isCompletedState ||
            SizeToContent != SizeToContent.Manual)
        {
            return;
        }

        // 生词本展开时 Height 是「展开后的高度」，把它记成下次的基准会让每
        // 次展开又叠一层 DefaultVocabularyExpansion。要记的是收起态的高度，
        // 而 _collapsedCardHeight 正是它，且已被外缘拖动同步修正过。
        var height =
            _isVocabularyPanelExpanded && _collapsedCardHeight > 0
                ? _collapsedCardHeight
                : Height;
        CardResized?.Invoke(
            this,
            new CardResizedEventArgs(new ScreenSize(Width, height)));
    }

    private void ResizeFromEdge(
        ResizeEdge edge,
        double horizontalChange,
        double verticalChange)
    {
        var currentWidth = ActualWidth;
        var currentHeight = ActualHeight;

        if (edge.HasFlag(ResizeEdge.Left))
        {
            var targetWidth = Math.Clamp(
                currentWidth - horizontalChange,
                MinWidth,
                MaxWidth);
            Left += currentWidth - targetWidth;
            Width = targetWidth;
        }
        else if (edge.HasFlag(ResizeEdge.Right))
        {
            Width = Math.Clamp(
                currentWidth + horizontalChange,
                MinWidth,
                MaxWidth);
        }

        if (edge.HasFlag(ResizeEdge.Top))
        {
            var targetHeight = Math.Clamp(
                currentHeight - verticalChange,
                MinHeight,
                MaxHeight);
            Top += currentHeight - targetHeight;
            Height = targetHeight;
            UpdateCollapsedHeightForOuterResize(
                targetHeight - currentHeight);
        }
        else if (edge.HasFlag(ResizeEdge.Bottom))
        {
            var targetHeight = Math.Clamp(
                currentHeight + verticalChange,
                MinHeight,
                MaxHeight);
            Height = targetHeight;
            UpdateCollapsedHeightForOuterResize(
                targetHeight - currentHeight);
        }
    }

    private void SetVocabularyPanelExpanded(
        bool isExpanded,
        bool adjustHeight)
    {
        if (_isVocabularyPanelExpanded == isExpanded)
        {
            return;
        }

        _isVocabularyPanelExpanded = isExpanded;
        VocabularyPanel.Visibility = isExpanded
            ? Visibility.Visible
            : Visibility.Collapsed;
        VocabularySplitter.Visibility = isExpanded
            ? Visibility.Visible
            : Visibility.Collapsed;
        VocabularyChevron.RenderTransformOrigin =
            new System.Windows.Point(0.5, 0.5);
        VocabularyChevron.RenderTransform = new RotateTransform(
            isExpanded ? 180 : 0);

        if (isExpanded)
        {
            var currentHeight = Math.Clamp(
                ActualHeight > 0 ? ActualHeight : Height,
                CompletedCardMinimumHeight,
                MaxHeight);
            var currentResultHeight = Math.Max(
                ResultRow.ActualHeight,
                ResultRow.MinHeight);
            _collapsedCardHeight = currentHeight;
            MinHeight = ExpandedCardMinimumHeight;
            VocabularyRow.MinHeight =
                MinimumVocabularyRegionHeight;
            ResultRow.Height = new GridLength(
                currentResultHeight,
                GridUnitType.Star);
            VocabularyRow.Height = new GridLength(
                DefaultVocabularyRegionHeight,
                GridUnitType.Star);

            if (adjustHeight &&
                SizeToContent == SizeToContent.Manual)
            {
                Height = Math.Clamp(
                    currentHeight + DefaultVocabularyExpansion,
                    ExpandedCardMinimumHeight,
                    MaxHeight);
            }
        }
        else
        {
            VocabularyRow.MinHeight = 0;
            ResultRow.Height = new GridLength(
                1,
                GridUnitType.Star);
            VocabularyRow.Height = GridLength.Auto;
            MinHeight = CompletedCardMinimumHeight;

            if (adjustHeight &&
                SizeToContent == SizeToContent.Manual &&
                _collapsedCardHeight > 0)
            {
                Height = Math.Clamp(
                    _collapsedCardHeight,
                    CompletedCardMinimumHeight,
                    MaxHeight);
            }

            _collapsedCardHeight = 0;
        }

        UpdateInteractionHint();
        RefreshPlacement();
    }

    private void UpdateCollapsedHeightForOuterResize(double heightChange)
    {
        if (!_isVocabularyPanelExpanded ||
            _collapsedCardHeight <= 0 ||
            Math.Abs(heightChange) < 0.01)
        {
            return;
        }

        _collapsedCardHeight = Math.Clamp(
            _collapsedCardHeight + heightChange,
            CompletedCardMinimumHeight,
            MaxHeight);
    }

    private static bool TryParseResizeEdge(
        string edgeName,
        out ResizeEdge edge)
    {
        edge = edgeName switch
        {
            "Left" => ResizeEdge.Left,
            "Top" => ResizeEdge.Top,
            "Right" => ResizeEdge.Right,
            "Bottom" => ResizeEdge.Bottom,
            "TopLeft" => ResizeEdge.Top | ResizeEdge.Left,
            "TopRight" => ResizeEdge.Top | ResizeEdge.Right,
            "BottomLeft" => ResizeEdge.Bottom | ResizeEdge.Left,
            "BottomRight" => ResizeEdge.Bottom | ResizeEdge.Right,
            _ => ResizeEdge.None
        };
        return edge != ResizeEdge.None;
    }

    private void PinButton_OnChecked(
        object sender,
        RoutedEventArgs e) =>
        OnPinToggled(isPinned: true);

    private void PinButton_OnUnchecked(
        object sender,
        RoutedEventArgs e) =>
        OnPinToggled(isPinned: false);

    private void OnPinToggled(bool isPinned)
    {
        if (isPinned)
        {
            // 钉住即视为用户已定位：RefreshPlacement 不再按锚点把卡片拽回去。
            _isUserPositioned = true;

            // 正常路径下 EnableResizingAfterLayout 已经把尺寸固化成 Manual；
            // 这里兜住「刚出结果就立刻点钉住、ContextIdle 回调还没跑」那一瞬，
            // 否则后续任何重排都会让钉住的卡片自己长高、底边漂走。
            if (SizeToContent != SizeToContent.Manual)
            {
                Width = Math.Clamp(ActualWidth, MinWidth, MaxWidth);
                Height = Math.Clamp(ActualHeight, MinHeight, MaxHeight);
                SizeToContent = SizeToContent.Manual;
            }
        }

        UpdateInteractionHint();
        PinChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateInteractionHint() =>
        InteractionHintText.Text = (IsPinned, _isVocabularyPanelExpanded) switch
        {
            (true, true) => "已钉住 · 拖动移动 · 分隔条/边缘调大小",
            (true, false) => "已钉住 · 拖动移动 · 边缘调大小",
            (false, true) => "拖动移动 · 分隔条/边缘调大小",
            (false, false) => "拖动移动 · 边缘调大小"
        };

    private void CopyButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_copyText))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(_copyText);
            SetStatus(
                "已复制到剪贴板",
                CardStatusKind.Success);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            SetStatus(
                "剪贴板正忙，请重试",
                CardStatusKind.Error);
        }
    }

    private void AddVocabularyButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        if (_vocabularyCandidate is null ||
            !AddVocabularyButton.IsEnabled)
        {
            return;
        }

        VocabularyAddRequested?.Invoke(
            this,
            new VocabularyAddRequestedEventArgs(
                _vocabularyCandidate));
    }

    private void VocabularyToggle_OnClick(
        object sender,
        RoutedEventArgs e) =>
        SetVocabularyPanelExpanded(
            !_isVocabularyPanelExpanded,
            adjustHeight: true);

    private void OpenVocabularyBook_OnClick(
        object sender,
        RoutedEventArgs e) =>
        VocabularyBookRequested?.Invoke(this, EventArgs.Empty);

    private void SettingsButton_OnClick(
        object sender,
        RoutedEventArgs e) =>
        SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void RetryButton_OnClick(
        object sender,
        RoutedEventArgs e) =>
        RetryRequested?.Invoke(this, EventArgs.Empty);

    private void CancelButton_OnClick(
        object sender,
        RoutedEventArgs e) =>
        CancelRequested?.Invoke(this, EventArgs.Empty);

    private void CloseButton_OnClick(
        object sender,
        RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);
}
