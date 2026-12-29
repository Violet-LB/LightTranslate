using System.Text;
using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Reading;

public sealed record MethodFigure(string Id, int Page, ScreenRect Bounds, string Label, DocumentBlock? Graphic,
    DocumentBlock? Caption, int Score, byte[]? Clip = null)
{
    public bool Inferred => Graphic == null && Clip == null && !Bounds.IsEmpty;
    public string Display => $"{Label}　·　第 {Page} 页" +
        (Caption is { } c ? "　" + ReadingGuide.Snippet(c.Text, length: 80) : "");
    public override string ToString() => Display;
}

public sealed record MethodPassage(int Id, string BlockId, int Page, int Number,
    string Section, string Source, string Translation, string Kind)
{
    public string Reference => $"第 {Page} 页 · 段 {Number}";
}

public sealed record MethodStep(string Title, string Question, string Answer,
    MethodPassage? Source, string Quote, DiagramLabel? Label = null);

public sealed record MethodLesson(string Overview, IReadOnlyList<MethodStep> Steps, string Talk = "",
    string Caution = "", bool Generated = false, bool WithImage = false, bool Teaching = false)
{
    public string ForNote(string label, bool includeTitle = true)
    {
        var text = new StringBuilder();
        if (includeTitle) text.AppendLine(label + (Generated ? " · 模型讲解，需核对" : Teaching ? " · 教学讲稿" : " · 原文导读"));
        if (Overview.Length > 0) text.AppendLine(Overview);
        foreach (var (step, index) in Steps.Select((step, index) => (step, index + 1)))
        {
            text.AppendLine().Append(index).Append(". ").AppendLine(step.Title);
            if (step.Label != null) text.Append("图中位置　").AppendLine(step.Label.Text);
            text.AppendLine(step.Question);
            if (step.Answer.Length > 0) text.AppendLine(step.Answer);
            if (step.Source is { } source && step.Quote.Length > 0)
                text.Append(source.Reference).Append("　“").Append(step.Quote).AppendLine("”");
            else if (Generated) text.AppendLine("未核对到对应原句。");
        }
        if (Talk.Length > 0) text.AppendLine().AppendLine(label == "论文方法" ? "完整复述" : "对图复述").AppendLine(Talk);
        if (Caution.Length > 0) text.AppendLine().AppendLine("需要核对").AppendLine(Caution);
        return text.ToString().Trim();
    }
}

