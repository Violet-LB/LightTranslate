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
    private bool _isUserPositioned;
    private int _sizeModeVersion;
    private VocabularyEntryDraft? _vocabularyCandidate;
    private bool _isVocabularyPanelExpanded;
    private double _collapsedCardHeight;

    public TranslationCardWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
            WindowPlacementService.MakeNonActivating(this);
    }

    public event EventHandler? CloseRequested;

    public event EventHandler? CancelRequested;

    public event EventHandler? RetryRequested;

    public event EventHandler<VocabularyAddRequestedEventArgs>?
        VocabularyAddRequested;

    public event EventHandler? VocabularyBookRequested;

    public void ShowLoadingNear(
        ScreenPoint anchor,
        TranslationMode mode)
    {
        _anchor = anchor;
        _isUserPositioned = false;
        ResetAutomaticSize();
        HeaderText.Text = mode == TranslationMode.Word
            ? "单词释义"
            : "段落翻译";
        SetStatus("正在翻译", CardStatusKind.Loading);
        SetTextContent("正在连接翻译服务…");
        _copyText = string.Empty;
        CancelButton.Visibility = Visibility.Visible;
        RetryButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        WindowPlacementService.PlaceAndShow(this, anchor);
    }

    public void ShowOcrLoadingNear(ScreenPoint anchor)
    {
        _anchor = anchor;
        _isUserPositioned = false;
        ResetAutomaticSize();
        HeaderText.Text = "OCR 框选";
        SetStatus("正在本地识别", CardStatusKind.Loading);
        SetTextContent("截图只在本机内存中处理，不会上传。");
        _copyText = string.Empty;
        CancelButton.Visibility = Visibility.Visible;
        RetryButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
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

    public void ShowError(string message, bool canRetry)
    {
        HeaderText.Text = "翻译未完成";
        SetStatus("需要处理", CardStatusKind.Error);
        SetTextContent(message);
        _copyText = string.Empty;
        CancelButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = canRetry
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshPlacement();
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
        RetryButton.Visibility = Visibility.Collapsed;
        AddVocabularyButton.Visibility =
            vocabularyCandidate is null
                ? Visibility.Collapsed
                : Visibility.Visible;
        SetVocabularySavedState(isAlreadySaved);
        CopyButton.Visibility = Visibility.Visible;
        VocabularyShelf.Visibility = Visibility.Visible;
        MinHeight = CompletedCardMinimumHeight;
    }

    private void ResetAutomaticSize()
    {
        _sizeModeVersion++;
        _vocabularyCandidate = null;
        SetVocabularyPanelExpanded(
            isExpanded: false,
            adjustHeight: false);
        ResultRow.Height = GridLength.Auto;
        VocabularyRow.Height = GridLength.Auto;
        VocabularyShelf.Visibility = Visibility.Collapsed;
        AddVocabularyButton.Visibility = Visibility.Collapsed;
        ResizeLayer.Visibility = Visibility.Collapsed;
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
                if (sizeModeVersion != _sizeModeVersion ||
                    CopyButton.Visibility != Visibility.Visible)
                {
                    return;
                }

                var completedWidth = Math.Clamp(
                    ActualWidth,
                    MinWidth,
                    MaxWidth);
                var completedHeight = Math.Clamp(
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
                InteractionHintText.Text = _isVocabularyPanelExpanded
                    ? "拖动移动 · 分隔条/边缘调大小"
                    : "拖动移动 · 边缘调大小";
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

        InteractionHintText.Text = isExpanded
            ? "拖动移动 · 分隔条/边缘调大小"
            : "拖动移动 · 边缘调大小";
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
