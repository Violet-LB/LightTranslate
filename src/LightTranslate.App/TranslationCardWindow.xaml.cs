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
using LightTranslate.Infrastructure.Selection;

namespace LightTranslate.App;

public partial class TranslationCardWindow : Window
{
    private const double DefaultCardWidth = 404;
    private const double AutomaticContentMaxHeight = 236;
    private const double LoadingCardMinimumHeight = 154;
    private const double CompletedCardMinimumHeight = 226;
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
    private bool _isTranslationIncomplete;
    private bool _slowNoticeShown;
    private bool _mathNeedsReview;
    public string SourceText { get; private set; } = string.Empty;
    public bool SourceIsOcr { get; private set; }
    public ScreenPoint Anchor => _anchor;
    private string _latexSourceText = string.Empty;
    private string _latexText = string.Empty;
    // 本卡独占截图。关闭、收起、复用或关闭发送权限时清零。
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
    private readonly Action<string>? _copyToClipboard;

    public TranslationCardWindow(
        Func<RememberedCardSize> rememberedCardSize,
        Action<string>? copyToClipboard = null)
    {
        _rememberedCardSize = rememberedCardSize;
        _copyToClipboard = copyToClipboard;
        InitializeComponent();
        InitializeReadingControls();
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

    public event EventHandler? LatexCancelRequested;
    public event EventHandler? FormulaImageRequested;
    internal event Action<Core.Reading.ReadingSnapshot>? ReadingRequested;

    public event EventHandler<CardResizedEventArgs>? CardResized;

    // 钉住按钮就是状态真源，控制器只读它，不另存一份。
    public bool IsPinned => PinButton.IsChecked == true;

    // 已关闭的窗口不能再 Hide/Show，控制器靠它挡掉迟到的异步回写。
    public bool IsClosed { get; private set; }

    protected override void OnClosed(EventArgs e)
    {
        CancelReview();
        IsClosed = true;
        _readingRevision++;
        _copyFeedbackTimer.Stop();
        // 已钉住的卡片也在实际关闭时释放图片。
        ClearLatexSource();
        SetSource(string.Empty, false);
        _copyText = string.Empty;
        base.OnClosed(e);
    }

    public void ShowLoadingNear(
        ScreenPoint anchor,
        TranslationMode mode,
        ScreenRect? selectionBounds = null)
    {
        SelectionBounds = selectionBounds;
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
        _slowNoticeShown = false;
        CancelButton.Content = "停止";
        CancelButton.ToolTip = "停止生成，保留已有译文。按 Esc 可关闭卡片";
        _copyText = string.Empty;
        CancelButton.Visibility = Visibility.Visible;
        SettingsButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        PinButton.Visibility = Visibility.Collapsed;
        WindowPlacementService.PlaceAndShow(this, anchor, avoidSelection: selectionBounds, avoidPointer: true);
    }

    public void ShowOcrLoadingNear(
        ScreenPoint anchor,
        bool screenshotWillBeSent)
    {
        SelectionBounds = null;
        _anchor = anchor;
        _isUserPositioned = false;
        ResetAutomaticSize();
        HeaderText.Text = "OCR 框选";
        SetStatus("正在本地识别", CardStatusKind.Loading);
        CancelButton.Content = "取消";
        CancelButton.ToolTip = null;
        SetTextContent(
            screenshotWillBeSent
                ? "截图只在本机内存中处理；点击「转 LaTeX」或「按原图校对译文」时才发送给公式模型。"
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
        _copyText = partialText;
        SetStatus("正在翻译与排版", CardStatusKind.Loading);
        SetTextContent(partialText);
        FollowStreamingText();
        RefreshPlacement();
    }

    internal void ShowWaitTime(long elapsed, long idle)
    {
        if (!CancelButton.IsVisible || IsClosed || elapsed < 2) return;
        if (_copyText.Length > 0)
        {
            if (idle >= 5) SetStatus($"等待下文 · {idle} 秒", CardStatusKind.Loading);
            return;
        }
        SetStatus($"等待响应 · {elapsed} 秒", CardStatusKind.Loading);
        if (elapsed < 10 || _slowNoticeShown) return;
        _slowNoticeShown = true;
        SetTextContent("服务尚未返回译文。可继续等待，或停止后在这里重试。");
        RefreshPlacement();
    }

    internal void ShowStopped(string? partialText)
    {
        ShowError("可直接用原选文重新尝试。", canRetry: true, partialText: partialText);
        HeaderText.Text = "翻译已停止";
        if (_isTranslationIncomplete) TranslationNoticeText.Text = "译文尚未完成，可复制已有内容或重试。";
        SetStatus(_isTranslationIncomplete ? "已保留部分译文" : "已保留原文", CardStatusKind.Loading);
    }

    public void ShowParagraph(
        string result,
        VocabularyEntryDraft? vocabularyCandidate = null,
        bool isAlreadySaved = false,
        bool mathNeedsReview = false)
    {
        HeaderText.Text = "段落翻译";
        _readingRevision++;
        SetStatus("翻译完成", CardStatusKind.Success);
        SetTextContent(result);
        _copyText = result;
        CheckValues.Visibility = !string.IsNullOrWhiteSpace(SourceText) &&
            Core.Reading.TranslationReview.Compare(SourceText, result, []).HasDifferences
            ? Visibility.Visible : Visibility.Collapsed;
        ShowCompletedActions(
            vocabularyCandidate,
            isAlreadySaved);
        ReadingToolbar.Visibility = Visibility.Visible;
        UpdateReadingTools();
        _mathNeedsReview = mathNeedsReview || MathOutputQuality.HasReviewMarker(result) ||
            MathOutputQuality.HasUnformattedMath(result) || ResultText.FallbackFormulaCount > 0;
        TranslationNoticeText.Visibility = _mathNeedsReview ? Visibility.Visible : Visibility.Collapsed;
        FormulaImageButton.Visibility = _mathNeedsReview || _latexPng is not null
            ? Visibility.Visible : Visibility.Collapsed;
        FormulaImageButton.Content = _latexPng is not null ? "按原图校对译文" : "框选原图校对";
        FormulaImageButton.ToolTip = _latexPng is not null
            ? "将本次框选原图发送给公式模型重新识别与翻译，完成后替换当前译文。需要支持图片的模型。"
            : "框选后点击「按原图校对译文」。发送截图需在设置中开启，并选择支持图片的公式模型。";
        if (_mathNeedsReview)
        {
            SetStatus("译文已生成 · 公式待核对", CardStatusKind.Error);
            TranslationNoticeText.Text =
                "部分公式未能可靠排版，或复制 / OCR 丢失了上下标、横线等结构。请按原图校对。";
        }
        RefreshPlacement();
        EnableResizingAfterLayout();
    }

    public void ShowWord(
        WordDefinition definition,
        VocabularyEntryDraft? vocabularyCandidate = null,
        bool isAlreadySaved = false)
    {
        HeaderText.Text = "单词释义";
        if (SizeToContent == SizeToContent.Height) Width = 386;
        ReadingToolbar.Visibility = Visibility.Collapsed;
        SetStatus("查询完成", CardStatusKind.Success);
        ResultText.Visibility = Visibility.Collapsed;
        WordPanel.Visibility = Visibility.Visible;
        WordText.Text = definition.Word;
        PhoneticText.Text = definition.Phonetic;
        PhoneticBadge.Visibility = string.IsNullOrWhiteSpace(definition.Phonetic) ? Visibility.Collapsed : Visibility.Visible;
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
                FontFamily = MathTextView.ReadingFontFamily,
                FontSize = 14.5,
                FontWeight = FontWeights.Medium,
                LineHeight = 23,
                VerticalAlignment = VerticalAlignment.Center,
                Text = string.Join("；", sense.Meanings)
            };
            meaningText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            var senseGrid = new Grid();
            senseGrid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = GridLength.Auto });
            senseGrid.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var partOfSpeech = new Border
            {
                Margin = new Thickness(0, 1, 11, 0),
                Padding = new Thickness(0, 3, 0, 3),
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(0),
                Child = new TextBlock
                {
                    Text = sense.PartOfSpeech,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 94,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold
                }
            };
            partOfSpeech.Background = System.Windows.Media.Brushes.Transparent;
            ((TextBlock)partOfSpeech.Child).SetResourceReference(TextBlock.ForegroundProperty, "ReaderSun");
            Grid.SetColumn(meaningText, 1);
            senseGrid.Children.Add(partOfSpeech);
            senseGrid.Children.Add(meaningText);

