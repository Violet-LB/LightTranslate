using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Infrastructure.Vocabulary;

internal static class ReadingWorkspaceChecks
{
    private static readonly string Output = Path.GetFullPath("artifacts/reading-qa/v2");

    internal static void Run(Action<bool, string> check, Action pump, Action<bool> theme)
    {
        Directory.CreateDirectory(Output);
        var oldContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        theme(false);
        var fake = new LocalModel();
        var readers = new DocumentReaderRegistry();
        var options = new TranslationServiceOptions { ApiKey = "local-test-only", Model = "本地测试模型" };
        var actions = new List<string>();
        var services = new ReadingServices(
            new DocumentTranslator(readers.Readers, fake, () => options),
            readers.PageRenderer,
            new DocumentExportService([new MarkdownDocumentExporter(),
                new PdfDocumentExporter(readers.Readers, readers.PageRenderer)]),
            new ReadingAssistant(fake, () => options), () => options, () => new ApplicationSettings(),
            () => 5, actions.Add);
        var window = new ReadingWindow(services)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
            ShowInTaskbar = false, Left = -18000, Top = -18000, Width = 1350, Height = 860
        };

        void Settle() { pump(); window.UpdateLayout(); pump(); }
        void Click(Button button)
        {
            check(button.IsEnabled, "操作按钮应可用 " + button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
        }
        void Until(Func<bool> done, string operation)
        {
            var watch = Stopwatch.StartNew();
            while (!done() && watch.Elapsed.TotalSeconds < 18) { pump(); Thread.Sleep(12); }
            Settle();
            check(done(), operation + "未完成 " + window.Status.Text);
        }
        void Finish(Task task)
        {
            Until(() => task.IsCompleted, "研读任务");
            task.GetAwaiter().GetResult();
        }

        try
        {
            window.Show();
            Settle();
            check(window.Home.IsVisible, "研读台可以打开本地首页");
            Capture(window, "home-light");
            check(window.Home.Scientific.IsVisible && !window.Home.Landscape.IsVisible, "默认使用函数曲面");
            var coverPath = Path.Combine(Output, "cover-test.txt");
            File.WriteAllText(coverPath, "research");
            window.Home.SetCoverPreference(coverPath);
            Click(window.Home.CoverSwap);
            check(File.ReadAllText(coverPath) == "landscape", "独立保存首页封面选择");
            check(!window.Home.Scientific.IsVisible && window.Home.Landscape.IsVisible, "可切换首页封面");
            Capture(window, "home-landscape");
            theme(true);
            Settle();
            Capture(window, "home-landscape-dark");
            Click(window.Home.CoverSwap);
            theme(false);
            window.Width = 880;
            window.Height = 570;
            Settle();
            Capture(window, "home-small");
            check(window.Home.InputBox.ActualWidth > 0 && window.Home.ReadButton.IsVisible, "最小宽度提供本地研读入口");
            window.Width = 1350;
            window.Height = 860;
            Settle();
            window.Home.InputBox.Text = "Model A";
            Click(window.Home.ClearButton);
            check(window.Home.InputBox.Text.Length == 0 && window.Home.InputBox.CanUndo, "清空片段允许撤销");
            window.Home.InputBox.Undo();
            check(window.Home.InputBox.Text == "Model A", "恢复原始输入");
            window.Home.InputBox.Clear();
            window.ShowActions();
            Settle();
            check(window.Actions.Matches.Items.Count >= 8, "按窗口状态列出命令");
            Capture(window, "actions");
            window.Actions.Query.Text = "截图 取字";
            Settle();
            check(window.Actions.Matches.Items.Count == 1, "支持多关键字和别名");
            window.Actions.Dismiss();
            Click(window.Home.PlateButton);
            check(window.Paragraphs.Items.Count == 10 && fake.Requests.Count == 0, "点击曲面本地阅读双峰公式");
            Capture(window, "surface");
            check(window.Ruler.Value == 2 && window.Ruler.Maximum == 9, "当前段和进度尺一致");
            window.Ruler.Value = 5;
            Settle();
            check(window.Current?.Anchor.Index == 5, "按进度尺跳转段落");
            Click(window.BackButton);
            check(window.Current?.Anchor.Index == 2 && window.Ruler.Value == 2, "跳回后尺标同步");
            Click(window.ForwardButton);
            check(window.Current?.Anchor.Index == 5 && !window.ForwardButton.IsVisible, "前进栈恢复刚才的进度尺位置");
            Click(window.BackButton);
            Settle();
            window.ShowActions();
            Settle();
            window.Actions.Query.Text = "章节不存在";
            check(window.Actions.Empty.IsVisible && window.Actions.Matches.Items.Count == 0, "查找无结果不误选命令");
            window.Actions.Dismiss();
            Click(window.Brand);
            Click(window.Home.OcrButton);
            Click(window.Home.EnglishButton);
            Click(window.Home.LayoutButton);
            Click(window.Home.VocabularyButton);
            check(actions.SequenceEqual(["Ocr", "English", "Layout", "Vocabulary"]), "已有功能接入首页");
            Click(window.Home.ExampleButton);
            check(fake.Requests.Count == 0 && window.Paragraphs.Items.Count == 13, "示例无网络请求");
            check(window.Current?.Block.Id == "p1-b2", "示例首段就绪");
            check(window.Inspector.Numbers.Children.Count == 4, "侧栏显示数字及表号");
            Capture(window, "reader-light");
            window.ModeParallel.IsChecked = true;
            Settle();
            check(window.Snapshot().Appearance.Parallel && Descendants<BilingualRow>(window.Paragraphs).Any(x => x.IsParallel),
                "宽屏支持逐段并排");
            Capture(window, "reader-parallel");
            window.Width = 900;
            Settle();
            Until(()=>Math.Abs(window.ActualWidth - 900)<2,"窄窗尺寸应用");
            check(!Descendants<BilingualRow>(window.Paragraphs).Any(x => x.IsParallel),
                $"窄屏自动恢复上下对照 {window.ActualWidth}/{window.ReadingPane.ActualWidth} "+string.Join(" ",Descendants<BilingualRow>(window.Paragraphs).Where(x=>x.IsParallel).Select(x=>x.ActualWidth)));
            window.Width = 1350;
            window.ModeDual.IsChecked = true;
            Settle();
            Click((Button)window.Inspector.Numbers.Children[2]);
            check(window.Links.Items.Count == 2 && window.Search.Text == "90%", "从核对栏追踪同一数值");
            Click(window.ClearSearch);
            window.FilterOutline.IsChecked = true;
            Click(window.ScaleValue);
            window.ToneWarm.IsChecked = true;
            window.Relaxed.IsChecked = true;
            window.Modern.IsChecked = true;
            window.NarrowWidth.IsChecked = true;
            window.ToneWarm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.AppearancePopup.IsOpen = false;
            Settle();
            check(window.Snapshot().Appearance == new ReadingAppearance(ReadingPaper.Warm, true, 1, true),
                "阅读排版设定随本篇保存");
            check(((SolidColorBrush)window.FindResource("ReaderPaper")).Color == Color.FromRgb(252, 248, 239),
                "暖纸只影响研读窗口");
            Capture(window, "reader-warm");
            window.ToneNight.IsChecked = true;
            window.ToneNight.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            check(window.Snapshot().Appearance.Paper == ReadingPaper.Night, "独立夜读主题");
            window.ToneSystem.IsChecked = window.Classic.IsChecked = window.Normal.IsChecked =
                window.StandardWidth.IsChecked = true;
            window.ToneSystem.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            check(window.Inspector.Related.Children.Count == 1, "本段链接到表 1");
            var originalPlace = window.Snapshot();
            window.PreviewReference();
            Settle();
            check(window.ReferenceDrawer.IsVisible && window.ReferenceText.Document.Blocks.FirstBlock is System.Windows.Documents.Table &&
                window.Current!.Block.Id == "p1-b2" && !window.PinnedPane.IsVisible, "临时预览表格，不影响选段或对读");
            Capture(window, "reader-reference");
            Click(window.OpenReference);
            check(window.Current?.Block.Id == "p1-b8" && !window.ReferenceDrawer.IsVisible, "从预览跳到正文");
            Click(window.BackButton);
            Settle();
            var returned = window.Snapshot();
            check(returned.CurrentBlockId == originalPlace.CurrentBlockId && returned.ViewportBlockId == originalPlace.ViewportBlockId &&
                Math.Abs(returned.ViewportFraction-originalPlace.ViewportFraction) < .08, "后退恢复可见首段和滚动偏移");
            check(window.DeskKey(System.Windows.Input.Key.J,System.Windows.Input.ModifierKeys.None) && window.Current?.Anchor.Index == 3 &&
                window.DeskKey(System.Windows.Input.Key.K,System.Windows.Input.ModifierKeys.None) && window.Current.Anchor.Index == 2, "J K 不改变历史而逐段阅读");
            window.MarkCurrent();
            check(window.Current!.Flagged && window.Snapshot().Flagged.Single() == "p1-b2" && window.Current.Note == null, "手动标记独立保存，不污染摘录");
            check(window.CountManual.Text == "1" && window.CountReview.Text == "0" && window.FilterManual.IsVisible, "手动标记与翻译差异分开计数");
            window.FilterManual.IsChecked = true;
            check(window.Links.Items.Count == 1, "筛选手动标记");
            window.MarkCurrent();
            window.FilterOutline.IsChecked = true;
            check(!window.Current.Flagged && window.Snapshot().Flagged.Count == 0, "再次标记可撤销");
            window.QuickNote();
            check(window.Current.Note != null, "快速摘录无需切换到输入框");
            window.Inspector.NotesTab.IsChecked = true;
            Click(window.Inspector.RemoveNote);
            window.Inspector.ReviewTab.IsChecked = true;
            Click((Button)window.Inspector.Related.Children[0]);
            check(window.PinnedPane.IsVisible && window.Current?.Block.Id == "p1-b2", "就地预览保留原段");
            check(window.PinSource.Document.Blocks.FirstBlock is System.Windows.Documents.Table, "图注自动关联结构化表格");
            Capture(window, "paired-light");
            Click(window.Pair);
            check(window.Current?.Note?.RelatedBlockId == "p1-b8" && window.Inspector.ShowEvidence.IsVisible,
                "两段证据与双出处一起保留");
            Click(window.Inspector.RemoveNote);
            window.Inspector.ReviewTab.IsChecked = true;
            Click(window.DismissPin);
            var originalView = Descendants<MathTextView>(window.Paragraphs)
                .First(view => view.DataContext == window.Current && view.Role == ReadingRole.Original);
            var range = ((System.Windows.Documents.Paragraph)originalView.Document.Blocks.FirstBlock!).Inlines.FirstInline!;
            var start = range.ContentStart;
            originalView.Selection.Select(start, start.GetPositionAtOffset(8)!);
            Settle();
            check(window.SelectionBar.IsVisible && window.NoteSelection.IsVisible, "选中原文出现就地操作");
            Click(window.NoteSelection);
            check(window.Current?.Note?.Excerpt == "Consider", "只摘录实际划选的原文");
            Click(window.Inspector.RemoveNote);
            window.Inspector.ReviewTab.IsChecked = true;
            originalView.Selection.Select(start, start);
            window.FilterData.IsChecked = true;
            Settle();
            check(window.Links.Items.Count >= 2, "数据定位");
            window.Links.SelectedIndex = window.Links.Items.Count - 1;
            Settle();
            check(window.Current?.Block.Text.Contains("second classifier") == true, "点击左栏跳到结果段");
            Click(window.BackButton);
            check(window.Current?.Block.Id == "p1-b2", "返回跳转前原段");
            window.Search.Text = "负例";
            Until(() => window.Links.Items.Count == 3, "跨语言检索");
            window.Links.SelectedIndex = 2;
            Settle();
            check(window.Current?.Block.Id == "p1-b10", "按中文译文查找原文");
            Click(window.ClearSearch);
            window.Inspector.NotesTab.IsChecked = true;
            window.Inspector.Category.SelectedItem = "疑问";
            window.Inspector.Comment.Text = "核对混淆矩阵中的分母。";
            Settle();
            check(window.Snapshot().Notes.Single().Comment == window.Inspector.Comment.Text, "笔记跟随正确的段落");
            Capture(window, "notes-light");
            var inspectorPhoto = new DataObject();
            inspectorPhoto.SetImage(BitmapSource.Create(12, 12, 96, 96, PixelFormats.Bgr32, null, new byte[12 * 12 * 4], 48));
            var inspector = window.Inspector;
            check(inspector.NoteTools.TryPaste(true, inspectorPhoto), "段落笔记接受截图");
            Finish(inspector.NoteTools.Import);
            var copiedPhoto = window.Snapshot().Notes.Single().Markup?.Pictures.Single();
            check(copiedPhoto != null && inspector.NoteTools.Photo.Source != null, "段落笔记保持文字和配图");
            var inspectorText = inspector.Comment.Text;
            inspector.Comment.Text = "~~~math\nx_i + y_i\n~~~";
            Until(() => inspector.FormulaPreview.IsVisible && inspector.FormulaPreview.RenderedFormulaCount == 1, "段落公式预览");
            inspector.Comment.Text = inspectorText;
            check(!inspector.FormulaPreview.IsVisible, "去掉公式后隐藏段落预览");
            Click(window.Inspector.RemoveNote);
            check(window.Snapshot().Notes.Count == 0, "移出摘录");
            Click(window.Inspector.MarkNote);
            check(window.Snapshot().Notes.Single().Category == "疑问", "可撤销移出");
            check(window.Snapshot().Notes.Single().Markup?.Pictures.Single().Id == copiedPhoto?.Id, "撤销段落移出时恢复配图");
            Click(inspector.NoteTools.Remove);
            check(window.Snapshot().Notes.Single().Markup == null, "移出最后一张配图保留原摘录");
            window.Inspector.ReviewTab.IsChecked = true;
            Click(window.Inspector.Edit);
            window.Inspector.Draft.Text = "准确率 50%，召回率 80%。";
            Click(window.Inspector.ApplyRevision);
            check(window.Current!.HasProblem && window.CountReview.Text == "1", "修订后立即提醒数字差异");
            Capture(window, "review-light");
            Click(window.Inspector.UndoEdit);
            check(!window.Current.HasProblem, "还原修订后差异消失");
            window.Inspector.TermsTab.IsChecked = true;
            window.Inspector.SourceTerm.Text = "classifier";
            window.Inspector.TargetTerm.Text = "分类模型";
            Click(window.Inspector.SaveTerm);
            check(window.Snapshot().Glossary.Count == 3 && window.Current.HasProblem, "术语一致性复查");
            Until(() => window.Inspector.Examples.Children.Count > 0 && window.Inspector.OnlyMismatches.IsVisible, "本机同词句对与译名差异");
            check(fake.Requests.Count == 0 && window.Inspector.Examples.Children.Count <= 3, "术语检索不请求模型，只展示本篇句对");
            Capture(window, "reader-concordance");
            Click(window.Inspector.OnlyMismatches);
            check(window.Inspector.OnlyMismatches.Content.ToString() == "显示全部" &&
                window.Inspector.Examples.Children.Count > 0, "筛出译名不同的段落，不改原译文");
            Click(window.Inspector.OnlyMismatches);
            Click(window.Inspector.UnlockTerm);
            check(window.Snapshot().Glossary.Count == 2 && !window.Current.HasProblem, "直接取消本文译名，译文仍保留");
            Click(window.Inspector.SaveTerm);
            window.Inspector.QuestionTab.IsChecked = true;
            window.Inspector.Question.Text = "说明结果。";
            Click(window.Inspector.Ask);
            Until(() => !window.Busy, "提问");
            check(fake.Requests.Count == 1 && window.Current.Answer?.Quote == "A second classifier",
                "提问仅调用一次，引用本机匹配");
            Click(window.Inspector.SaveAnswer);
            check(window.Snapshot().Notes.Single().Analysis.Contains("A second classifier"), "解读与个人笔记分离");
            var noteFile = Path.Combine(Output, "example.notes.md");
            Finish(window.ExportToAsync(noteFile, "Notes"));
            check(File.ReadAllText(noteFile).Contains("核对混淆矩阵"), "导出有来源的笔记");
            var saveFile = Path.Combine(Output, "example.qyread");
            Finish(window.SaveToAsync(saveFile));
            check(File.Exists(saveFile) && !window.IsModified, "加密研读文件 " + window.Status.Text);
            Finish(window.OpenAsync(saveFile));
            check(window.Current?.Block.Id == "p1-b10" && window.Snapshot().Notes.Single().Category == "疑问" &&
                window.Snapshot().Glossary.Count == 3, "恢复原先的段落、术语和笔记");
            theme(true);
            Settle();
            Capture(window, "reader-dark");
            window.Width = 900;
            window.Height = 610;
            Settle();
            check(!window.Navigation.IsVisible && window.Inspector.IsVisible, "窄窗收起目录");
            Capture(window, "compact-dark");
            Click(window.ToggleNavigation);
            check(window.Navigation.IsVisible && !window.Inspector.IsVisible, "窄窗切回目录");
            Click(window.FocusButton);
            check(!window.Header.IsVisible && !window.Navigation.IsVisible, "专注阅读");
            Capture(window, "focus-dark");
            Click(window.FocusButton);
            Click(window.Brand);
            Capture(window, "home-dark");
            theme(false);
            window.Width = 1350;
            window.Height = 860;
            var fixture = Path.GetFullPath(".research/PDFMathTranslate/test/file/translate.cli.text.with.figure.pdf");
            if (File.Exists(fixture))
            {
                Finish(window.OpenAsync(fixture));
                check(window.Snapshot().Layout.PageCount > 0 && fake.Requests.Count == 1,
                    "公开 PDFMathTranslate 双栏图文测试件可离线打开");
                Click(window.PeekButton);
                Until(() => window.PagePreview.Original.Source is not null, "公开论文原页显示");
                Capture(window, "research-pdf");
                var graphics = window.Paragraphs.Items.OfType<ReadingParagraph>()
                    .FirstOrDefault(r => r.Block.Kind == DocumentBlockKind.Figure && r.Block.Rect.Height > 40);
                check(graphics is not null, "抽取可见插图");
                window.Paragraphs.SelectedItem = graphics;
                window.Paragraphs.ScrollIntoView(graphics);
                Settle();
                Until(() => Images(window.Paragraphs).Any(i => i.Source is not null), "研读台插图按需加载");
                var shown = Images(window.Paragraphs).First(i => i.Source is not null && i.Block == graphics!.Block);
                check(shown.TranslatePoint(new Point(), window.Paragraphs).Y < window.Paragraphs.ActualHeight * 0.6,
                    "原图加载后能定位到图表上半区");
                Capture(window, "research-figure");
                Click(window.PeekButton);
            }
            Finish(window.OpenAsync(Path.GetFullPath("tests/assets/selection-test.pdf")));
            check(window.Snapshot().Layout.Kind == DocumentKind.Pdf && fake.Requests.Count == 1,
                "本机解析真实 PDF 不发送原文 " + window.Status.Text);
            Click(window.PeekButton);
            Until(() => window.PagePreview.Original.Source is not null, "PDF 原页显示");
            Capture(window, "pdf-light");
            check(window.PagePreview.CurrentPage == window.Current?.Block.PageNumber, "原页定位与选段同步");
            Click(window.PeekButton);
            var original = window.Current!.Block.Text;
            Finish(window.TranslateAsync("Single"));
            check(fake.Requests.Count == 2 && fake.Requests.Last() == original && window.Current.HasTranslation,
                "翻译范围限定为本段");
            var md = Path.Combine(Output, "test.bilingual.md");
            Finish(window.ExportToAsync(md, "DualMd"));
            check(File.ReadAllText(md).Contains("测试译文"), "双语 Markdown 含新增译文");
            var dual = Path.Combine(Output, "test.bilingual.pdf");
            Finish(window.ExportToAsync(dual, "DualPdf"));
            check(File.Exists(dual) && new FileInfo(dual).Length > 2000, "双语 PDF 导出 " + window.Status.Text);
            var pdfSaved = window.Snapshot();
            var moved = Path.Combine(Output, "moved-" + Guid.NewGuid() + ".pdf");
            var record = Path.Combine(Output, "moved.qyread");
            Finish(ReadingFile.SaveAsync(record, pdfSaved with
            {
                Layout = pdfSaved.Layout with { SourcePath = moved }
            }, default));
            Finish(window.SaveToAsync(Path.Combine(Output, "original.qyread")));
            Finish(window.OpenAsync(record));
            check(window.PeekButton.Content.ToString() == "关联原件" && window.Current!.HasTranslation,
                "丢失原件时依然能读到译文");
            Finish(window.ReattachAsync(dual));
            check(window.SourcePath == moved && !window.PagePreview.IsVisible, "拒绝不相同的 PDF 文件");
            Finish(window.ReattachAsync(pdfSaved.Layout.SourcePath));
            check(window.PagePreview.IsVisible && window.SourcePath == pdfSaved.Layout.SourcePath &&
                window.IsModified, "只重新关联内容完全相同的 PDF");
            Finish(window.SaveToAsync(Path.Combine(Output, "matched.qyread")));
            Finish(window.OpenAsync(record));
            Finish(window.ReattachAsync(dual, openMargins: true));
            check(window.SourcePath == moved && !window.Margins.IsVisible, "错误原件不进入页边模式");
            Finish(window.ReattachAsync(pdfSaved.Layout.SourcePath, openMargins: true));
            Until(() => window.Margins.IsVisible && window.Margins.Original.Source != null, "从关联原件直接进入页边模式");
            check(window.Current!.HasTranslation && fake.Requests.Count == 2, "原译文保留，不自动重译");
            window.LoadSnapshot(ReadingSnapshot.FromText("First test.\n\nSecond test.", "片段"));
            check(!window.MarginView.IsVisible, "纯文字模式不展示 PDF 操作");
            Finish(window.TranslateAsync("Whole"));
            check(fake.Requests.Count == 4 && window.Snapshot().Layout.Blocks.All(b => b.Status == DocumentBlockStatus.Done),
                "全文翻译使用同一版面");
            Finish(window.TranslateAsync("Whole"));
            check(fake.Requests.Count == 4, "补译跳过已译段落");
            window.LoadSnapshot(ReadingSnapshot.Example());
            Click(window.Brand);
            window.Home.InputBox.Text = "> ";
            Click(window.Home.TranslateButton);
            check(fake.Requests.Count == 4 && window.Home.IsVisible &&
                window.Home.InputBox.Text == "> ", "无有效段落的输入不误译上一份文档");
            window.Home.InputBox.Clear();
            Click(window.ResumeCurrent);
            window.LoadSnapshot(ReadingSnapshot.FromText("Test streaming.", "流式测试"));
            fake.Stream = new TaskCompletionSource<TranslationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var live = window.TranslateAsync("Single");
            Until(() => window.Current?.DisplayTranslation == "草稿", "单段流式预览");
            check(!window.Current!.HasTranslation && !window.SaveButton.IsEnabled,
                "预览不会冒充已完成译文或被保存");
            fake.Stream.SetResult(TranslationResult.Paragraph("完整译文"));
            Finish(live);
            fake.Stream = null;
            check(window.Current.DisplayTranslation == "完整译文" && window.Current.HasTranslation,
                "最终译文替换流式预览");
            window.LoadSnapshot(ReadingSnapshot.FromText("Cancel streaming.", "停止测试"));
            fake.Stream = new TaskCompletionSource<TranslationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopping = window.TranslateAsync("Single");
            Until(() => window.Current?.DisplayTranslation == "草稿", "停止前预览");
            Click(window.StopButton);
            Finish(stopping);
            fake.Stream = null;
            check(!window.Current!.HasTranslation && window.Current.DisplayTranslation.Length == 0 &&
                window.Current.Block.Status == DocumentBlockStatus.Pending, "停止后恢复待译状态，草稿不进入笔记");

            var settings = new MainWindow(SettingsSnapshot.CreateDefault(),
                new UserSettingsRepository(Path.Combine(Output, "isolated-settings.json"),
                    new DpapiApiKeyStore(Path.Combine(Output, "isolated-credentials.dat"))),
                new StartupRegistrationService(), fake, new OcrServiceStatus(OcrEngineKind.Tesseract,
                    true, "Tesseract 5 · English"), []);
            ShowHidden(settings);
            Settle();
            Capture(settings, "settings");
            settings.SearchSettings.Text = "快捷键 划词";
            Settle();
            check(settings.SearchOptions.Children.Count == 1 && settings.SearchOptions.Children[0] is Button, "设置搜索只检索名称与关键词");
            Click((Button)settings.SearchOptions.Children[0]);
            check(settings.SettingsScroll.VerticalOffset > 100, "直接到达指定设置项");
            settings.SearchSettings.Clear();
            settings.NavShortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Capture(settings, "settings-selection");
            check(settings.PresentationBox.Items.Count == 3 && settings.DomainBox.Items.Count == 5 &&
                settings.SelectionHotkeyBox.Text == "Ctrl+Alt+Q", "全局划词与专业语境默认值");
            settings.UseReviewer.IsChecked = true;
            Settle();
            check(settings.ReviewProfileBox.IsVisible && settings.ReviewProfileBox.SelectedItem is not null,
                "可单独指定专业精校模型");
            var opened = false;
            settings.ReadingRequested += (_, _) => opened = true;
            Click(settings.OpenReadingButton);
            check(opened, "设置页可进入研读台");
            settings.NavDocument.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            check(settings.SettingsScroll.VerticalOffset > 100 && settings.NavDocument.IsChecked == true,
                "设置页可直接跳转到文档翻译");
            theme(true);
            Settle();
            Capture(settings, "settings-document-dark");
            settings.Close();
            theme(false);
            var temporaryBook = new VocabularyBookService(new VocabularyBookRepository(Path.Combine(Output, "qa-vocabulary.json")));
            var vocabulary = new VocabularyBookWindow(temporaryBook);
            ShowHidden(vocabulary);
            Settle();
            Capture(vocabulary, "empty-vocabulary");
            foreach (var (word, meaning) in new[]
            {
                ("generalization", "泛化能力"), ("recall", "召回率"), ("specificity", "特异度"),
                ("confidence interval", "置信区间"), ("cross-validation", "交叉验证"), ("ablation study", "消融实验")
            })
                Finish(temporaryBook.AddOrUpdateAsync(new(word, meaning, "术语", "")));
            Settle();
            check(vocabulary.VocabularyList.Items.Count == 6 && vocabulary.TermBox.IsVisible, "从独立词库加载测试数据");
            Capture(vocabulary, "vocabulary");
            vocabulary.SearchBox.Text = "interval";
            Settle();
            check(vocabulary.VocabularyList.Items.Count == 1 && vocabulary.MeaningBox.Text == "置信区间", "按英文查找词条");
            vocabulary.SearchBox.Text = "不会匹配的词语";
            Settle();
            check(!vocabulary.ReviewWords.IsEnabled && vocabulary.EmptyTitle.Text == "没有匹配的词条", "区分筛选无结果和空词库");
            vocabulary.SearchBox.Clear();
            vocabulary.Width = 760;
            vocabulary.Height = 540;
            Settle();
            check(vocabulary.MeaningBox.ActualHeight > 43, "最小窗口保持释义可编辑");
            Capture(vocabulary, "vocabulary-small");
            vocabulary.Width = 970;
            vocabulary.Height = 700;
            Settle();
            var now = DateTimeOffset.UtcNow;
            vocabulary.BeginPractice([
                new LightTranslate.Core.Vocabulary.VocabularyEntry(Guid.NewGuid(), "ablation study", "消融实验",
                    "术语", "", now, now),
                new LightTranslate.Core.Vocabulary.VocabularyEntry(Guid.NewGuid(), "recall", "召回率", "名词", "", now, now)
            ]);
            Settle();
            check(!vocabulary.PracticeDetail.Text.Contains("消融") && vocabulary.PracticeTerm.Text == "ablation study",
                "自测先隐藏释义");
            Click(vocabulary.RevealButton);
            check(vocabulary.PracticeDetail.Text.Contains("消融实验"), "显示释义");
            Capture(vocabulary, "vocabulary-review");
            Click(vocabulary.Again);
            check(vocabulary.PracticeTerm.Text == "recall", "不熟的词放到队尾");
            Click(vocabulary.RevealButton);
            Click(vocabulary.Know);
            check(vocabulary.PracticeTerm.Text == "ablation study", "本轮再练一次未记住的词");
            Click(vocabulary.EndReview);
            vocabulary.Close();

            var layoutWindow = new DocumentTranslationWindow(services.Translator, readers.PageRenderer,
                services.Exporter.ExportAsync, () => DocumentExportFormat.Pdf, () => DocumentViewMode.SideBySide,
                () => DocumentDualLayout.SideBySide);
            ShowHidden(layoutWindow);
            var testMd = Path.Combine(Output, "legacy.md");
            File.WriteAllText(testMd, "# Study\n\nThis is a paragraph.\n\n| A | B |\n|---|---|\n| 1 | 2 |");
            layoutWindow.OpenDocument(testMd);
            Until(() => layoutWindow.OpenReadingButton.IsEnabled, "版式翻译");
            var before = fake.Requests.Count;
            ReadingSnapshot? transferred = null;
            layoutWindow.ReadingRequested += snapshot => transferred = snapshot;
            Click(layoutWindow.OpenReadingButton);
            check(transferred is not null && transferred.Layout.TranslatableBlocks.All(b => b.Translation == "本地测试译文"),
                "版式翻译保留对照段落");
            Finish(window.LoadTransferredAsync(transferred!));
            check(fake.Requests.Count == before && window.Current?.HasTranslation == true, "跨窗口无需重新计费");
            Capture(layoutWindow, "classic-reader");
            Click(layoutWindow.ModeButtonSource);
            var singleSource = Descendants<TextBlock>(layoutWindow.FlowView).First(t => t.Text == "This is a paragraph." && t.IsVisible);
            check(singleSource.ActualWidth > 650, "Markdown 原文单栏充分利用宽度");
            Click(layoutWindow.ModeButtonTranslation);
            var singleTarget = Descendants<TextBlock>(layoutWindow.FlowView).First(t => t.Text == "本地测试译文" && t.IsVisible);
            check(singleTarget.ActualWidth > 650, "Markdown 译文单栏充分利用宽度");
            Click(layoutWindow.ModeButtonSideBySide);
            layoutWindow.OpenDocument(Path.GetFullPath("tests/assets/selection-test.pdf"));
            Until(() => layoutWindow.OpenReadingButton.IsEnabled && layoutWindow.SourcePane.ResidentPageCount > 0 &&
                layoutWindow.StatusText.Text.Contains("已按导出成品重建", StringComparison.Ordinal), "成品 PDF 重建");
            check(layoutWindow.ZoomBox.SelectedItem == layoutWindow.FitItem &&
                layoutWindow.SourcePane.Viewport.ScrollableWidth < 2, "左右 PDF 默认按可视宽度缩放");
            Capture(layoutWindow, "classic-pdf");
            layoutWindow.ZoomBox.SelectedIndex = 3;
            Until(() => layoutWindow.SourcePane.ResidentPageCount > 0 &&
                layoutWindow.SourcePane.Viewport.ScrollableWidth > 100, "缩放后两栏实际刷新");
            before = fake.Requests.Count;
            layoutWindow.Close();

            var evidence = window.SelectedEvidence()!;
            var companion = new ReadingWindow(services);
            ShowHidden(companion);
            try
            {
                var paper = Path.Combine(Output, "comparison.md");
                File.WriteAllText(paper, "# Second article\n\nThe comparison paragraph.");
                Finish(companion.OpenCompanionAsync(paper, evidence));
                check(companion.PinnedPane.IsVisible && companion.PinSource.Text == evidence.Original &&
                    !companion.Snapshot().Notes.Any(), "跨文对读只固定文字，不自动添加笔记");
                companion.Paragraphs.SelectedIndex = 1;
                Click(companion.Pair);
                check(companion.Snapshot().Notes.Single().OtherPaper == evidence &&
                    companion.Inspector.ShowPeer.IsVisible, "跨文合并保留原段的独立出处");
                var export = ReadingNoteWriter.Write(companion.Snapshot());
                check(export.Contains("跨文对读") && export.Contains("legacy.md") && !export.Contains(Output),
                    "合并的笔记包含另一篇来源，隐藏绝对路径");
                check(fake.Requests.Count == before, "跨文对读不发送给模型");
                var file = Path.Combine(Output, "compare.qyread");
                Finish(companion.SaveToAsync(file));
                Finish(companion.OpenAsync(file));
                check(companion.Snapshot().Notes.Single().OtherPaper == evidence,
                    "跨文证据加密保存后仍可恢复");
            }
            finally { companion.CloseForExit(); }

            var pages = new DocumentPageView();
            var pageWindow = new Window { Content = pages, Width = 760, Height = 620 };
            ShowHidden(pageWindow);
            pages.PageNeeded += n => pages.SetPageBitmap(n,
                new DocumentBitmap(60, 80, 240, new byte[60 * 80 * 4], 0.1));
            pages.SetDocument(140, 600, 800);
            Settle();
            foreach (var target in new[] { 2, 17, 45, 113, 8, 130, 69 })
            {
                pages.ScrollToPage(target);
                Settle();
                check(pages.ResidentPageCount is > 0 and <= 3, "长文档滚动不累积已离屏位图");
                check(pages.VisiblePage == target, $"长文档定位到 {target}，实际 {pages.VisiblePage}，偏移 {pages.Viewport.VerticalOffset}");
            }
            pageWindow.Close();

            var offline = new ReadingWindow(services with { LocalOnly = true });
            ShowHidden(offline);
            var requestCount = fake.Requests.Count;
            try
            {
                Settle();
                check(offline.Home.LocalTools.IsVisible && !offline.Home.OnlineTools.IsVisible &&
                    !offline.SettingsButton.IsVisible, "本机模式仅显示离线入口");
                Capture(offline, "offline-home");
                Click(offline.Home.NoteExample);
                Until(() => !offline.Busy && offline.PageNotes.IsVisible && offline.PagePreview.Original.Source is not null,
                    "随包 PDF 点注示例");
                check(offline.PagePreview.Annotate.IsChecked == true, "原页示例直接进入点注");
                Click(offline.Brand);
                Click(offline.Home.ExampleButton);
                check(offline.LocalMode.IsVisible && !offline.TranslateMenu.IsVisible &&
                    !offline.Inspector.QuestionTab.IsVisible && !offline.Inspector.Translate.IsVisible,
                    "本机研读不显示模型操作");
                Finish(offline.TranslateAsync("Single"));
                offline.Current!.Question = "仅用于本机测试的问题";
                Finish(offline.AskAsync(offline.Current));
                check(fake.Requests.Count == requestCount, "即使配置过模型，离线快捷键也不发送请求");
                Capture(offline, "offline-sample");

                var longPaper = Path.Combine(Output, "study-long.md");
                File.WriteAllText(longPaper, "# Long study\n\n" + string.Join("\n\n",
                    Enumerable.Range(1, 1800).Select(i => $"Trial {i}. We compare accuracy and recall in the toy example.")));
                var indexing = offline.OpenAsync(longPaper);
                check(offline.WorkingOverlay.IsVisible && offline.Busy, "异步建立长文档索引");
                Finish(indexing);
                check(offline.Paragraphs.Items.Count == 1801 &&
                    Descendants<MathTextView>(offline.Paragraphs).Count() < 150,
                    "长文档只创建视口附近的阅读控件");
                offline.Search.Text = "Trial 1703.";
                Until(() => offline.Links.Items.Count == 1, "长文档全文检索");
                offline.Links.SelectedIndex = 0;
                Settle();
                check(offline.Current?.Anchor.Index == 1703, "检索跳转到第 1704 段");
                var anchored = offline.Snapshot();
                check(anchored.ViewportBlockId.Length > 0, "保存实际可视段落位置");
                var longFile = Path.Combine(Output, "study-long.qyread");
                Finish(offline.SaveToAsync(longFile));
                Finish(offline.OpenAsync(longFile));
                check(offline.Current?.Anchor.Index == 1703, "恢复长文档位置");
                check(fake.Requests.Count == requestCount, "长文档阅读与检索无模型请求");
            }
            finally { offline.CloseForExit(); }
            PageNoteChecks.Run(window, Output, check, Settle, Click, Finish, Until);
            check(fake.Requests.Count == requestCount, "原页点注及三种格式导出不发送给模型");
            ResearchWorkspaceChecks.Run(services, Output, check, Settle, Click, Finish, Until, theme);
            check(fake.Requests.Count == requestCount, "研究笔记、文献库、文献对比与导出无外部请求");
        }
        finally
        {
            window.CloseForExit();
            pump();
            theme(false);
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private static void ShowHidden(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -18000;
        window.Top = -18000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Show();
    }

    private static IEnumerable<ReadingIllustration> Images(DependencyObject parent)
        => Descendants<ReadingIllustration>(parent);

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T target) yield return target;
            else foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    internal static void Capture(Window window, string name)
    {
        Directory.CreateDirectory(Output);
        var root = window.AllowsTransparency ? window : (FrameworkElement)window.Content;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),
            (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(Path.Combine(Output, name + ".png"));
        png.Save(stream);
    }

    private sealed class LocalModel : ITranslationService
    {
        public List<string> Requests { get; } = [];
        internal TaskCompletionSource<TranslationResult>? Stream { get; set; }
        public Task<TranslationResult> TranslateAsync(string text, TranslationMode mode,
            TranslationServiceOptions options, IProgress<string>? progress, CancellationToken token)
        {
            lock (Requests) Requests.Add(text);
            if (Stream is { } pending)
            {
                progress?.Report("草稿");
                return pending.Task.WaitAsync(token);
            }
            return Task.FromResult(TranslationResult.Paragraph(options.SkipMathRepair
                ? "{\"answer\":\"第二个分类器的召回率更高。\",\"quote\":\"A second classifier\"}" : "本地测试译文"));
        }
        public Task<string> ConvertToLatexAsync(LatexConversionRequest request,
            TranslationServiceOptions options, CancellationToken token) => throw new NotSupportedException();
        public Task<ConnectionTestResult> TestConnectionAsync(TranslationServiceOptions options, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
