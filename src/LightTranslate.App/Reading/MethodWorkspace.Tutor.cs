using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.App;

public partial class MethodWorkspace
{
    private CancellationTokenSource? _request;
    private TranslationServiceOptions? _previewOptions;
    private MethodLesson? _waitingLesson;

    private void Question_Changed(object sender, TextChangedEventArgs e)
    {
        if (Prompt != null) Prompt.Visibility = Show(FocusQuestion.Text.Length == 0);
        if (Generate != null && _request == null && _waitingLesson == null) Generate.Content = string.IsNullOrWhiteSpace(FocusQuestion.Text) ? "中文讲解" : "讲解问题";
    }

    private void AskNode_Click(object sender, RoutedEventArgs e)
    {
        if (_node == null || !OnlineEnabled || _request != null) return;
        FocusQuestion.Text = $"图中“{_node.Text}”接收什么、改变了什么、把结果交给谁？为什么需要它？";
        FocusQuestion.Focus();
        FocusQuestion.SelectAll();
    }

    private bool CanAttach => _original != null && _services is { LocalOnly: false } services &&
        services.Assistant.Tutor.CanUseImage && services.Settings().LatexSendScreenshot;

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_request != null) { CancelModel(); return; }
        if (_waitingLesson != null)
        {
            ApplyReply(_waitingLesson);
            ResetSend();
            return;
        }
        if (!Ready || !OnlineEnabled || Guide == null || _services == null || Ink.IsOpen) return;
        IncludeImage.IsChecked = false;
        IncludeImage.Visibility = Show(_original != null);
        IncludeImage.IsEnabled = CanAttach;
        IncludeImage.ToolTip = CanAttach ? "使用设置中处理公式图片的模型。图片只随本次请求发送。" :
            "需允许发送截图，并选择支持读图的模型。也可以只用原文。";
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(FocusQuestion.Text)) lines.Add("追问\n" + FocusQuestion.Text.Trim());
        if (Guide.Labels.Count > 0) lines.Add("图中文字\n" + string.Join("  ·  ", Guide.Labels.Select(l => l.Text)));
        lines.AddRange(Guide.Sources.Select(s => $"[{s.Id}] {s.Reference}　{s.Kind}\n{s.Source}"));
        PayloadPreview.Text = string.Join("\n\n", lines);
        ScopeScroll.ScrollToTop();
        ConfirmPanel.Visibility = Visibility.Visible;
        Figures.IsEnabled = Gather.IsEnabled = Export.IsEnabled = false;
        UpdateScope();
        Send.Focus();
    }

    private void ImageOption_Click(object sender, RoutedEventArgs e) => UpdateScope();

    private void UpdateScope()
    {
        if (_services == null || Guide == null || !OnlineEnabled) return;
        var photo = CanAttach && IncludeImage.IsChecked == true;
        _previewOptions = _services.Assistant.Tutor.Options(photo);
        var host = Uri.TryCreate(_previewOptions.BaseUrl, UriKind.Absolute, out var endpoint) ? endpoint.Host : "";
        Recipient.Text = $"发送给 {_previewOptions.Model}　{host}";
        var configured = !string.IsNullOrWhiteSpace(_previewOptions.ApiKey);
        var valid = photo || Guide.Sources.Count > 0 || Guide.Labels.Count > 0;
        var sensitive = Guide.Sources.Any(s => QuickSelection.IsSensitive(s.Source)) ||
            Guide.Labels.Any(l => QuickSelection.IsSensitive(l.Text)) || QuickSelection.IsSensitive(FocusQuestion.Text);
        ScopeNote.Text = sensitive ? "材料可能包含凭据，已阻止发送。请核对原文与追问。" :
            !valid ? "未识别到可用原文。可选择附上图片，或返回手写笔记。" :
            !configured ? "请先在设置中配置这个模型的密钥。本机导读与笔记仍可用。" :
            $"将发送下列 {Guide.Sources.Count} 段原文、{Guide.Labels.Count} 处图中文字和本次追问。" +
            (photo ? "另附完整原图，请确认画面没有隐私信息。" : "不发送图片。") + "不包含个人笔记。服务可能计费。";
        Send.IsEnabled = configured && valid && !sensitive;
        Send.Content = photo ? "发送原文和图片" : "仅发送文字";
    }

    private void HideConfirmation()
    {
        _previewOptions = null;
        PayloadPreview.Text = "";
        ConfirmPanel.Visibility = Visibility.Collapsed;
        IncludeImage.IsChecked = false;
        Figures.IsEnabled = true;
        Gather.IsEnabled = Export.IsEnabled = Ready;
    }

    private void CancelSend_Click(object sender, RoutedEventArgs e)
    {
        HideConfirmation();
        FocusQuestion.Focus();
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_services == null || !Ready || !OnlineEnabled || Guide is not { } guide ||
            !ConfirmPanel.IsVisible || !Send.IsEnabled || _request != null || _previewOptions is not { } options) return;
        var photo = IncludeImage.IsChecked == true;
        var current = _services.Assistant.Tutor.Options(photo);
        if (photo && !CanAttach || options.Model != current.Model || options.BaseUrl != current.BaseUrl ||
            options.ApiKey != current.ApiKey)
        {
            IncludeImage.IsChecked = false;
            IncludeImage.IsEnabled = CanAttach;
            UpdateScope();
            ScopeNote.Text = "模型配置已变化，请重新核对本次发送范围。 " + ScopeNote.Text;
            return;
        }
        var question = FocusQuestion.Text.Trim();
        HideConfirmation();
        using var request = _request = new CancellationTokenSource();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Progress()
        {
            if (_request == request)
                ServiceStatus.Text = $"正在生成讲解 · {clock.Elapsed.TotalSeconds:0} 秒　仍可读图和做笔记。";
        }
        ticker.Tick += (_, _) => Progress();
        Generate.Content = "停止";
        FocusQuestion.IsEnabled = false;
        ticker.Start();
        Progress();
        try
        {
            var reply = await _services.Assistant.Tutor.ExplainAsync(guide, question, options,
                photo ? _original : null, request.Token);
            if (_request != request || !IsOpen || Guide != guide || request.IsCancellationRequested) return;
            _lessons[GroupKey] = reply;
            if (Ink.IsOpen || Memo.IsKeyboardFocusWithin || Attempt.IsKeyboardFocusWithin || Testing)
            {
                _waitingLesson = reply;
                ServiceStatus.Text = "新讲解已就绪。写完后点“查看讲解”切换。";
                return;
            }
            ApplyReply(reply);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_request == request)
            {
                ServiceStatus.Text = error switch
                {
                    TranslationException failure => failure.UserMessage,
                    InvalidDataException or InvalidOperationException or TimeoutException => error.Message,
                    _ => "讲解暂未完成。原有导读与笔记已保留，可重试。"
                };
            }
        }
        finally
        {
            ticker.Stop();
            if (_request == request)
            {
                _request = null;
                ResetSend();
            }
        }
    }

    private void ApplyReply(MethodLesson reply)
    {
        _waitingLesson = null;
        _voice.Stop();
        Lesson = reply;
        Practice.IsChecked = false;
        FocusQuestion.Clear();
        ChangeLesson();
        ServiceStatus.Text = $"模型生成 · {reply.Steps.Count(s => s.Source != null)}/{reply.Steps.Count} 步原句匹配，仍需核对解释。";
    }

    private void ResetSend()
    {
        Generate.Content = _waitingLesson != null ? "查看讲解" :
            string.IsNullOrWhiteSpace(FocusQuestion.Text) ? "中文讲解" : "讲解问题";
        FocusQuestion.IsEnabled = true;
    }

    private void CancelModel()
    {
        _waitingLesson = null;
        var request = _request;
        _request = null;
        ResetSend();
        if (request == null) return;
        request.Cancel();
        ServiceStatus.Text = "已停止，原有讲解与笔记仍可用。";
    }
}
