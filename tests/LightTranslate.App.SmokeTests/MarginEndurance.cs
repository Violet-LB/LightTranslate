using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;

internal static class MarginEndurance
{
    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr process, int flag);

    // 独立运行。只使用仓库教学论文、内存剪贴板对象与新建的隔离文献库。
    internal static void Run(Action<bool, string> check, Action pump, Action<bool> theme, int minutes)
    {
        if (minutes is < 1 or > 240) throw new ArgumentOutOfRangeException(nameof(minutes));
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root = Path.GetFullPath("artifacts/reading-qa/endurance/" + Guid.NewGuid().ToString("N"));
        var library = new StudyLibrary(root);
        var model = new MarginChecks.OfflineModel();
        var registry = new DocumentReaderRegistry();
        var options = new TranslationServiceOptions { ApiKey = "fake-only", Model = "测试" };
        var services = new ReadingServices(new DocumentTranslator(registry.Readers, model, () => options),
            registry.PageRenderer, new DocumentExportService([new MarkdownDocumentExporter()]),
            new ReadingAssistant(model, () => options), () => options, () => new(), () => 0, _ => { }, Library: library);
        var w = new ReadingWindow(services)
        {
            Width = 1440,
            Height = 900,
            Left = -18000,
            Top = -18000,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false
        };
        var m = w.Margins;
        var started = Stopwatch.StartNew();
        var rounds = 0;
        var transitions = 0;
        var reopens = 0;
        var edits = 0;
        var checkpoints = 0;
        var pictures = 0;
        var scrolls = 0;
        var transfers = 0;
        var discarded = new List<WeakReference>();
        using var process = Process.GetCurrentProcess();
        var latency = new List<double>();
        void Settle() { pump(); w.UpdateLayout(); pump(); }
        void Wait(Func<bool> condition, string what, int timeout = 20000)
        {
            var sw = Stopwatch.StartNew();
            while (!condition() && sw.ElapsedMilliseconds < timeout) { pump(); Thread.Sleep(30); }
            Settle();
            check(condition(), $"轮次 {rounds} {what}，{w.DocMeta.Text}，{w.Status.Text}");
        }
        void Finish(Task task)
        {
            Wait(() => task.IsCompleted, "等待本机操作");
            task.GetAwaiter().GetResult();
        }
        void Next(int page)
        {
            var sw = Stopwatch.StartNew();
            w.MarginPage(page);
            Wait(() => m.CurrentPage == page && !w.Busy && m.Original.Source != null && m.TextLayer.Rows.Count > 0,
                $"显示第 {page} 页");
            transitions++;
            latency.Add(sw.Elapsed.TotalMilliseconds);
        }
        void Report(string step)
        {
            if (rounds > 0 && (rounds % 100 == 0 || step == "complete"))
            {
                // 只在测试进程抽样。观察已经退出的 FlowDocument 是否被界面长期引用。
                Settle();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Settle();
                GC.Collect();
                discarded.RemoveAll(reference => !reference.IsAlive);
                Console.WriteLine($"GC cycles={rounds} managed={GC.GetTotalMemory(false) >> 20}MB oldDocs={discarded.Count}");
            }
            process.Refresh();
            var elapsed = started.Elapsed;
            var ordered = latency.Order().ToArray();
            var p50 = ordered.Length == 0 ? 0 : ordered[ordered.Length / 2];
            var p95 = ordered.Length == 0 ? 0 : ordered[(int)(ordered.Length * .95)];
            Console.WriteLine($"{DateTime.UtcNow:O} {step} elapsed={elapsed.TotalSeconds:f1}s cycles={rounds} " +
                $"pages={transitions} edits={edits} images={pictures} reopens={reopens} checks={checkpoints} zooms={scrolls} " +
                $"p50={p50:f1} p95={p95:f1} cpu={process.TotalProcessorTime.TotalSeconds:f2} " +
                $"rss={process.WorkingSet64 >> 20}MB peak={process.PeakWorkingSet64 >> 20}MB " +
                $"managed={GC.GetTotalMemory(false) >> 20}MB gdi={GetGuiResources(process.Handle, 0)} user={GetGuiResources(process.Handle, 1)} " +
                $"transfers={transfers} model={model.Sources.Count}");
        }
        try
        {
            theme(false);
            w.Show();
            Settle();
            Finish(w.OpenAsync(Path.GetFullPath("tests/assets/paper-margins.pdf")));
            var doc = w.Snapshot();
            var figure = doc.Layout.Blocks.Single(b => b.Kind == DocumentBlockKind.Figure);
            var shot = new PdfAnnotationService(registry.PageRenderer)
                .CaptureAsync(doc.Layout, 1, figure.Rect, AnnotationKind.Figure, "", default);
            Finish(shot);
            var anchors = doc.Layout.Blocks.Where(b => b.Kind == DocumentBlockKind.Body && b.Text.Length > 110)
                .GroupBy(b => b.PageNumber).SelectMany(g => g.Take(3)).ToArray();
            check(anchors.Length >= 5, "足够的测试段落");
            var layout = doc.Layout.WithBlocks(anchors.Select(b => b with
            {
                Translation = @"设 $x_i$ 为第 $i$ 个样本。$$\mathcal{L}=-\sum_{i=1}^{n}y_i\log p_i$$保留对应的原始计数。",
                Status = DocumentBlockStatus.Done
            }));
            Finish(w.LoadTransferredAsync(doc with { Layout = layout, Appearance = new() { PdfMargins = true } }));
            Wait(() => m.Original.Source != null && m.IsVisible, "初始化");
            var expected = new Dictionary<string, (string Text, MarginColor Color, Guid Image)>();
            Report("start");
            while (started.Elapsed.TotalMinutes < minutes || rounds == 0)
            {
                var anchor = anchors[rounds % anchors.Length];
                Next(anchor.PageNumber);
                w.Width = new[] { 1440, 855, 1200, 1620, 1030, 1155, 930 }[rounds % 7];
                w.Height = new[] { 920, 590, 780, 960, 700 }[rounds % 5];
                if (rounds % 10 == 0) theme(rounds % 20 == 10);
                m.LayoutMode.SelectedIndex = rounds % 4;
                m.ZoomTo("Width");
                Settle();
                m.SelectAt(new(anchor.Rect.CenterX, anchor.Rect.CenterY));
                Settle();
                check(m.Selected?.Key == anchor.Id, "选中正确段落 " + anchor.Id);
                var tools = m.NoteTools;
                if (expected.TryGetValue(anchor.Id, out var old))
                {
                    check(m.Comment.Text == old.Text && tools.Value.Color == old.Color &&
                        tools.Value.Pictures.Single().Id == old.Image, "上次图文与颜色");
                }
                else check(m.Comment.Text == "" && tools.Value.IsEmpty, "新卡片不能带入先前笔记");
                check(m.Translated.RenderedFormulaCount == 3 && m.Translated.FallbackFormulaCount == 0,
                    "页边公式数量");
                discarded.Add(new WeakReference(m.Translated.Document));
                var color = (MarginColor)(rounds % 5 + 1);
                var marker = (MarginSymbol)(rounds % 3 + 1);
                var data = new DataObject();
                data.SetData("PNG", new MemoryStream(shot.Result.Image, false));
                check(tools.TryPaste(true, data), "粘贴图片");
                Finish(tools.Import);
                var picture = tools.Value.Pictures.Last() with { Caption = $"独立图注 {rounds}" };
                pictures++;
                check(tools.Change(tools.Value with { Color = color, Symbol = marker, Pictures = [picture] }), "更换配图与标记");
                if (rounds % 4 == 2)
                {
                    tools.Remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    tools.Restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    check(tools.Value.Pictures.Single().Id == picture.Id, "还原图片不改变标识");
                }
                m.Comment.Text = $"轮次 {rounds}，比较召回率。";
                m.Comment.AppendText(@" $R = \frac{TP}{TP+FN}$");
                m.Comment.AppendText(" 页码 " + anchor.PageNumber);
                edits += 3;
                expected[anchor.Id] = (m.Comment.Text, color, picture.Id);
                Wait(() => m.NoteMath.RenderedFormulaCount == 1, "手写旁的数学预览");
                var width = m.Paper.Width;
                m.ZoomTo("More");
                Settle();
                m.ZoomTo("Less");
                Settle();
                scrolls++;
                check(Math.Abs(m.Paper.Width - width) <= 2 && m.CurrentPage == anchor.PageNumber, "缩放往返不应换页");
                // 覆盖定时保存及异步存档时继续编辑两条路径。
                if (rounds % 5 == 1)
                {
                    var first = w.CommitAsync();
                    m.Comment.AppendText(" 补记");
                    edits++;
                    expected[anchor.Id] = (m.Comment.Text, color, picture.Id);
                    Finish(first);
                }
                Next(anchor.PageNumber % doc.Layout.PageCount + 1);
                Wait(() => w.DocMeta.Text.Contains("已存入文献库", StringComparison.Ordinal), "自动保存", 16000);
                var entry = w.CurrentItem!;
                var snapshot = library.Load(entry.Id).Paper!;
                checkpoints++;
                check(snapshot.Notes.Count == expected.Count && snapshot.Annotations.Count == 0, "笔记计数与图文一致");
                foreach (var note in snapshot.Notes)
                {
                    var actual = expected[note.BlockId];
                    check(note.Comment == actual.Text && note.Markup?.Color == actual.Color &&
                        note.Markup.Pictures.Single().Id == actual.Image, "已加密数据和编辑结果一致");
                }
                if (rounds % 10 == 9)
                {
                    Finish(w.OpenLibraryAsync(new LibraryMatch(entry, "")));
                    Wait(() => m.IsVisible && m.Original.Source != null, "从文献库重开");
                    reopens++;
                    check(w.Snapshot().Notes.Count == expected.Count, "重开不丢失");
                }
                if (rounds % 20 == 19)
                {
                    var file = Path.Combine(root, "roundtrip.qyread");
                    Finish(ReadingFile.SaveAsync(file, snapshot, default));
                    var opened = ReadingFile.LoadAsync(file, default);
                    Finish(opened);
                    check(opened.Result.Version == 2 && opened.Result.Notes.Count == expected.Count &&
                        opened.Result.Notes.All(n => n.Markup?.Pictures.Single().Id == expected[n.BlockId].Image),
                        "手动存档往返");
                    transfers++;
                    m.NoteIndex.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Settle();
                    check(w.Links.Items.Count == expected.Count && w.FilterNotes.IsChecked == true, "入口笔记总数");
                    m.Outline.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Settle();
                }
                check(model.Sources.Count == 0, "操作不会请求翻译");
                rounds++;
                if (rounds == 1 || rounds % 10 == 0) Report("progress");
            }
            Report("complete");
        }
        catch { Report("failed"); throw; }
        finally
        {
            w.CloseForExit();
            pump();
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
