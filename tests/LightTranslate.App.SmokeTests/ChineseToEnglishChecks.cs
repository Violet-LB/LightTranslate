using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;

internal static class ChineseToEnglishChecks
{
    internal static void Run(
        Action<bool, string> check,
        Action pump,
        Action<bool> theme,
        Action<FrameworkElement, string> capture)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var service = new ControlledService();
        var options = new TranslationServiceOptions { Model = "first-model" };
        string? copied = null;
        var settingsOpened = false;
        var window = new ChineseToEnglishWindow(
            service, () => options, () => settingsOpened = true, value => copied = value);
        T Find<T>(string name) where T : class => (T)window.FindName(name);
        void Click(string name) =>
            Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Await(Task task)
        {
            var timer = Stopwatch.StartNew();
            while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(3))
            {
                pump();
                Thread.Sleep(5);
            }
            check(task.IsCompleted, "中译英请求在预期时间结束");
            task.GetAwaiter().GetResult();
            pump();
        }
        void FlushProgress()
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromMilliseconds(150))
            {
                pump();
                Thread.Sleep(5);
            }
        }
        try
        {
            window.ShowForInput();
            pump();
            var source = Find<TextBox>("SourceBox");
            var output = Find<MathTextView>("ResultText");
            check(source.IsKeyboardFocused, "中译英呼出后聚焦输入框");
            check(!Find<Button>("TranslateButton").IsEnabled, "空输入不能翻译");
            Await(window.TranslateAsync());
            check(service.Calls == 0, "空输入不发送请求");
            source.Text = new string('中', 8001);
            Await(window.TranslateAsync());
            check(service.Calls == 0 && source.Text.Length == 8001, "长文本完整保留并阻止超限请求");

            source.Text = @"我们计算激活差异 $\delta_j$。这并不意味着因果关系。";
            var request = window.TranslateAsync();
            check(service.Calls == 1 && service.Source == source.Text, "纯中文与公式输入可直接翻译");
            check(service.Options!.Direction == TranslationDirection.ChineseToEnglish &&
                service.Mode == TranslationMode.Paragraph, "输入窗固定中译英方向且使用段落模式");
            check(service.Options.Model == "first-model", "沿用当前翻译模型");
            Await(window.TranslateAsync());
            check(service.Calls == 1, "翻译期间防止重复提交");
            service.Progress!.Report("We compute");
            FlushProgress();
            check(output.Text == "We compute", "中译英流式进度可见");
            const string translated = @"We compute the activation difference $\delta_j$.

This does not imply causation.";
            service.Completion.SetResult(TranslationResult.Paragraph(translated));
            Await(request);
            service.Progress.Report("迟到进度");
            FlushProgress();
            check(output.Text == translated && output.RenderedFormulaCount == 1,
                "英文译文渲染公式且迟到进度不覆盖完成态");
            Click("CopyButton");
            check(copied == translated, "复制英文保留原始 LaTeX");
            Click("SettingsButton");
            check(settingsOpened, "输入窗可打开翻译设置");
            window.Close();
            check(!window.IsVisible, "关闭中译英窗口时收起");
            window.ShowForInput();
            pump();
            check(source.Text.Contains("因果关系") && output.Text == translated, "再次呼出保留会话草稿与译文");

            foreach (var dark in new[] { false, true })
            {
                theme(dark);
                foreach (var width in new[] { 440d, 640d, 932d })
                {
                    window.Width = width;
                    window.Height = width == 440 ? 540 : width == 932 ? 596 : 700;
                    pump();
                    foreach (var name in new[] { "TranslateButton", "CopyButton", "SourceBox", "ResultScroll", "StatusText" })
                    {
                        var element = Find<FrameworkElement>(name);
                        var point = element.TranslatePoint(new Point(), window);
                        check(point.X >= 0 && point.Y >= 0 &&
                            point.X + element.ActualWidth <= window.ActualWidth &&
                            point.Y + element.ActualHeight <= window.ActualHeight,
                            $"中译英 {(dark ? "深色" : "浅色")} {width} DIP {name} 未越界");
                    }
                    capture(window,
                        $"chinese-to-english-{(dark ? "dark" : "light")}-{width}.png");
                }
            }

            Click("ReviewButton");
            check(service.Options!.SkipMathRepair && service.Source!.Contains("draft"), "中译英精校独立请求");
            const string revision = @"We calculate the activation difference $\delta_j$. This does not imply causation.";
            service.Completion.SetResult(TranslationResult.Paragraph(revision));
            FlushProgress();
            check(output.Text == translated && Find<Border>("ReviewPanel").IsVisible, "中译英精校保留初译");
            Click("UseSuggestion");
            check(output.Text == revision, "接受精校建议");
            Click("ReviewButton");
            check(output.Text == translated, "恢复英文初译");

            options = options with { Model = "changed-model" };
            var closingRequest = window.TranslateAsync();
            var oldCompletion = service.Completion;
            var oldProgress = service.Progress!;
            var oldToken = service.Token;
            window.Close();
            check(oldToken.IsCancellationRequested && !window.IsVisible, "收起窗口取消在途翻译");
            window.ShowForInput();
            source.Text = "这是新的中文。";
            var currentRequest = window.TranslateAsync();
            check(service.Options!.Model == "changed-model", "再次翻译读取最新模型设置");
            oldProgress.Report("旧进度不得出现");
            oldCompletion.SetResult(TranslationResult.Paragraph("旧结果不得出现"));
            Await(closingRequest);
            FlushProgress();
            check(output.Text == "", "关闭后旧请求不能覆盖新请求");
            service.Completion.SetException(new TranslationException(
                TranslationFailureKind.StreamInterrupted, "连接中断", partialText: "This is partial"));
            Await(currentRequest);
            check(output.Text == "This is partial" &&
                Find<TextBlock>("StatusText").Text.Contains("部分译文"), "网络失败保留部分英文并提示重试");
            Click("CopyButton");
            check(copied == "This is partial", "中断后的部分译文可以复制");

            var editedRequest = window.TranslateAsync();
            var editingCompletion = service.Completion;
            var editingToken = service.Token;
            source.Text = "修改后的中文";
            check(editingToken.IsCancellationRequested && output.Text == "" &&
                !Find<Button>("CopyButton").IsEnabled, "修改输入取消旧请求并清除不匹配的译文");
            editingCompletion.SetResult(TranslationResult.Paragraph("过期译文"));
            Await(editedRequest);
            check(output.Text == "", "修改输入后迟到结果不回填");

            var stoppedRequest = window.TranslateAsync();
            service.Progress!.Report("Partial");
            FlushProgress();
            Click("CancelButton");
            check(service.Token.IsCancellationRequested &&
                Find<Button>("TranslateButton").IsEnabled, "停止后可以立即重试");
            service.Completion.SetResult(TranslationResult.Paragraph("Stopped result"));
            Await(stoppedRequest);
            check(output.Text == "Partial", "停止后保留部分译文并拒绝迟到完成");
        }
        finally
        {
            window.CloseForExit();
            theme(false);
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private sealed class ControlledService : ITranslationService
    {
        internal int Calls { get; private set; }
        internal string? Source { get; private set; }
        internal TranslationServiceOptions? Options { get; private set; }
        internal TranslationMode Mode { get; private set; }
        internal IProgress<string>? Progress { get; private set; }
        internal CancellationToken Token { get; private set; }
        internal TaskCompletionSource<TranslationResult> Completion { get; private set; } = new();

        public Task<TranslationResult> TranslateAsync(
            string text, TranslationMode mode, TranslationServiceOptions options,
            IProgress<string>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            Source = text;
            Mode = mode;
            Options = options;
            Progress = progress;
            Token = cancellationToken;
            Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // 故意不遵守取消，验证真实网络迟到响应不能覆盖新请求。
            return Completion.Task;
        }

        public Task<string> ConvertToLatexAsync(LatexConversionRequest request,
            TranslationServiceOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ConnectionTestResult> TestConnectionAsync(
            TranslationServiceOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
