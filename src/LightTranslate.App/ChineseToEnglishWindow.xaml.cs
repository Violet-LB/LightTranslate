using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.App;

public partial class ChineseToEnglishWindow : Window
{
    private readonly ITranslationService _service;
    private readonly Func<TranslationServiceOptions> _options;
    private readonly Func<TranslationServiceOptions> _reviewOptions;
    private readonly Action _showSettings;
    private readonly Action<string>? _copy;
    private CancellationTokenSource? _cancellation;
    private long _requestVersion;
    private bool _allowClose;
    private bool _complete;
    private string? _previous;

    public ChineseToEnglishWindow(
        ITranslationService service,
        Func<TranslationServiceOptions> options,
        Action showSettings,
        Action<string>? copyToClipboard = null,
        Func<TranslationServiceOptions>? reviewOptions = null)
    {
        _service = service;
        _options = options;
        _reviewOptions = reviewOptions ?? options;
        _showSettings = showSettings;
        _copy = copyToClipboard;
        InitializeComponent();
        if (SystemParameters.WorkArea is { Width: > 0, Height: > 0 } area)
        {
            Width = Math.Clamp(area.Width - 30, MinWidth, Width);
            Height = Math.Clamp(area.Height - 30, MinHeight, Height);
        }
        ReviewButton.ToolTipOpening += (_, _) =>
            ReviewButton.ToolTip = $"使用 {_reviewOptions().Model} 核对本段原译文与命中术语，额外请求一次。";
        UpdateControls();
    }

    private void ArrangeWritingDesk(object sender, SizeChangedEventArgs args)
    {
        if (Desk is null) return;
        var split = ActualWidth >= 832;
        ResultColumn.Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Separation.Width = new GridLength(split ? 19 : 0);
        OutputRow.MinHeight = split ? 0 : 100;
        OutputRow.Height = split ? new GridLength(0) : new GridLength(3, GridUnitType.Star);
        foreach (var part in new FrameworkElement[] { ResultHeading, ResultPaper, StatusText })
            System.Windows.Controls.Grid.SetColumn(part, split ? 2 : 0);
        System.Windows.Controls.Grid.SetRow(ResultHeading, split ? 1 : 4);
        System.Windows.Controls.Grid.SetRow(ResultPaper, split ? 2 : 5);
        System.Windows.Controls.Grid.SetRow(StatusText, split ? 3 : 6);
        ResultHeading.Margin = new Thickness(0, split ? 14 : 0, 0, 8);
        WritingTools.Margin = new Thickness(0, 12, 0, split ? 0 : 12);
        StatusText.VerticalAlignment = split ? VerticalAlignment.Center : VerticalAlignment.Top;
    }

