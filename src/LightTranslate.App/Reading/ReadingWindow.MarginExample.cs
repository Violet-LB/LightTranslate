using System.IO;
using System.Windows.Ink;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    // 自写的混淆矩阵教学 PDF。只为随包例子预置译文和可擦除笔迹，不在同名的用户论文上附加内容。
    internal async Task ShowMarginExampleAsync()
    {
        if (Busy || !CanReplace()) return;
        var path = Path.Combine(AppContext.BaseDirectory, "examples", "Margins-example.pdf");
        await FileOperation("正在打开页边笔记示例…", async token =>
        {
            var input = await _services.Translator.ReadAsync(path, token);
            if (input.Layout is not { } layout) throw new InvalidDataException("未找到完整的页边笔记示例。");
            var first = layout.Blocks.Where(b => b.PageNumber == 1).ToArray();
            var caption = first.Single(b => b.Kind == DocumentBlockKind.FigureCaption);
            var method = first.First(b => b.Text.StartsWith("Recall is the fraction", StringComparison.Ordinal));
            var plot = first.Single(b => b.Kind == DocumentBlockKind.Figure);
            var image = await new PdfAnnotationService(_services.Renderer)
                .CaptureAsync(layout, 1, plot.Rect, AnnotationKind.Figure, "", token);
            var source = NoteThumbnail.Read(image.Image, MarginPicture.MaxSide, MarginPicture.MaxSide);
            var original = new MarginPicture(Guid.NewGuid(), image.Image);
            var pen = new DrawingAttributes
            {
                Color = System.Windows.Media.Color.FromRgb(202, 64, 46),
                Width = 5.5,
                Height = 5.5,
                FitToCurve = false,
                IgnorePressure = true
            };
            var h = 1440d * source.PixelHeight / source.PixelWidth;
            var ink = new StrokeCollection
            {
                MarginSketchWindow.MakeShape("Ellipse", new(1068, h * .69), new(1238, h * .84), pen),
                MarginSketchWindow.MakeShape("Arrow", new(920, h * .56), new(1070, h * .714), pen)
            };
            var marked = MarginSketchWindow.Render(original, source, ink, "模型 B 找出 10 个正例中的 8 个。");
            var page = layout.WithBlocks([
                caption with
                {
                    Translation = "图 1　两个模型的准确率相同，召回率却不同。上图比较准确率，下图比较各模型检出的正例比例。",
                    Status = DocumentBlockStatus.Done
                },
                method with
                {
                    Translation = "召回率表示实际正例中有多少被模型检出。分母是真正例与假负例之和。\n" +
                        @"$$R=\frac{\mathrm{TP}}{\mathrm{TP}+\mathrm{FN}}$$" +
                        "\n精确率的分母则是模型预测的正例数。若模型从未预测正例，报告精确率时就需格外谨慎。",
                    Status = DocumentBlockStatus.Done
                }
            ]);
            var demo = new ReadingSnapshot
            {
                Layout = page,
                IsExample = true,
                CurrentBlockId = caption.Id,
                SourceDigest = await ReadingFile.DigestAsync(path, token),
                Appearance = new ReadingAppearance { PdfMargins = true, MarginSides = MarginSides.Auto },
                LeftMargins = new Dictionary<string, bool> { [method.Id] = true },
                MarginPositions = new Dictionary<string, double> { [caption.Id] = .15, [method.Id] = .15 },
                ExpandedMargins = [method.Id],
                Notes =
                [
                    new ReadingNote(method.Id, "方法", @"代入模型 B 的计数可得 $R_B=\frac{8}{8+2}=80\%$。")
                    { Markup = new() { Color = MarginColor.Teal, Symbol = MarginSymbol.Star } },
                    new ReadingNote(caption.Id, "疑问", "两个模型都错了 10 次。哪些错误是漏检？")
                    { Markup = new() { Color = MarginColor.Coral, Symbol = MarginSymbol.Question, Pictures = [marked] } }
                ]
            };
            token.ThrowIfCancellationRequested();
            await IndexAsync(demo, "", true, token);
            Notify("本机教学示例，数据为模拟值。点配图可修改笔迹，在笔记里按 Ctrl+V 可继续粘图。");
        });
    }
}
