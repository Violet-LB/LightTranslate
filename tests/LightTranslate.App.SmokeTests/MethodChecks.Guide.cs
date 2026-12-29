using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LightTranslate.App;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Translation;

internal static partial class MethodChecks
{
    // 自写教学稿，明确使用模拟模型，不把示例或本机材料发送到外部。
    private sealed class Tutor : ITranslationService, IFigureCompletion
    {
        internal int Calls;
        internal string Payload = "";
        internal byte[]? Received;
        internal CancellationToken LastToken;
        internal TaskCompletionSource<TranslationResult>? Delayed;

        public Task<TranslationResult> TranslateAsync(string text, TranslationMode mode, TranslationServiceOptions options,
            IProgress<string>? progress, CancellationToken token)
        {
            LastToken = token;
            var content = Reply(text, null);
            return Delayed?.Task ?? Task.FromResult(TranslationResult.Paragraph(content));
        }

        public Task<string> ExplainFigureAsync(string text, byte[] png, TranslationServiceOptions options, CancellationToken token) =>
            Task.FromResult(Reply(text, png));

        private string Reply(string text, byte[]? png)
        {
            Calls++;
            Payload = text;
            Received = png;
            using var input = JsonDocument.Parse(text);
            var sources = input.RootElement.GetProperty("sources").EnumerateArray().ToArray();
            var labels = input.RootElement.GetProperty("labels").EnumerateArray().ToArray();
            object Step(string title, string question, string answer, string quote, string node)
            {
                var passage = sources.FirstOrDefault(e => e.GetProperty("text").GetString()!.Contains(quote));
                var at = labels.FirstOrDefault(e => e.GetProperty("text").GetString() == node);
                return new
                {
                    title, question, answer, quote,
                    source = passage.ValueKind == JsonValueKind.Object ? passage.GetProperty("id").GetInt32() : 0,
                    label = at.ValueKind == JsonValueKind.Object ? at.GetProperty("id").GetInt32() : 0
                };
            }
            return JsonSerializer.Serialize(new
            {
                overview = "先用两条路径把可能相关的段落找全，再对少量候选仔细排序。",
                steps = new[]
                {
                    Step("为什么要检索两次", "同一个问题，为什么要交给两个索引？",
                        "比如查找“漏检”。关键词检索容易找回含有原词的段落，语义检索有机会补上只写了“假阴性”的段落。两条路径并行，共享同一个问题。",
                        "a single query is sent to both indexes at once", "Query"),
                    Step("两路并行召回", "两个分支分别擅长什么？",
                        "上路查找相同的字词，下路比较表示之间的相似程度。每条路径各自产生一份有顺序的候选列表。箭头从同一处出发，其中一路无需等待另一路的结果。",
                        "the dense index may return a passage about false negatives", "Dense index"),
                    Step("把两份排名合成一份", "两路分数的尺度不同，怎么合并？",
                        "先按段落去重，再把名次换成可以相加的贡献值。示例中常数取 10。段落 A 只在一路排第一，得到 1/11。段落 B 在两路都排第二，得到 2/12，合并后 B 反而更靠前。",
                        "Rank fusion combines ordinal positions instead of adding incomparable raw scores.", "Rank fusion"),
                    Step("重排候选段落", "融合后还要细读什么？",
                        "重排器把问题和每条候选放在一起打分，输出最终顺序。融合决定哪些段落有机会进入精读，重排决定先展示哪一条。两路都漏掉的段落无法靠重排找回。",
                        "The reranker reads the query together with each shortlisted passage.", "Reranker"),
                    Step("如何验证每一步", "怎样把召回收益和排序收益分开？",
                        "在相同的候选数量上限下比较单路与双路的召回。然后固定同一份候选，比较重排前后的排序指标。这个教学例子提出了验证方案，没有报告实测增益。",
                        "keep the fused shortlist fixed and compare the order before and after reranking", "")
                },
                talk = "我会从图左边的问题开始。两条路径同时工作，分别看用词和语义。到了中间，我们把两个榜单按名次合并，因为原始分数没有统一尺度。最后，重排器只细读入围段落。它能改顺序，却救不回前面漏掉的候选。所以验证时要分开看覆盖率和排序质量。",
                caution = "常数和名次只用于演示。要证明方法有效，还需要相同预算下的对照实验。"
            });
        }