/// <summary>围绕一张图建立本地导读。只使用正文，不读批注、草稿、书目或其他文档。</summary>
public sealed partial class MethodGuide
{
    private static Regex Pattern(string value) => new(value,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex FigureNumber = Pattern(
        @"^\s*(?:fig(?:ure)?\.?|图)\s*([SA]?\d{1,4}(?:\.\d+)*|[IVX]{1,5}\b)");
    private static readonly Regex Overview = Pattern(
        @"\b(?:overview|framework|architecture|workflow|pipeline|schematic|flowchart|building blocks?|model design|system design|data flow)\b|总体|总览|架构|框架|流程|结构图|方法概述");
    private static readonly Regex Mechanism = Pattern(
        @"\b(?:method|approach|propose[ds]?|algorithm|protocol|strateg(?:y|ies)|framework|modules?|components?|encoder|decoder|mechanism|training|inference)\b|方法|流程|模块|组件|机制|编码器|解码器|训练|推理阶段");
    private static readonly Regex Results = Pattern(
        @"\b(?:ablation|experiments?|evaluation|results?|comparison|efficacy|benchmark|accuracy|metrics?|scores?|distribution|analysis|training error|test error|validation error|learning curves?|error rates?)\b|消融|实验|评估|结果|对比|基准|分布");
    private static readonly Regex Later = Pattern(
        @"\b(?:references|bibliography|appendix|acknowledgments?|related work|supplementary)\b|参考文献|相关工作|致谢|附录");
    private static readonly Regex MethodSection = Pattern(
        @"\b(?:method(?:s|ology)?|material[s]? and methods|approach|framework|system|architectures?|procedure|protocol|model design|task formulation|training|inference|algorithm|mechanism|strateg(?:y|ies))\b|方法|设计|框架|流程|实验设置|训练|实现细节|模型结构");

    public MethodFigure? Figure { get; }
    public IReadOnlyList<MethodPassage> Sources { get; }
    public IReadOnlyList<DiagramLabel> Labels { get; }
    public MethodLesson Local { get; }

    private MethodGuide(MethodFigure? figure, MethodPassage[] sources, DiagramLabel[] labels, MethodLesson local)
    {
        Figure = figure;
        Sources = sources;
        Labels = labels;
        Local = local;
    }

    public static MethodFigure[] Figures(DocumentLayout layout)
    {
        var blocks = ReadingGuide.VisibleBlocks(layout);
        var images = blocks.Where(b => b.Kind == DocumentBlockKind.Figure &&
            b.SkipReason != ReadingGuide.PageImageReason && (layout.Kind == DocumentKind.Markdown ||
                b.Rect.Height >= 22 && b.Rect.Width >= 38)).ToArray();
        var captions = blocks.Where(b => b.Kind == DocumentBlockKind.FigureCaption).ToArray();
        var assignments = new Dictionary<string, DocumentBlock>();
        // 同页双图按横向对齐和垂直间距配对。一个图注与一个图框至多各用一次。
        var seen = new HashSet<string>();
        foreach (var pair in images.Join(captions, b => b.PageNumber, b => b.PageNumber,
            (image, caption) => (image, caption, cost: PairCost(image, caption, layout.Kind)))
            .Where(p => double.IsFinite(p.cost)).OrderBy(p => p.cost))
        {
            if (assignments.ContainsKey(pair.image.Id) || !seen.Add(pair.caption.Id)) continue;
            assignments[pair.image.Id] = pair.caption;
        }

        var choices = new List<MethodFigure>();
        foreach (var image in images)
        {
            var caption = assignments.GetValueOrDefault(image.Id);
            choices.Add(FigureChoice(image, caption));
        }
        // 纯矢量示意图可能只解析出图注，不拿旁边的图片代替。
        foreach (var caption in captions.Where(b => !seen.Contains(b.Id)))
        {
            var candidate = FigureChoice(null, caption);
            var inferred = CaptionRegion(layout, blocks, caption);
            if (!inferred.IsEmpty) candidate = candidate with { Bounds = inferred, Score = candidate.Score + 8 };
            choices.Add(candidate);
        }
        return choices.OrderByDescending(f => f.Score).ThenBy(f => f.Page).ToArray();
    }

    // 只有图注而没有图框时，仅寻找图注上方、同一栏内没有长正文的一段。
    // 此范围仅供预览和手工复核，不回写 PDF 的版面分析结果。
    private static ScreenRect CaptionRegion(DocumentLayout layout, IReadOnlyList<DocumentBlock> blocks, DocumentBlock caption)
    {
        var page = layout.Pages.FirstOrDefault(p => p.PageNumber == caption.PageNumber);
        var r = caption.Rect;
        if (layout.Kind != DocumentKind.Pdf || page == null || r.IsEmpty || page.Width <= 0 || page.Height <= 0) return default;
        var x0 = Math.Max(0, r.Left - 12);
        var x1 = Math.Min(page.Width, r.Right + 12);
        var center = page.Width / 2;
        if (r.Width < page.Width * .47 && (r.Right <= center || r.Left >= center))
        {
            var gutter = page.ColumnGutters.FirstOrDefault();
            if (r.Right <= center)
            {
                x0 = Math.Min(x0, page.Width * .065);
                x1 = !gutter.IsEmpty ? Math.Max(r.Right, gutter.Left) : center - 4;
            }
            else
            {
                x0 = !gutter.IsEmpty ? Math.Min(r.Left, gutter.Right) : center + 4;
                x1 = Math.Max(x1, page.Width * .935);
            }
        }
        var lower = r.Top - 1;
        var upper = Math.Max(page.Height * .027, lower - Math.Min(page.Height * .63, (x1 - x0) * 1.5));
        foreach (var b in blocks)
        {
            if (b.PageNumber != caption.PageNumber || b.Id == caption.Id || b.Rect.CenterY >= r.Top ||
                b.Rect.Right < x0 + 5 || b.Rect.Left > x1 - 5 || b.Rect.IsEmpty) continue;
            if (b.Kind is DocumentBlockKind.Heading or DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption ||
                b.Kind is DocumentBlockKind.Body or DocumentBlockKind.ListItem && b.Text.Length > 90)
                upper = Math.Max(upper, b.Rect.Bottom + 2);
        }
        if (lower - upper < 38 || x1 - x0 < 54) return default;
        return PageAnnotationPolicy.Clip(ScreenRect.FromBounds(x0, upper, x1, lower), page.Width, page.Height);
    }

    private static double PairCost(DocumentBlock image, DocumentBlock caption, DocumentKind kind)
    {
        if (kind == DocumentKind.Markdown)
            return Math.Abs(image.ReadingOrder - caption.ReadingOrder) == 1 ? 0 : double.PositiveInfinity;
        var a = image.Rect;
        var b = caption.Rect;
        if (a.IsEmpty || b.IsEmpty) return double.PositiveInfinity;
        var overlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        if (overlap < .32 * Math.Min(a.Width, b.Width)) return double.PositiveInfinity;
        var gap = Math.Max(0, Math.Max(b.Top - a.Bottom, a.Top - b.Bottom));
        if (gap > 68) return double.PositiveInfinity;
        return gap + Math.Abs(a.CenterX - b.CenterX) * .15 + (b.CenterY < a.CenterY ? 22 : 0);
    }

    private static MethodFigure FigureChoice(DocumentBlock? image, DocumentBlock? caption)
    {
        var source = image ?? caption!;
        var text = caption?.Text ?? "";
        var match = FigureNumber.Match(text);
        var name = match.Success ? "图 " + match.Groups[1].Value : "插图";
        var start = ReadingGuide.Snippet(text, length: 190);
        var score = (image != null ? 9 : 0) + (caption != null ? 3 : 0) +
            (Overview.IsMatch(start) ? 16 : 0) + (Mechanism.IsMatch(start) ? 7 : 0) -
            (Results.IsMatch(start) && !Overview.IsMatch(start) ? 8 : 0) -
            Math.Min(12, source.PageNumber / 2);
        return new(source.Id, source.PageNumber, image?.Rect ?? default, name, image, caption, score);
    }
}