    internal void ShowForInput()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        SourceBox.Focus();
    }

    internal void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        CancelTranslation();
        if (!_allowClose)
        {
            // 快捷键重复唤起时保留草稿；退出应用才销毁，不写翻译历史。
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    private void SourceBox_OnTextChanged(
        object sender,
        System.Windows.Controls.TextChangedEventArgs e)
    {
        if (StatusText is null) return;
        CancelTranslation();
        ResetReview();
        SetResult(string.Empty);
        SetStatus("输入已更新，按 Ctrl+Enter 翻译。");
        UpdateControls();
    }

    private async void TranslateButton_OnClick(object sender, RoutedEventArgs e) =>
        await TranslateAsync();

    internal async Task TranslateAsync()
    {
        var source = SourceBox.Text.Trim();
        if (source.Length == 0 ||
            source.Length > SelectionTextPolicy.MaximumTranslationLength)
        {
            SetStatus(source.Length == 0 ? "请先输入中文。" : "文字过长，请分成不超过 8,000 字符的段落。", true);
            return;
        }
        if (_cancellation is not null) return;
        if (Core.Selection.QuickSelection.IsSensitive(source))
        {
            SetStatus("文字可能含有凭据，未发送。请移除后再译。",true);
            return;
        }

        ResetReview();
        var version = ++_requestVersion;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetResult(string.Empty);
        ResultScroll.ScrollToTop();
        SetStatus("正在翻译成英文…");
        UpdateControls();
        bool IsCurrent() => version == _requestVersion && !cancellation.IsCancellationRequested;
        var progress = new CoalescingTranslationProgress(Dispatcher, text =>
        {
            if (IsCurrent() && ReferenceEquals(_cancellation, cancellation))
            {
                SetResult(text);
            }
        });
        try
        {
            var result = await _service.TranslateAsync(
                source,
                TranslationMode.Paragraph,
                _options() with { Direction = TranslationDirection.ChineseToEnglish },
                progress,
                cancellation.Token);
            if (!IsCurrent()) return;
            SetResult(result.Text);
            _complete = true;
            var review = Core.Reading.TranslationReview.Compare(source, result.Text, []);
            var notices = new List<string>(FidelityCheck.Inspect(source, result.Text, TranslationDirection.ChineseToEnglish));
            if (result.MathNeedsReview) notices.Add("部分公式需核对");
            if (review.OnlyInSource.Count > 0) notices.Add("仅中文出现 " +
                string.Join("、", review.OnlyInSource.Take(5)));
            if (review.OnlyInTranslation.Count > 0) notices.Add("仅英文出现 " +
                string.Join("、", review.OnlyInTranslation.Take(5)));
            SetStatus(notices.Count == 0 ? "翻译完成" :
                "翻译完成 · 请核对　" + string.Join("，", notices), notices.Count > 0);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 停止、修改输入或收起窗口时已经更新界面。
        }
        catch (TranslationException exception)
        {
            if (!IsCurrent()) return;
            if (!string.IsNullOrWhiteSpace(exception.PartialText))
            {
                SetResult(exception.PartialText);
            }
            SetStatus(exception.UserMessage +
                (string.IsNullOrEmpty(ResultText.Text) ? "" : " 已保留部分译文，可复制或重试。"), true);
        }
        catch (Exception)
        {
            if (IsCurrent()) SetStatus("翻译未完成，请检查翻译设置后重试。", true);
        }
        finally
        {
            if (ReferenceEquals(_cancellation, cancellation))
            {
                _cancellation = null;
                UpdateControls();
            }
        }
    }

    private void CancelTranslation()
    {
        ++_requestVersion;
        var pending = _cancellation;
        _cancellation = null;
        pending?.Cancel();
        if (pending is not null)
        {
            SetStatus(string.IsNullOrEmpty(ResultText.Text)
                ? "翻译已停止，可重新翻译。"
                : "翻译已停止，当前显示的是部分译文。", true);
            UpdateControls();
        }
    }

    private void SetResult(string text)
    {
        ResultText.Text = text;
        EmptyResultText.Visibility = string.IsNullOrEmpty(text)
            ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.Content = "复制英文";
        CopyButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
    }

    private void SetStatus(string text, bool warning = false)
    {
        StatusText.Text = text;
        StatusText.ToolTip = text;
        StatusText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            warning ? "DangerBrush" : "MutedTextBrush");
    }

    private void UpdateControls()
    {
        var length = SourceBox.Text.Trim().Length;
        SourceHint.Visibility = SourceBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = $"{length:N0} / 8,000";
        TranslateButton.IsEnabled = _cancellation is null &&
            length is > 0 and <= SelectionTextPolicy.MaximumTranslationLength;
        CancelButton.Visibility = _cancellation is null
            ? Visibility.Collapsed : Visibility.Visible;
        ReviewButton.IsEnabled = _complete && _cancellation is null;
        if (length > SelectionTextPolicy.MaximumTranslationLength)
        {
            SetStatus("文字过长，请分成不超过 8,000 字符的段落。", true);
        }
    }

    private void ResetReview()
    {
        _complete = false;
        _previous = null;
        ReviewPanel.Visibility = Visibility.Collapsed;
        ReviewButton.Content = "专业精校";
        Suggestion.Text = "";
    }

    private async void Review_Click(object sender, RoutedEventArgs e)
    {
        if (!_complete || _cancellation is not null) return;
        if (_previous is { } prior)
        {
            SetResult(prior);
            _previous = null;
            ReviewButton.Content = "专业精校";
            SetStatus("已恢复初译。");
            return;
        }
        var version = ++_requestVersion;
        using var pending = _cancellation = new CancellationTokenSource();
        ReviewPanel.Visibility = Visibility.Collapsed;
        SetStatus("正在核对英文译文，初译保留在下方。");
        UpdateControls();
        try
        {
            var options = _reviewOptions() with { Direction = TranslationDirection.ChineseToEnglish };
            var candidate = await new TranslationRevisionService(_service).ReviewAsync(
                SourceBox.Text.Trim(), ResultText.Text, options, options.PreferredTerms, pending.Token);
            if (_requestVersion != version) return;
            if (candidate.Text == ResultText.Text) { SetStatus("模型没有提出修改。"); return; }
            ReviewLabel.Text = candidate.CanApply ? "精校建议" : candidate.Warning;
            Suggestion.Text = candidate.Text;
            UseSuggestion.Visibility = candidate.CanApply ? Visibility.Visible : Visibility.Collapsed;
            ReviewPanel.Visibility = Visibility.Visible;
            ResultScroll.ScrollToTop();
            SetStatus("复制英文仍使用初译，采纳后才会替换。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_requestVersion == version) SetStatus("精校未完成，已保留初译。", true);
        }
        finally
        {
            if (ReferenceEquals(_cancellation, pending)) { _cancellation = null; UpdateControls(); }
        }
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (UseSuggestion.Visibility != Visibility.Visible || Suggestion.Text.Length == 0) return;
        _previous = ResultText.Text;
        SetResult(Suggestion.Text);
        ReviewButton.Content = "撤销精校";
        ReviewPanel.Visibility = Visibility.Collapsed;
        SetStatus("已采用精校译文。");
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        ReviewPanel.Visibility = Visibility.Collapsed;
        SetStatus("已保留初译。");
    }

    private async void CopyButton_OnClick(object sender, RoutedEventArgs e)
    {
        var text = ResultText.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        var version = _requestVersion;
        bool Current() => IsVisible && version == _requestVersion && ResultText.Text == text;
        var result = await PlainTextCopy.WriteAsync(text, Current, _copy);
        if (result == ClipboardWriteResult.Superseded || !Current()) return;
        if (result == ClipboardWriteResult.Written) CopyButton.Content = "已复制";
        else SetStatus(PlainTextCopy.Message(result), true);
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e) =>
        CancelTranslation();

    private void SettingsButton_OnClick(object sender, RoutedEventArgs e) =>
        _showSettings();

    private async void Window_OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await TranslateAsync();
        }
    }
}