        public Task<string> ConvertToLatexAsync(LatexConversionRequest request, TranslationServiceOptions options,
            CancellationToken token) => throw new NotSupportedException();
        public Task<ConnectionTestResult> TestConnectionAsync(TranslationServiceOptions options,
            CancellationToken token) => throw new NotSupportedException();
    }

    private static ReadingWindow Reader(StudyLibrary library, Tutor model, Func<ApplicationSettings> settings, bool local = false)
    {
        var registry = new DocumentReaderRegistry();
        var options = new TranslationServiceOptions { Model = "教学模拟服务", ApiKey = "test-only" };
        var services = new ReadingServices(new DocumentTranslator(registry.Readers, model, () => options),
            registry.PageRenderer, new DocumentExportService([new MarkdownDocumentExporter()]),
            new ReadingAssistant(model, () => options, imageOptions: () => options with { Model = "教学图像服务" }),
            () => options, settings, () => 0, _ => { }, local, Library: library);
        return new ReadingWindow(services) { Width = 1450, Height = 870 };
    }

    private static void Guide(StudyLibrary library, Action<bool, string> check, Action pump, Action<bool> theme)
    {
        var model = new Tutor();
        var settings = new ApplicationSettings { LatexSendScreenshot = true };
        var w = Reader(library, model, () => settings);
        var g = w.Methods;
        void Settle() { pump(); w.UpdateLayout(); pump(); }
        try
        {
            Show(w, pump);
            var open = w.OpenAsync(Path.GetFullPath("assets/examples/Method-example.pdf"));
            Wait(() => open.IsCompleted && !w.Busy && w.MethodButton.IsVisible, pump);
            open.GetAwaiter().GetResult();
            var before = library.List().Count(i => i.IsNotebook);
            Click(w.MethodButton, pump);
            Wait(() => g.Ready, pump);
            Settle();
            check(g.Guide!.Figure is { Label: "图 1" } && g.Guide.Labels.Count > 8 &&
                model.Calls == 0 && g.Lesson?.Generated == false, "打开导读直接展示实际方法图和本地原句");
            check(g.Figures.Items.Count == 2 && g.Lesson!.Steps.Count > 4, "正文路线与图文路线均可用");
            ReadingWorkspaceChecks.Capture(w, "method-local");
            if (Environment.GetEnvironmentVariable("LIGHTTRANSLATE_GUIDE_OCR") == "1")
            {
                var pixels = MethodRoadmap.Png((System.Windows.Media.Imaging.BitmapSource)g.Diagram.Artwork.Source);
                var recognized = LightTranslate.Infrastructure.Ocr.TesseractOcrEngine.ReadDiagramLabels(pixels, default);
                Console.WriteLine("raster labels=" + recognized.Length);
                check(recognized.Any(l => l.Text.Contains("index", StringComparison.OrdinalIgnoreCase)) &&
                    recognized.All(l => l.FromOcr), "图内没有文字层时本机 OCR 返回带来源和位置的文字");
            }
            var dense = g.Guide.Labels.First(l => l.Text == "Dense index");
            var box = g.Diagram.Viewport.Bounds;
            var center = new Point(box.Left + dense.Box.CenterX * box.Width, box.Top + dense.Box.CenterY * box.Height);
            check(g.Diagram.DiagramAt(center)?.Id == dense.Id, "实际图内标签命中正确");
            g.Diagram.ZoomAt(center, 1.8);
            var enlarged = g.Diagram.Viewport.Bounds;
            var projected = new Point(enlarged.Left + dense.Box.CenterX * enlarged.Width,
                enlarged.Top + dense.Box.CenterY * enlarged.Height);
            check(g.Diagram.DiagramAt(projected)?.Id == dense.Id && Math.Abs(projected.X - center.X) < 1,
                "放大后命中重绘的同一节点，溢出方向保持鼠标锚点");
            g.Diagram.ZoomAt(center, .1);
            g.SelectNode(dense);
            Settle();
            check(g.NodeInfo.IsVisible && g.NodeName.Text == dense.Text && g.Diagram.Marked.IsVisible,
                "点击节点显示关联原句和定位框");
            check(library.List().Count(i => i.IsNotebook) == before, "预览不生成独立空笔记");
            Click(g.AskNode, pump);
            check(g.FocusQuestion.Text.Contains("Dense index") && model.Calls == 0, "追问只准备问题，尚未提交");
            Click(g.Generate, pump);
            check(g.ConfirmPanel.IsVisible && g.PayloadPreview.Text.Contains("Dense index") &&
                g.IncludeImage.IsChecked == false && model.Calls == 0, "先核对材料，默认不附图");
            Click(g.Send, pump);
            Wait(() => g.Lesson?.Generated == true, pump);
            check(model.Calls == 1 && model.Received == null && g.Lesson!.Steps.Count == 5,
                "文本讲解只请求一次，不附图片");
            g.Go(2);
            Settle();
            check(g.ActiveStep?.Source != null && g.ActiveStep.Label?.Text == "Rank fusion" &&
                g.Quote.Text.Contains("ordinal positions") && g.Diagram.Marked.IsVisible, "步骤对齐图中模块与原文真引句");
            g.Memo.Text = "如果直接把两个分数相加，量纲大的一路会支配结果。合并名次后，再比较入围段落。";
            Settle();
            Wait(() => g.SavedNotebook != null && g.SaveStatus.Text.Contains("已存入"), pump);
            ReadingWorkspaceChecks.Capture(w, "method-guide");
            Click(g.Pen, pump);
            var pad = g.Ink;
            check(pad.IsOpen && g.Diagram.IsVisible, "对图手写，两栏同时保留");
            DrawExample(pad);
            Settle();
            ReadingWorkspaceChecks.Capture(w, "method-ink");
            Click(pad.Done, pump);
            Wait(() => g.SavedNotebook != null, pump);
            check(g.Notes!.Items.Any(i => i.Body.Contains("量纲") && i.Ink != null) &&
                g.Notes.Items.Any(i => i.Image != null), "步骤、原图和手写独立存入笔记");
            Click(g.Practice, pump);
            check(g.Reveal.IsVisible && !g.Response.IsVisible && !g.Quote.IsVisible && !g.Memo.IsVisible &&
                g.Attempt.IsVisible && g.Attempt.Text.Length == 0, "复述时不提前展示回答、原句和个人笔记");
            g.Attempt.Text = "两路都排在前列的段落，合并后可能超过单路第一名。";
            check(!g.Memo.Text.Contains("超过单路"), "练习不会覆盖个人笔记");
            ReadingWorkspaceChecks.Capture(w, "method-practice");
            Click(g.Reveal, pump);
            check(g.Response.IsVisible && g.Answer.Text.Contains("1/11"), "讲完再揭晓");
            Click(g.AppendAttempt, pump);
            check(g.Memo.Text.Contains("超过单路") && g.Memo.Text.Contains("量纲") && g.Attempt.Text.Length == 0,
                "主动追加个人复述，旧笔记仍保留");
            Click(g.Practice, pump);
            g.Go(5);
            check(g.Answer.Text.Contains("两条路径"), "可以对照整图串讲");
            var target = Path.Combine(Output, "method-lesson.feishu.docx");
            var export = g.ExportAsync(target);
            Wait(() => export.IsCompleted, pump);
            export.GetAwaiter().GetResult();
            using (var zip = ZipFile.OpenRead(target))
            {
                using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
                var text = reader.ReadToEnd();
                check(text.Contains("量纲") && text.Contains("串讲") && text.Contains("第 1 页") &&
                    zip.Entries.Count(e => e.FullName.StartsWith("word/media/")) >= 2, "独立飞书稿含讲解、来源、图片、笔迹和个人文字");
            }
            Click(g.Generate, pump);
            Click(g.IncludeImage, pump);
            settings = settings with { LatexSendScreenshot = false };
            Click(g.Send, pump);
            check(model.Calls == 1 && g.ConfirmPanel.IsVisible && g.IncludeImage.IsChecked == false,
                "确认前撤回图片权限阻止请求");
            Click(g.Send, pump);
            check(model.Calls == 2 && !model.Payload.Contains("量纲"), "个人笔记不会进入讲解材料");
            settings = settings with { LatexSendScreenshot = true };
            Click(g.Generate, pump);
            Click(g.IncludeImage, pump);
            Click(g.Send, pump);
            check(model.Calls == 3 && model.Received?.Length > 800 && g.Lesson?.WithImage == true, "明确附图后仅发送本图");
            var waiting = model.Delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(g.Generate, pump);
            Click(g.Send, pump);
            Click(g.Pen, pump);
            waiting.SetResult(TranslationResult.Paragraph(
                """{"overview":"切换提示","steps":[{"title":"稍后查看","answer":"不要中断手写"}]}"""));
            Wait(() => g.Generate.Content?.ToString() == "查看讲解", pump);
            check(g.Ink.IsOpen && g.ActiveStep?.Title != "稍后查看", "模型回复就绪也不会中断正在进行的手写");
            Click(g.Ink.Done, pump);
            Click(g.Generate, pump);
            check(g.ActiveStep?.Title == "稍后查看", "主动切换到已经返回的讲解");
            var pending = model.Delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(g.Generate, pump);
            Click(g.Send, pump);
            var request = model.LastToken;
            g.Figures.SelectedIndex = g.Figures.Items.Count - 1;
            Wait(() => g.Ready && g.Guide?.Figure == null, pump);
            pending.SetResult(TranslationResult.Paragraph("{}"));
            Settle();
            check(request.IsCancellationRequested && g.Lesson?.Generated == false &&
                g.Diagram.Artwork.Source != null && g.IncludeImage.IsChecked == false, "切换到正文路线取消旧请求");
            model.Delayed = null;
            theme(true);
            w.Width = 900;
            w.Height = 610;
            Settle();
            ReadingWorkspaceChecks.Capture(w, "method-roadmap-narrow");
            check(g.Pen.IsVisible && g.Generate.IsVisible && g.StepTitle.IsVisible && g.Diagram.ActualWidth > 350,
                "窄屏深色主题仍能边看边写");
            theme(false);
            var id = g.SavedNotebook!.Id;
            Click(g.Back, pump);
            check(!g.IsOpen && library.Load(id).Notebook!.Items.Any(i => i.Ink != null), "关掉论文导读后独立笔记可读");
            var lastCalls = model.Calls;
            Click(w.MethodButton, pump);
            Wait(() => g.Ready, pump);
            check(g.Lesson?.Generated == true && g.ActiveStep?.Title.Contains("合成一份") == true &&
                g.Memo.Text.Contains("量纲") && g.PenTitle.Text == "继续手写" && model.Calls == lastCalls,
                "重新比对来源并回到有手写的上次讲解，不再请求模型");
            check(g.SavedNotebook?.Id == id && g.Notes!.Items.Any(i => i.Body.Contains("量纲")), "重开同一篇论文接续原来的独立笔记");
            Click(g.Back, pump);
            check(library.List().Count(i => i.IsNotebook) == before + 1, "反复打开不新增笔记副本");
        }
        finally { w.CloseForExit(); pump(); }
    }