            var row = new Border
            {
                Margin = new Thickness(0, 0, 0, 7),
                Padding = new Thickness(0, 3, 0, 3),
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
        bool canOpenSettings = false,
        string? partialText = null)
    {
        var retained = partialText ?? _copyText;
        if (!string.IsNullOrWhiteSpace(retained))
        {
            ShowParagraph(retained);
            _isTranslationIncomplete = true;
            ReviewButton.Visibility = CollectButton.Visibility = Visibility.Collapsed;
            HeaderText.Text = "段落翻译 · 未完成";
            SetStatus("已保留部分译文", CardStatusKind.Error);
            TranslationNoticeText.Text = message + " 已有译文可能不完整，可复制或重试。";
            TranslationNoticeText.Visibility = Visibility.Visible;
            CopyLabel.Text = "复制已有译文";
            RetryButton.Content = "重试";
            PinButton.Visibility = Visibility.Collapsed;
            RetryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
            SettingsButton.Visibility = canOpenSettings ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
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

        if (SourceText.Length>0)
        {
            DragHint.Visibility=Visibility.Collapsed;
            QuickStrip.Visibility=OriginalButton.Visibility=Visibility.Visible;
            OriginalButton.Content=SourceIsOcr ? "查看取字" : "查看原文";
            ReviewButton.Visibility=CollectButton.Visibility=MoreActions.Visibility=Visibility.Collapsed;
        }
        SettingsButton.Visibility = canOpenSettings
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshPlacement();
    }

    internal void ProfileReady(string model)
    {
        if (!IsVisible || IsClosed || IsPinned || !SettingsButton.IsVisible || SourceText.Length==0) return;
        SettingsButton.Visibility=Visibility.Collapsed;
        RetryButton.Visibility=Visibility.Visible;
        RetryButton.Content=SourceIsOcr ? "翻译已识别文字" : "翻译原选区";
        HeaderText.Text="继续翻译";
        SetStatus("设置已更新，等待确认",CardStatusKind.Success);
        var message=$"已切换到 {model}。确认后再发送当前文字。";
        if (_isTranslationIncomplete) TranslationNoticeText.Text=message+" 此前的译文未完成。";
        else SetTextContent(message);
        RefreshPlacement();
    }

    internal void DismissForReuse()
    {
        if (IsPinned || IsClosed) return;
        if (!IsVisible && SourceText.Length==0 && _latexPng==null) return;
        Hide();
        ResetAutomaticSize();
        SetTextContent("");
        WordText.Text="";
        SensesPanel.Children.Clear();
    }

    internal void RevokeScreenshot()
    {
        if (_latexPng==null) return;
        CryptographicOperations.ZeroMemory(_latexPng);
        _latexPng=null;
        FormulaOnly.Visibility=FormulaImageButton.Visibility=Visibility.Collapsed;
        if (!HasLatexSource)
        {
            LatexButton.Visibility=Visibility.Collapsed;
            if (IsVisible && _latexText.Length==0 && SourceText.Length==0)
            {
                SetTextContent("发送截图已关闭，原图已从卡片移除。需要识别公式时请重新框选。");
                SetStatus("未保留截图",CardStatusKind.Success);
            }
        }
    }

    public void SetSource(string text, bool isOcr)
    {
        SourceText = text;
        SourceIsOcr = isOcr;
    }

    public byte[]? TakeLatexScreenshot()
    {
        var png = _latexPng;
        _latexPng = null;
        return png;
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
        RefreshQuickActions();
        LatexButton.Visibility = HasLatexSource
            ? Visibility.Visible
            : Visibility.Collapsed;
        MinHeight = CompletedCardMinimumHeight;
        RefreshPlacement();
        FormulaOnly.Content="发送原图并转 LaTeX";
        FormulaOnly.Visibility=_latexPng!=null && SourceText.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshPlacement();
        // 纯公式卡也是完成态，同样该套用记忆尺寸并放开缩放。1.3.6 漏了这一步，
        // 而默认开启「发送截图给视觉模型」之后，这条路径正是公式裁选的常见落点。
        EnableResizingAfterLayout();
    }

    public void ShowLatexLoading(string model = "")
    {
        if (FormulaOnly.IsVisible)
        {
            SetTextContent("本次使用框选原图生成 LaTeX。请核对上下标、分式和符号。");
            FormulaOnly.Content="重新发送原图";
            SettingsButton.Visibility=Visibility.Collapsed;
        }
        if (LatexShelf.Visibility != Visibility.Visible &&
            SizeToContent == SizeToContent.Manual)
        {
            Height = Math.Min(MaxHeight, Height + 220);
        }
        _latexText = string.Empty;
        LatexStatusText.Text = "正在转换…";
        LatexModelText.Text = string.IsNullOrWhiteSpace(model)
            ? "请对照论文核对公式" : $"模型：{model} · 请对照论文核对公式";
        LatexText.Text = "正在把公式转换为 LaTeX…";
        LatexCopyButton.Visibility = Visibility.Collapsed;
        LatexCancelButton.Visibility = Visibility.Visible;
        LatexShelf.Visibility = Visibility.Visible;
        LatexButton.IsEnabled = false;
        UpdateReadingTools();
        FormulaImageButton.IsEnabled = false;
        SetStatus("正在转换", CardStatusKind.Loading);
        RefreshPlacement();
    }

    public void ShowLatex(string latex)
    {
        _latexText = latex;
        LatexText.Text = latex;
        LatexStatusText.Text = "公式排版";
        LatexCopyButton.Visibility = Visibility.Visible;
        LatexCancelButton.Visibility = Visibility.Collapsed;
        NoteCopyButton.Visibility = Visibility.Visible;
        LatexShelf.Visibility = Visibility.Visible;
        ReadingToolbar.Visibility = Visibility.Visible;
        UpdateReadingTools();
        LatexButton.IsEnabled = true;
        var needsReview = MathOutputQuality.HasReviewMarker(latex) ||
            MathOutputQuality.HasMalformedMath(latex) ||
            MathOutputQuality.HasUnformattedMath(latex) || LatexText.FallbackFormulaCount > 0;
        SetStatus(needsReview ? "已转换 · 公式待核对" : "已转换为 LaTeX",
            needsReview ? CardStatusKind.Error : CardStatusKind.Success);
        FormulaImageButton.IsEnabled = true;
        if (needsReview)
        {
            _mathNeedsReview = true;
            FormulaImageButton.Visibility = Visibility.Visible;
        }
        RefreshPlacement();
    }

    public void ShowImageCorrection(string text)
    {
        _latexText = string.Empty;
        _isTranslationIncomplete = false;
        CopyLabel.Text = "复制译文";
        LatexShelf.Visibility = Visibility.Collapsed;
        LatexCancelButton.Visibility = Visibility.Collapsed;
        LatexButton.IsEnabled = true;
        FormulaImageButton.IsEnabled = true;
        ShowParagraph(text);
        if (!_mathNeedsReview) SetStatus("已按原图校对", CardStatusKind.Success);
    }

    public void ShowLatexFailure(string message, bool configure = false)
    {
        if (configure && FormulaOnly.IsVisible)
        {
            SettingsButton.Visibility=Visibility.Visible;
            FormulaOnly.Content="发送原图并转 LaTeX";
        }
        FormulaImageButton.IsEnabled = true;
        LatexStatusText.Text = "转换未完成";
        LatexText.Text = message;
        UpdateReadingTools();
        LatexCopyButton.Visibility = Visibility.Collapsed;
        LatexCancelButton.Visibility = Visibility.Collapsed;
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
        FormulaOnly.Visibility=Visibility.Collapsed;
        LatexStatusText.Text = "公式排版";
        LatexText.Text = string.Empty;
        LatexShelf.Visibility = Visibility.Collapsed;
        LatexCopyButton.Visibility = Visibility.Collapsed;
        LatexCancelButton.Visibility = Visibility.Collapsed;
        LatexButton.Visibility = Visibility.Collapsed;
        LatexButton.IsEnabled = true;
    }

    private void LatexCancelButton_OnClick(object sender, RoutedEventArgs e) =>
        LatexCancelRequested?.Invoke(this, EventArgs.Empty);

    private void LatexButton_OnClick(object sender, RoutedEventArgs e) =>
        LatexRequested?.Invoke(
            this,
            new LatexRequestedEventArgs(_latexSourceText, _latexPng));

    private void FormulaImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_latexPng is not null)
            LatexRequested?.Invoke(this, new LatexRequestedEventArgs(
                _latexSourceText, _latexPng, replaceTranslation: true));
        else FormulaImageRequested?.Invoke(this, EventArgs.Empty);
    }

    private void LatexCopyButton_OnClick(object sender, RoutedEventArgs e)
    {
        CopyContent(_latexText, "已复制 LaTeX");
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
        NoteCopyButton.Visibility = Visibility.Visible;
        PinButton.Visibility = Visibility.Visible;
        VocabularyShelf.Visibility = Visibility.Visible;
        _isCompletedState = true;
        RefreshQuickActions();
        LatexButton.Visibility = HasLatexSource
            ? Visibility.Visible
            : Visibility.Collapsed;
        MinHeight = CompletedCardMinimumHeight;
    }

    private void ResetAutomaticSize()
    {
        ResetQuickActions();
        ResetReadingState();
        RetryButton.Content="重新尝试";
        MoreActions.Visibility=Visibility.Visible;
        _sizeModeVersion++;
        _vocabularyCandidate = null;
        _isCompletedState = false;
        _isTranslationIncomplete = false;
        _mathNeedsReview = false;
        FormulaImageButton.IsEnabled = true;
        _copyText = string.Empty;
        SetSource(string.Empty, false);
        NoteCopyButton.Visibility = Visibility.Collapsed;
        TranslationNoticeText.Visibility = Visibility.Collapsed;
        FormulaImageButton.Visibility = Visibility.Collapsed;
        CopyLabel.Text = "复制译文";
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
                if (IsClosed || sizeModeVersion != _sizeModeVersion ||
                    !_isCompletedState || _compactReadingBounds is not null)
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
                "ReaderSubtle"),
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
                if (!IsClosed && IsVisible && !_isUserPositioned)
                {
                    WindowPlacementService.PlaceAndShow(
                        this,
                        _anchor, avoidSelection: SelectionBounds, avoidPointer: true);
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
        if (!_isCompletedState || _compactReadingBounds is not null ||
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
            new CardResizedEventArgs(new ScreenSize(Width, Math.Max(CompletedCardMinimumHeight, height - _moreHeight))));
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
        CopyContent(_copyText, "已复制译文");
    }

    private void OpenReading_Click(object sender, RoutedEventArgs e)
    {
        var title = SourceIsOcr ? "截图摘录（OCR 原文需核对）" : "划词摘录";
        var result = string.IsNullOrWhiteSpace(_copyText) ? _latexText : _copyText;
        if (string.IsNullOrWhiteSpace(result)) return;
        var snapshot = Core.Reading.ReadingSnapshot.FromText(
            string.IsNullOrWhiteSpace(SourceText) ? "原图未附带文字，请核对公式。" : SourceText, title, result, Direction);
        var warnings = new List<string>();
        if (SourceIsOcr) warnings.Add("原文来自 OCR，请结合原图核对。");
        if (_isTranslationIncomplete) warnings.Add("译文未完整生成。");
        if (_mathNeedsReview) warnings.Add("公式待核对。");
        if (!string.IsNullOrWhiteSpace(_latexText) && result != _latexText)
            warnings.Add("公式与排版（模型转换，需核对）\n" + _latexText);
        if (warnings.Count > 0)
        {
            snapshot = snapshot with
            {
                Notes = [new Core.Reading.ReadingNote(snapshot.Layout.Blocks[0].Id,
                    "疑问", string.Join("\n", warnings))],
                Layout = snapshot.Layout with { Warnings = ["请核对本段来源与公式，说明已附到笔记。"] }
            };
        }
        ReadingRequested?.Invoke(snapshot);
    }

    private void NoteCopyButton_OnClick(object sender, RoutedEventArgs e) =>
        CopyContent(ResearchNoteFormatter.Format(
            SourceText, _copyText, _latexText, SourceIsOcr,
            _isTranslationIncomplete, _mathNeedsReview), "已复制 Markdown 笔记");

    private async void CopyContent(string text, string message)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var version = _sizeModeVersion;
        var source = SourceText;
        var preview = _copyText;
        bool Current() => IsVisible && !IsClosed && _sizeModeVersion == version &&
            SourceText == source && preview == _copyText;
        var result = await PlainTextCopy.WriteAsync(text, Current, _copyToClipboard);
        if (result == ClipboardWriteResult.Superseded || !Current()) return;
        if (result == ClipboardWriteResult.Written) ShowCopyFeedback(message);
        else ShowCopyFeedback(PlainTextCopy.Message(result), failed: true);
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
        RoutedEventArgs e)
    {
        if (MoreBar.Visibility == Visibility.Visible) MoreActions_Click(sender, e);
        SetVocabularyPanelExpanded(!_isVocabularyPanelExpanded, adjustHeight: true);
    }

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
