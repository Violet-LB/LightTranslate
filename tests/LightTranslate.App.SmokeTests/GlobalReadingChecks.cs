using System.IO;
using System.Windows;
using System.Windows.Controls;
using LightTranslate.App;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Infrastructure.Vocabulary;

internal static class GlobalReadingChecks
{
    internal static void Run(Action<bool, string> check, Action pump, Action<bool> theme)
    {
        const string source = "No benefit was observed in 100 participants.";
        const string sample = "μ = 1.2 ± 0.3\n分析 𠮷";
        var package = PlainTextCopy.Package(sample);
        check(package.GetText() == sample && !package.ContainsImage(), "纯文本复制保留数学符号、换行和多字节字符");
        var fake = new Service();
        var options = new TranslationServiceOptions { ApiKey = "test-only", Model = "local-model" };
        using var controller = new SelectionTranslationController(fake, () => options, () => options,
            new Ocr(), VocabularyBookService.CreateDefault(), () => { }, () => { }, () => false,
            () => new RememberedCardSize(false, null), _ => { });
        controller.SetEnabled(true);
        controller.ConfigureSelection(new ApplicationSettings());
        controller.SetDisabledApplications(["example-disabled"]);
        var popup = Application.Current.Windows.OfType<SelectionIconWindow>().First(w => !w.IsVisible);
        ReadingSnapshot? transferred = null;
        controller.ReadingRequested += value => transferred = value;

        void Settle() { pump(); pump(); }
        void Click(Button button)
        {
            check(button.IsEnabled && button.IsVisible, "选区按钮可用 " + button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
        }
        void Offer(string text, string app = "msedge", bool direct = false)
        {
            controller.OfferSelection(SelectionReadResult.Success(text, new ScreenRect(56, 100, 260, 20),
                SelectionCaptureMethod.UiAutomation), new ScreenPoint(316, 120), app, direct);
            Settle();
        }
        TranslationCardWindow Active() => Application.Current.Windows.OfType<TranslationCardWindow>()
            .Single(card => card.IsVisible && !card.IsPinned);
        Offer("credential example", "pwsh");
        Offer("internal", "example-disabled");
        Offer("password: private-test-only");
        check(!popup.IsVisible && fake.Calls.Count == 0, "终端、禁用应用和明显凭据不弹窗不发送");
        Offer("优化一下");
        var edge=popup.OpenTray.TranslatePoint(new Point(popup.OpenTray.ActualWidth,0),popup.Palette);
        var label=popup.PrimaryText.TranslatePoint(new Point(popup.PrimaryText.ActualWidth,0),popup.Primary);
        check(popup.PrimaryText.Text=="译英文" && label.X<=popup.Primary.ActualWidth-6 &&
            edge.X<=popup.Palette.ActualWidth-4,"中文主按钮与末项留有内边距");
        ReadingWorkspaceChecks.Capture(popup,"selection-chinese");
        static ScreenRect Bounds(FrameworkElement view)
        {
            var a = view.PointToScreen(new Point());
            var b = view.PointToScreen(new Point(view.ActualWidth, view.ActualHeight));
            return ScreenRect.FromBounds(a.X, a.Y, b.X, b.Y);
        }
        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var desktop = new ScreenRect(work.X, work.Y, work.Width, work.Height);
        var middle = new ScreenPoint(desktop.CenterX, desktop.CenterY);
        popup.ShowActions(middle, null, "译英文", false, 9, true);
        Settle();
        var primaryAtNine = Bounds(popup.Primary);
        check(Math.Abs(primaryAtNine.CenterX - middle.X) < 4 && primaryAtNine.Top > middle.Y,
            "主操作在松手位置下方，无需横向追赶浮条");
        popup.SetCount(10);
        Settle();
        check(Bounds(popup.Palette).Contains(Bounds(popup.OpenTray)) &&
            Math.Abs(Bounds(popup.Primary).CenterX - primaryAtNine.CenterX) <= 1,
            "摘录数进入两位数时末项完整、主操作不移动");
        foreach (var nearTop in new[] { true, false })
        {
            var pointer = nearTop ? new ScreenPoint(work.Left + 12, work.Top + 10) :
                new ScreenPoint(work.Right - 6, work.Bottom - 14);
            var selection = new ScreenRect(pointer.X - 10, pointer.Y - 8, 14, 16);
            popup.ShowActions(pointer, selection, "译英文", false, 10, true);
            Settle();
            var bar = Bounds(popup.Palette);
            check(desktop.Contains(bar) && !bar.IntersectsWith(selection), "浮条在工作区内避开角落选文");
            foreach (var button in new[] { popup.Primary, popup.Copy, popup.OpenTray })
            {
                var hint = (ToolTip)button.ToolTip;
                hint.IsOpen = true;
                Settle();
                var box = Bounds(hint);
                check(box.Width > 65 && desktop.Contains(box) && !box.IntersectsWith(bar) &&
                    (nearTop ? box.Top > bar.Bottom : box.Bottom < bar.Top),
                    $"提示在操作栏外侧 {button.Name} 选文在上={nearTop} 提示={box} 工具栏={bar}");
                hint.IsOpen = false;
                Settle();
            }
            popup.Report("已复制整理后的文字");
            Settle();
            check(popup.Feedback.IsOpen && popup.Copy.IsVisible && popup.Collect.IsVisible &&
                !Bounds(popup.Feedback).IntersectsWith(bar) && Bounds(popup.Palette) == bar,
                "反馈提示不改变操作位置，连续收录无需等待");
        }
        Offer("We report precision and recall for the classifier with a 95% CI.");
        check(popup.Interpret.IsVisible && !popup.Feedback.IsOpen, "含科研术语的段落可本地释义，不残留上次提示");
        ReadingWorkspaceChecks.Capture(popup, "gloss-bar");
        Click(popup.Interpret);
        check(Active().HeaderText.Text == "科研释义" && Active().TranslationText.Contains("精确率") &&
            Active().TranslationText.Contains("置信区间") && fake.Calls.Count == 0, "选区释义无模型请求");
        ReadingWorkspaceChecks.Capture(Active(), "gloss");
        Offer("∇", direct: true);
        check(Active().WordText.Text == "∇" && Active().TranslationText.Contains("梯度算子") && fake.Calls.Count == 0,
            "单个数学符号只在本机释义");
        Offer("precision", direct: true);
        var multi = Active();
        check(multi.Subjects.IsVisible && multi.CopyLabel.Text == "复制全部" && multi.Subjects.Children.Count == 4 && multi.TranslationText.Contains("精确率") &&
            multi.TranslationText.Contains("数值精度") && fake.Calls.Count == 0, "离线多义词分语境显示");
        ReadingWorkspaceChecks.Capture(multi,"card-subjects");
        ((System.Windows.Controls.RadioButton)multi.Subjects.Children[2]).IsChecked = true;
        Settle();
        check(multi.CopyLabel.Text == "复制此义" && !multi.TranslationText.Contains("精确率") && multi.TranslationText.Contains("混合精度") &&
            multi.SensesPanel.Children.OfType<FrameworkElement>().Count(c => c.IsVisible) == 1, "复制与摘录随语境切换");
        options = options with { PreferredTerms = [new GlossaryEntry("precision", "指定精度")] };
        Offer("precision", direct: true);
        check(Active().TranslationText.Contains("指定精度") && !Active().Subjects.IsVisible && fake.Calls.Count == 0,
            "本次锁定词对优先于多义提示");
        options = options with { PreferredTerms = [] };
        Offer("confidence interval");
        check(popup.Palette.IsVisible && popup.ShowActivated == false && fake.Calls.Count == 0,
            "拖选后显示不激活的操作栏，不自动发请求");
        ReadingWorkspaceChecks.Capture(popup, "selection-tools");
        Click(popup.Primary);
        var card = Active();
        check(card.WordText.Text == "confidence interval" && fake.Calls.Count == 0 &&
            card.StatusText.Text.Contains("本地术语"), "命中本地专业短语，零模型请求");
        ReadingWorkspaceChecks.Capture(card, "card-local");
        Click(card.CollectButton);
        check(controller.ExcerptCount == 1, "收集本机术语");
        Offer("“Evidence,”");
        check(popup.PrimaryText.Text == "查词", "去除包围标点后识别为单词");
        Click(popup.Primary);
        check(fake.Calls.Single().Source == "Evidence" && fake.Calls[0].Mode == TranslationMode.Word,
            "点击查询发送净化后的词形");
        Click(Active().CollectButton);
        check(controller.ExcerptCount == 2, "不同软件间的摘录可合并");
        Offer(source, "chrome", true);
        card = Active();
        check(card.SourceText == source && card.OriginalPanel.Visibility == Visibility.Collapsed,
            "原文默认折叠，保留当次选区");
        Click(card.OriginalButton);
        check(card.OriginalText.Text == source && card.OriginalPanel.IsVisible, "可主动对照原文");
        Click(card.OriginalButton);
        check(card.TranslationText == "100 名参与者有获益。" && card.CheckValues.IsVisible,
            "遗漏否定词的初译出现复核入口");
        Click(card.ReviewButton);
        check(card.RevisedText.Text == "100 名参与者均未观察到获益。" && card.TranslationText == "100 名参与者有获益。",
            "精校候选不覆盖初译");
        card.Width = 530;
        card.Height = 530;
        Settle();
        ReadingWorkspaceChecks.Capture(card, "card-proofread");
        Click(card.AcceptReview);
        check(card.TranslationText.Contains("未观察") && card.ReviewButton.Content.ToString() == "撤销精校",
            "明确采用后修改译文");
        Click(card.ReviewButton);
        check(card.TranslationText == "100 名参与者有获益。", "精校可撤销");
        fake.Bad = true;
        Click(card.ReviewButton);
        check(!card.AcceptReview.IsVisible && card.ReviewInfo.Text.Contains("数值"), "数字改变的候选不可直接覆盖");
        Click(card.KeepOriginal);
        Offer("麻烦明天发我会议记录。", "notepad", true);
        check(fake.Calls.Last().Options.Direction == TranslationDirection.ChineseToEnglish,
            "普通桌面程序中的中文选区自动中译英");
        check(Active().HeaderText.Text == "中文 → 英文", "卡片明确翻译方向");
        Click(Active().CollectButton);
        check(!Active().ExcerptButton.IsVisible && Active().ClipCounter.Text == "3", "常驻动作栏保留摘录数量");
        Click(Active().MoreActions);
        check(Active().ReadTranslation.IsVisible && Active().ExcerptButton.IsVisible && Active().SpeakOriginal.IsVisible,
            "更多展开后区分原文和译文朗读，并显示摘录夹");
        Settle();
        var quick = Active();
        quick.UpdateLayout();
        var bottom = quick.CopyButton.TranslatePoint(new System.Windows.Point(0,quick.CopyButton.ActualHeight),quick).Y;
        check(bottom <= quick.ActualHeight+1 && quick.CopyButton.ActualHeight > 20, $"展开更多后复制键仍完整显示 bottom={bottom} h={quick.ActualHeight}/{quick.Height} btn={quick.CopyButton.ActualHeight} bar={quick.MoreBar.ActualHeight} result={quick.ResultRow.ActualHeight} resultSize={quick.ResultRow.Height} width={quick.ActualWidth}");
        ReadingWorkspaceChecks.Capture(quick, "card-tools");
        Click(quick.VocabularyToggleButton);
        check(quick.VocabularyRow.ActualHeight > 0 && !quick.MoreBar.IsVisible, "从更多进入生词本且隐藏附加动作栏");
        Click(quick.MoreActions);
        Click(quick.VocabularyToggleButton);
        check(quick.VocabularyRow.ActualHeight == 0, "二次点击生词本恢复紧凑划词窗");
        Click(quick.MoreActions);
        Click(Active().ExcerptButton);
        check(transferred?.Layout.Blocks.Count == 3 && transferred.Notes.Count == 3 &&
            transferred.Layout.Blocks[2].Direction == TranslationDirection.ChineseToEnglish &&
            controller.ExcerptCount == 0, "三段原译文与方向一起移交，收集区清空");
        var n = fake.Calls.Count;
        Offer(new string('a', 8100), "chrome", true);
        check(transferred!.Layout.Blocks.Single().Text.Length == 8100 && fake.Calls.Count == n,
            "超长选区转入研读台，不盲发超限请求");
        Offer("Another example for collection");
        Click(popup.Collect);
        check(popup.Feedback.IsOpen && popup.OpenTray.IsVisible && popup.OpenTray.IsEnabled &&
            controller.ExcerptCount == 1, "收集反馈期间仍能整理");
        Click(popup.OpenTray);
        check(!popup.Feedback.IsOpen && !popup.IsVisible && controller.ExcerptCount == 0 &&
            transferred?.Layout.Blocks.Single().Text == "Another example for collection", "收集后立即移交，关闭旧提示");
        theme(true);
        controller.ConfigureSelection(new ApplicationSettings { SelectionPresentation = SelectionPresentation.Icon });
        Offer("local only");
        check(popup.Mini.IsVisible && !popup.Palette.IsVisible && popup.Width == 32, "保留极简图标模式");
        controller.ConfigureSelection(new ApplicationSettings { SelectionPresentation = SelectionPresentation.Toolbar });
        Offer("Learn about the model.");
        ReadingWorkspaceChecks.Capture(popup, "selection-tools-dark");
        Click(popup.Study);
        check(fake.Calls.Count == n && transferred!.Layout.Blocks[0].Translation is null,
            "直接研读只发送到本地窗口");
        controller.SetEnabled(false);
        Offer("paused", "chrome", true);
        check(fake.Calls.Count == n && !popup.IsVisible, "暂停不取词不翻译");
        controller.ShowLocalExtraction("English OCR output", new ScreenPoint(212,122));
        check(fake.Calls.Count == n && Active().IsExtraction && Active().CopyLabel.Text == "复制文字" &&
            !Active().LatexButton.IsVisible, "仅本机 OCR 不发模型请求，也没有图片上行入口");
        controller.TranslateExcerpt("recall", new ScreenPoint(212,122), [new GlossaryEntry("recall", "查全率")]);
        check(fake.Calls.Count == n && Active().TranslationText.Contains("查全率"), "研读台选词优先命中本文词表");
        controller.DismissExcerptCard();
        check(!Application.Current.Windows.OfType<TranslationCardWindow>().Any(c => c.IsVisible), "下一次在正文点击收起内部查词");
        theme(false);

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        void Until(Func<bool> ready, string title)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && timer.ElapsedMilliseconds < 5500) { pump(); Thread.Sleep(10); }
            Settle();
            check(ready(), title);
        }
        try
        {
            controller.SetEnabled(true);
            var waiting = fake.Defer();
            Offer(source, direct: true);
            var active = Active();
            var pending = fake.Pending!;
            var pendingToken = fake.PendingToken;
            Until(() => active.StatusText.Text.Contains("等待响应"), "慢请求显示实际等待时间");
            active.ShowWaitTime(12, 12);
            Settle();
            check(active.ResultText.Text.Contains("继续等待") && active.CancelButton.IsVisible &&
                active.TranslationText == "", "慢响应提示不会混入复制内容");
            ReadingWorkspaceChecks.Capture(active, "card-wait");
            pending.Report("先到的内容");
            Until(() => active.TranslationText == "先到的内容", "收到首段切回翻译状态");
            active.ShowWaitTime(18, 6);
            check(active.StatusText.Text.Contains("等待下文") && active.ResultText.Text == "先到的内容",
                "等待续文时仍能阅读已有文字");
            pending.Report("最后一批尚未绘制的文字");
            Click(active.CancelButton);
            check(pendingToken.IsCancellationRequested && active.IsVisible && active.TranslationIncomplete &&
                active.TranslationText == "最后一批尚未绘制的文字" && active.CopyButton.IsVisible && active.RetryButton.IsVisible,
                "停止保留最后一批内容，可复制或重试");
            var retryBounds = Bounds(active.RetryButton);
            var copyBounds = Bounds(active.CopyButton);
            check(!retryBounds.IntersectsWith(copyBounds) && Bounds(active).Contains(retryBounds) &&
                Math.Abs(retryBounds.CenterY - copyBounds.CenterY) < 3, "停止后重试与复制同排显示");
            ReadingWorkspaceChecks.Capture(active, "card-stopped");

            options = options with { RequestTimeout = TimeSpan.FromMilliseconds(250) };
            var timedOut = fake.Defer();
            Click(active.RetryButton);
            var expired = fake.PendingToken;
            Until(() => active.RetryButton.IsVisible, "适配器忽略取消时卡片仍按设置结束等待");
            check(expired.IsCancellationRequested && active.TranslationIncomplete &&
                active.TranslationText == "最后一批尚未绘制的文字" && active.TranslationNoticeText.Text.Contains("超时"),
                "重试在首段前超时，原有部分译文还在");
            options = options with { RequestTimeout = TimeSpan.FromMinutes(3) };
            fake.Delayed = null;
            Click(active.RetryButton);
            pending.Report("迟到的片段");
            waiting.SetResult(TranslationResult.Paragraph("被停止的回复"));
            timedOut.SetResult(TranslationResult.Paragraph("超时的回复"));
            Settle();
            check(!active.TranslationIncomplete && active.TranslationText == "100 名参与者有获益。" &&
                !active.RetryButton.IsVisible && active.StatusText.Text == "译文待核对",
                "迟到片段和超时回包不能覆盖后续成功结果和否定遗漏警告");

            var stopped = fake.Defer();
            Offer("Waiting for this sentence.", direct: true);
            Click(Active().CancelButton);
            check(active.SourceText == "Waiting for this sentence." && active.TranslationText.Length == 0 &&
                active.RetryButton.IsVisible && !active.CopyButton.IsVisible, "首段前停止保留原文与重试入口");
            fake.Delayed = null;
            Offer("precision", direct: true);
            stopped.SetResult(TranslationResult.Paragraph("不应显示"));
            Settle();
            check(Active().TranslationText.Contains("精确率") && !Active().CancelButton.IsVisible,
                "切换到本机术语后旧请求不能回写");
            var dismissed = fake.Defer();
            Offer("Cancel on dismissal.", direct: true);
            var dismissedToken = fake.PendingToken;
            controller.SetEnabled(false);
            dismissed.SetResult(TranslationResult.Paragraph("不应复活"));
            Settle();
            check(dismissedToken.IsCancellationRequested && !active.IsVisible, "收起时取消请求且迟到结果不重开窗口");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private sealed class Service : ITranslationService
    {
        public List<(string Source, TranslationMode Mode, TranslationServiceOptions Options)> Calls { get; } = [];
        internal bool Bad { get; set; }
        internal TaskCompletionSource<TranslationResult>? Delayed { get; set; }
        internal IProgress<string>? Pending { get; private set; }
        internal CancellationToken PendingToken { get; private set; }
        internal TaskCompletionSource<TranslationResult> Defer() =>
            Delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<TranslationResult> TranslateAsync(string text, TranslationMode mode, TranslationServiceOptions options,
            IProgress<string>? progress, CancellationToken token)
        {
            Calls.Add((text, mode, options));
            if (Delayed != null)
            {
                Pending = progress;
                PendingToken = token;
                return Delayed.Task;
            }
            if (mode == TranslationMode.Word)
                return Task.FromResult(TranslationResult.Dictionary(new(text, "/ˈevɪdəns/",
                    [new WordSense("名词", ["证据", "依据"])])));
            return Task.FromResult(TranslationResult.Paragraph(options.SkipMathRepair
                ? Bad ? "30 名参与者均未观察到获益。" : "100 名参与者均未观察到获益。"
                : options.Direction == TranslationDirection.ChineseToEnglish
                    ? "Could you send me the meeting notes tomorrow?" : "100 名参与者有获益。"));
        }
        public Task<string> ConvertToLatexAsync(LatexConversionRequest request, TranslationServiceOptions options,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ConnectionTestResult> TestConnectionAsync(TranslationServiceOptions options,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Ocr : IOcrService
    {
        public OcrServiceStatus Status => new(OcrEngineKind.Unavailable, false, "");
        public Task<OcrRecognitionResult> RecognizeAsync(OcrImage image, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
