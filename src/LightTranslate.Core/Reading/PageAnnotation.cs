using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Reading;

public enum AnnotationKind { Figure, Table, Equation, Character, Passage, Area }

public sealed record PageAnnotation(
    Guid Id, int Page, ScreenRect Bounds, AnnotationKind Kind, string Label,
    string Quote, string Comment, byte[] Image)
{
    // 精确选文字的每行范围。旧笔记、整图与自由框选沿用 Bounds。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ScreenRect>? TextLines { get; init; }
    public bool IsMargin { get; init; }
    public string MarginTranslation { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MarginMarkup? Markup { get; init; }
    public string KindName => IsMargin ? "页边译注" : Description(Kind);
    public string Locator => $"第 {Page} 页";
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? KindName : Label;
    public static string Description(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Figure => "插图",
        AnnotationKind.Table => "表格",
        AnnotationKind.Equation => "公式",
        AnnotationKind.Character => "字符",
        AnnotationKind.Passage => "段落",
        _ => "框选"
    };
}

public static class PageAnnotationPolicy
{
    public static ScreenRect Clip(ScreenRect region, double width, double height) =>
        ScreenRect.FromBounds(Math.Clamp(region.Left, 0, width), Math.Clamp(region.Top, 0, height),
            Math.Clamp(region.Right, 0, width), Math.Clamp(region.Bottom, 0, height));

    public static ScreenRect Between(ScreenPoint a, ScreenPoint b, DocumentPageInfo page) =>
        Clip(ScreenRect.FromBounds(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
            Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), page.Width, page.Height);

    public static DocumentBlock? At(IEnumerable<DocumentBlock> blocks, ScreenPoint point)
    {
        var hit = new ScreenRect(point.X, point.Y, 0, 0);
        return blocks.Where(block => !block.Rect.IsEmpty && block.Rect.Contains(hit, 1.5))
            // 轴标和表格内小字不应挤掉完整图表。
            .OrderByDescending(block => block.Kind is DocumentBlockKind.Figure or DocumentBlockKind.Table &&
                string.IsNullOrWhiteSpace(block.Text))
            .ThenBy(block => block.Rect.Area)
            .FirstOrDefault();
    }

    public static AnnotationKind KindOf(DocumentBlockKind kind) => kind switch
    {
        DocumentBlockKind.Figure => AnnotationKind.Figure,
        DocumentBlockKind.Table => AnnotationKind.Table,
        DocumentBlockKind.Formula => AnnotationKind.Equation,
        _ => AnnotationKind.Passage
    };

    public static DocumentTextSpan? InlineAt(DocumentBlock block, ScreenPoint point)
    {
        var hit = new ScreenRect(point.X, point.Y, 0, 0);
        return block.Spans.Where(span => span.Kind == DocumentSpanKind.InlineFormula &&
                !span.Rect.IsEmpty && span.Rect.Contains(hit, 1))
            .MinBy(span => span.Rect.Area);
    }
}
