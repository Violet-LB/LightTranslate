using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;

internal static class MarginLayoutChecks
{
    internal static void Run(Action<bool, string> check, Action pump, Action<bool> theme)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        theme(false);
        var model = new MarginChecks.OfflineModel();
        var registry = new DocumentReaderRegistry();
        var options = new TranslationServiceOptions { ApiKey = "fake-only", Model = "本地演示" };
        var root = Path.GetFullPath("artifacts/reading-qa/layout/" + Guid.NewGuid().ToString("N"));
        var services = new ReadingServices(new DocumentTranslator(registry.Readers, model, () => options),
            registry.PageRenderer, new DocumentExportService([new MarkdownDocumentExporter()]),
            new ReadingAssistant(model, () => options), () => options, () => new(), () => 0, _ => { },
            Library: new StudyLibrary(root));
        var w = new ReadingWindow(services)
        {
            Width = 1450,
            Height = 950,
            Left = -20000,
            Top = -20000,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        var m = w.Margins;
        var issues = new Dictionary<string, int>();
        int states = 0;
        string state = "";
        void Settle() { pump(); w.UpdateLayout(); pump(); w.UpdateLayout(); }
        void Wait(Func<bool> ready)
        {
            var sw = Stopwatch.StartNew();
            while (!ready() && sw.Elapsed.TotalSeconds < 25) { pump(); Thread.Sleep(10); }
            check(ready(), "等待页面就绪");
            Settle();
        }
        void Finish(Task task) { Wait(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
        void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Settle(); }
        void Report(string kind, string message)
        {
            if (issues.TryAdd(kind, 0))
            {
                Console.WriteLine($"{state} {kind} {message}");
                if (issues.Count <= 12) ReadingWorkspaceChecks.Capture(w, "failure-" + kind);
            }
            issues[kind]++;
        }
        void Inside(FrameworkElement element, FrameworkElement rootElement, string name, double minWidth = 1)
        {
            if (!element.IsVisible) return;
            var pos = element.TranslatePoint(new Point(), rootElement);
            var end = pos.X + element.ActualWidth;
            if (pos.X < -1 || end > rootElement.ActualWidth + 1 || element.ActualWidth < minWidth)
                Report(name, $"x={pos.X} width={element.ActualWidth} parent={rootElement.ActualWidth}");
        }
        try
        {
            w.Show();
            Settle();
            Finish(w.OpenAsync(Path.GetFullPath("tests/assets/paper-margins.pdf")));
            var doc = w.Snapshot();
            var figure = doc.Layout.Blocks.Single(b => b.Kind == DocumentBlockKind.Figure);
            var crop = new PdfAnnotationService(registry.PageRenderer)
                .CaptureAsync(doc.Layout, 1, figure.Rect, AnnotationKind.Figure, "", default);
            Finish(crop);
            var lead = doc.Layout.Blocks.Single(b => b.Kind == DocumentBlockKind.Abstract);
            var source = doc.Layout.Blocks.Where(b => b.PageNumber == 1 &&
                b.Kind is DocumentBlockKind.Body or DocumentBlockKind.FigureCaption or DocumentBlockKind.Abstract).ToArray();
            var layout = doc.Layout.WithBlocks(source.Select((b, i) => b with
            {
                Translation = b.Id == lead.Id ? "设 $p_i$ 表示预测概率。\n$$" + FormulaDiagnostics.Cases.Last() + "$$\n保留每个变量的含义。" :
                    $"第 {i + 1} 项数据含有一个公式 " + @"$F_1=\frac{2 P R}{P + R}$，请检查分母。",
                Status = DocumentBlockStatus.Done
            }));
            var picture = new MarginPicture(Guid.NewGuid(), crop.Result.Image, "对比两个分母的定义");
            var note = new ReadingNote(lead.Id, "证据", @"不同阈值的精确率和召回率均须核对。$R = \frac{TP}{TP+FN}$")
            {
                Markup = new()
                {
                    Symbol = MarginSymbol.Check,
                    Color = MarginColor.Violet,
                    Pictures = [picture, picture with { Id = Guid.NewGuid() }]
                }
            };
            Finish(w.LoadTransferredAsync(doc with
            {
                Layout = layout,
                Notes = [note],
                Appearance = new() { PdfMargins = true },
                CurrentBlockId = lead.Id,
                MarginPositions = new Dictionary<string, double> { [lead.Id] = .18 }
            }));
            Wait(() => m.IsVisible && m.Original.Source != null && m.TextLayer.Rows.Count > 3);
            m.SelectAt(new(lead.Rect.CenterX, lead.Rect.CenterY));
            Settle();
            foreach (var nav in new[] { false, true })
            {
                if (nav) { Click(m.NoteIndex); Settle(); }
                foreach (var width in new[] { 880, 910, 960, 994, 1024, 1100, 1135, 1165, 1200, 1280, 1366, 1440, 1600, 1920 })
                {
                    w.Width = width;
                    Settle();
                    foreach (var height in new[] { 570, 710, 920 })
                    {
                        w.Height = height;
                        Settle();
                        foreach (var side in new[] { 0, 1, 2, 3 })
                        {
                            m.LayoutMode.SelectedIndex = side;
                            Settle();
                            foreach (var action in new[] { "Width", "More", "Page" })
                            {
                                state = $"{width}x{height} nav={nav} side={side} mode={action}";
                                m.ZoomTo(action);
                                Settle();
                                states++;
                                if (m.CurrentPage != 1 || m.Selected?.Key != lead.Id)
                                {
                                    Report("lost-selection", m.CurrentPage.ToString());
                                    w.MarginPage(1);
                                    Wait(() => m.CurrentPage == 1 && m.Original.Source != null);
                                    m.SelectAt(new(lead.Rect.CenterX, lead.Rect.CenterY));
                                    Settle();
                                }
                                var toolbar = m.MarginTools.Children.OfType<FrameworkElement>()
                                    .Where(c => c.IsVisible && c is Button or TextBox or CheckBox or ComboBox).ToArray();
                                foreach (var button in toolbar) Inside(button, m.MarginTools, "toolbar-" + button.Name, 18);
                                foreach (var b in new[] { m.Copy, m.SwitchLane, m.StayOpen, m.Align, m.Dismiss, m.CardMenu,
                                    m.Write, m.Collect, m.Translate, m.ShowExcerpt })
                                    Inside(b, m.Note, "card-" + b.Name, 18);
                                foreach (var b in m.NoteTools.Marks.Children.OfType<Button>())
                                    Inside(b, m.NoteTools, "swatch", 18);
                                foreach (var b in new[] { m.NoteTools.PasteImage, m.NoteTools.Sketch,
                                    m.NoteTools.FromFile, m.NoteTools.Remove, m.NoteTools.Edit })
                                    Inside(b, m.NoteTools, "note-" + b.Name, 16);
                                Inside(m.NameLine, m.Note, "name", 46);
                                if (!m.StayOpen.IsVisible && !m.CardMenu.IsVisible) Report("pin-missing", "没有固定入口");
                                Inside(m.Note, m.Sheet, "lane", 170);
                                if (m.NoteScroll.ScrollableWidth > 1) Report("note-scroll", m.NoteScroll.ScrollableWidth.ToString());
                                if (m.Translated.FallbackFormulaCount > 0 || m.Translated.RenderedFormulaCount != 2)
                                    Report("math", m.Translated.Text);
                                var cards = m.Others.Children.OfType<Button>().Cast<FrameworkElement>().Append(m.Note).ToArray();
                                var bounds = cards.Select(b => new Rect(b.TranslatePoint(new Point(), m.Sheet), b.RenderSize)).ToArray();
                                for (int a = 0; a < bounds.Length; a++)
                                    for (int b = a + 1; b < bounds.Length; b++)
                                    {
                                        var overlap = Rect.Intersect(bounds[a], bounds[b]);
                                        if (overlap.Width > 2 && overlap.Height > 2) Report("overlap", $"{a} {b} {overlap}");
                                    }
                                if (w.Navigation.IsVisible && w.Links.ActualHeight < 100)
                                    Report("list-size", w.Links.ActualHeight.ToString());
                                if (width == 880 && height == 570 && side == 1 && action == "Width" && nav)
                                    ReadingWorkspaceChecks.Capture(w, "matrix-small");
                            }
                        }
                    }
                    Console.WriteLine($"width={width} nav={nav} states={states} violations={issues.Values.Sum()}");
                }
            }
            Console.WriteLine("totals " + string.Join(" ", issues.Select(p => $"{p.Key}={p.Value}")));
            check(states == 1008 && model.Sources.Count == 0 && issues.Count == 0, "尺寸矩阵检查");
        }
        finally
        {
            w.CloseForExit(); pump();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }
}
