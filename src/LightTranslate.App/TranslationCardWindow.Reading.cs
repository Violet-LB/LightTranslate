using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LightTranslate.Core.Geometry;
using Button = System.Windows.Controls.Button;

namespace LightTranslate.App;

public partial class TranslationCardWindow
{
    private readonly DispatcherTimer _copyFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private int _readingZoomStep;
    private int _formulaIndex = -1;
    private Rect? _compactReadingBounds;
    private bool _followStream = true;
    private int _readingRevision;

    private void InitializeReadingControls()
    {
        ResultText.FormulaCopyRequested += text => CopyContent(text, "已复制这条公式");
        ResultText.SelectionCopyRequested += text => CopyContent(text, "已复制选文与公式");
        LatexText.SelectionCopyRequested += text => CopyContent(text, "已复制选文与公式");
        LatexText.FormulaCopyRequested += text => CopyContent(text, "已复制这条公式");
        _copyFeedbackTimer.Tick += (_, _) => ClearCopyFeedback();
    }

    private void UpdateReadingTools()
    {
        ReadingScaleButton.Content = $"{100 + _readingZoomStep * 10}%";
        SmallerTextButton.IsEnabled = _readingZoomStep > -1;
        LargerTextButton.IsEnabled = _readingZoomStep < 4;
        var count = ReadingFormulaCount;
        if (_formulaIndex >= count) _formulaIndex = -1;
        NextFormulaButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextFormulaButton.Content = _formulaIndex < 0 ? $"公式 · {count}" : $"公式 {_formulaIndex + 1}/{count}";
    }

    private int MainFormulaCount => ResultText.Visibility == Visibility.Visible ? ResultText.RenderedFormulaCount : 0;
    private int ReadingFormulaCount => MainFormulaCount +
        (LatexShelf.Visibility == Visibility.Visible ? LatexText.RenderedFormulaCount : 0);

    private void ReadingSizeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var direction = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture);
        var ratio = ResultScrollViewer.ScrollableHeight > 0
            ? ResultScrollViewer.VerticalOffset / ResultScrollViewer.ScrollableHeight : 0;
        _readingZoomStep = direction == 0 ? 0 : Math.Clamp(_readingZoomStep + direction, -1, 4);
        ResultText.ReadingScale = LatexText.ReadingScale = 1 + _readingZoomStep * 0.1;
        UpdateReadingTools();
        var revision = ++_readingRevision;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsClosed && revision == _readingRevision)
                ResultScrollViewer.ScrollToVerticalOffset(ratio * ResultScrollViewer.ScrollableHeight);
        }, DispatcherPriority.ContextIdle);
    }

    private void NextFormulaButton_OnClick(object sender, RoutedEventArgs e)
    {
        var count = ReadingFormulaCount;
        if (count == 0) return;
        _formulaIndex = (_formulaIndex + 1) % count;
        if (_formulaIndex < MainFormulaCount) ResultText.ScrollToFormula(_formulaIndex, ResultScrollViewer);
        else LatexText.ScrollToFormula(_formulaIndex - MainFormulaCount, LatexScrollViewer);
        UpdateReadingTools();
    }

    private void ComfortableReadingButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isUserPositioned = true;
        if (_compactReadingBounds is { } bounds)
        {
            Width = bounds.Width;
            Height = bounds.Height;
            Left = bounds.Left;
            Top = bounds.Top;
            _compactReadingBounds = null;
            ComfortableReadingButton.Content = "舒展 ↗";
        }
        else
        {
            SetVocabularyPanelExpanded(false, adjustHeight: true);
            UpdateLayout();
            _compactReadingBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
            var origin = PointToScreen(new System.Windows.Point(ActualWidth / 2, ActualHeight / 2));
            var work = WindowPlacementService.ResolveWorkAreaSizeInDips(new ScreenPoint(origin.X, origin.Y));
            var size = CardSizePolicy.Resolve(new RememberedCardSize(true,
                    new ScreenSize(Math.Max(640, ActualWidth), Math.Max(680, ActualHeight))),
                new CardSizeBounds(MinWidth, MaxWidth, MinHeight, MaxHeight), work)!.Value;
            SizeToContent = SizeToContent.Manual;
            Width = size.Width;
            Height = size.Height;
            ResultRow.Height = new GridLength(1, GridUnitType.Star);
            ResultScrollViewer.MaxHeight = double.PositiveInfinity;
            ComfortableReadingButton.Content = "还原 ↙";
        }
        WindowPlacementService.ClampCurrentWindowToWorkArea(this);
    }

    private void ResultScrollViewer_OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 只把实际滚动视为用户选择；流式内容增长本身不改变跟随状态。
        if (e.OriginalSource == ResultScrollViewer && e.ExtentHeightChange == 0 && e.VerticalChange != 0)
            _followStream = ResultScrollViewer.ScrollableHeight - ResultScrollViewer.VerticalOffset < 12;
    }

    private void FollowStreamingText()
    {
        var revision = ++_readingRevision;
        if (!_followStream) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsClosed && revision == _readingRevision && _followStream) ResultScrollViewer.ScrollToEnd();
        }, DispatcherPriority.ContextIdle);
    }

    private void ShowCopyFeedback(string message, bool failed = false)
    {
        _copyFeedbackTimer.Stop();
        CopyFeedbackText.Text = message;
        CopyFeedbackText.SetResourceReference(TextBlock.ForegroundProperty, failed ? "DangerBrush" : "AccentTextBrush");
        CopyFeedbackText.Visibility = Visibility.Visible;
        InteractionHintText.Visibility = Visibility.Hidden;
        _copyFeedbackTimer.Start();
    }

    private void ClearCopyFeedback()
    {
        _copyFeedbackTimer.Stop();
        CopyFeedbackText.Visibility = Visibility.Collapsed;
        CopyFeedbackText.Text = string.Empty;
        InteractionHintText.Visibility = Visibility.Visible;
    }

    private void ResetReadingState()
    {
        _readingRevision++;
        _formulaIndex = -1;
        _followStream = true;
        _compactReadingBounds = null;
        ReadingToolbar.Visibility = Visibility.Collapsed;
        CheckValues.Visibility = Visibility.Collapsed;
        ComfortableReadingButton.Content = "舒展 ↗";
        ResultScrollViewer.ScrollToTop();
        ClearCopyFeedback();
    }
}