    private static void Click(CheckBox target, Action pump)
    {
        if (!target.IsVisible || !target.IsEnabled) throw new InvalidOperationException("选项不可用 " + target.Name);
        target.IsChecked = target.IsChecked != true;
        target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        pump();
    }

    private static void DrawExample(HandwritingPad pad)
    {
        Ink(pad, new(88, 116), new(126, 56), new(161, 119));
        Ink(pad, new(98, 97), new(147, 92));
        Ink(pad, new(193, 77), new(198, 78));
        Ink(pad, new(193, 110), new(198, 110));
        Ink(pad, new(291, 46), new(309, 32), new(309, 73));
        Ink(pad, new(234, 94), new(386, 88));
        Ink(pad, new(252, 117), new(274, 106), new(272, 153));
        Ink(pad, new(298, 113), new(313, 106), new(315, 154));
        pad.Red.IsChecked = true;
        Ink(pad, new(440, 65), new(395, 88), new(437, 109));
        pad.Pen.IsChecked = true;
        Ink(pad, new(557, 48), new(577, 31), new(602, 40), new(601, 55), new(565, 73), new(611, 69));
        Ink(pad, new(509, 94), new(657, 91));
        Ink(pad, new(543, 116), new(560, 105), new(559, 155));
        Ink(pad, new(581, 118), new(596, 107), new(614, 118), new(601, 135), new(582, 151), new(627, 151));
        Ink(pad, new(708, 82), new(743, 81));
        Ink(pad, new(707, 101), new(745, 100));
        Ink(pad, new(827, 51), new(820, 133));
        Ink(pad, new(826, 55), new(862, 51), new(875, 67), new(862, 84), new(828, 91),
            new(866, 90), new(883, 112), new(871, 131), new(822, 133));
        pad.Red.IsChecked = true;
        Ink(pad, new(515, 172), new(571, 169), new(612, 171), new(653, 167));
    }
}
