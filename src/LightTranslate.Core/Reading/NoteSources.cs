using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Reading;

/// <summary>相近位置只做提醒。允许同一证据用于不同研究问题。</summary>
public enum SourceMatch { None, Similar, Same }

public static class NoteSources
{
    public static SourceMatch Match(NoteItem first, NoteItem next)
    {
        if (next.Panels.Count > 0 || first.Panels.Count > 0)
        {
            if (next.Panels.Count > 0 && next.Panels.Count == first.Panels.Count &&
                first.Panels.Zip(next.Panels).All(pair => Match(pair.First, pair.Second) == SourceMatch.Same))
                return SourceMatch.Same;
            var left = first.Panels.Count > 0 ? first.Panels : [first];
            var right = next.Panels.Count > 0 ? next.Panels : [next];
            return left.Any(a => right.Any(b => Match(a,b) != SourceMatch.None)) ? SourceMatch.Similar : SourceMatch.None;
        }
        if (first.Paper == Guid.Empty || next.Paper != first.Paper) return SourceMatch.None;
        if (first.CropId.HasValue || next.CropId.HasValue)
        {
            if (first.CropId is null || next.CropId is null) return SourceMatch.None;
            if (first.CropId == next.CropId)
                return first.OriginBounds != null && next.OriginBounds != null && first.OriginBounds != next.OriginBounds
                    ? SourceMatch.Similar : SourceMatch.Same;
            if (first.OriginPage == 0 || first.OriginPage != next.OriginPage ||
                first.OriginBounds is not { } a || next.OriginBounds is not { } b || a.IsEmpty || b.IsEmpty)
                return SourceMatch.None;
            var overlap = ScreenRect.FromBounds(Math.Max(a.Left,b.Left), Math.Max(a.Top,b.Top),
                Math.Min(a.Right,b.Right), Math.Min(a.Bottom,b.Bottom)).Area;
            return overlap >= .70 * (a.Area + b.Area - overlap) ? SourceMatch.Similar : SourceMatch.None;
        }
        return first.Block.Length != 0 && first.Block == next.Block && next.Quote.Length > 0 &&
            string.Equals(first.Quote.Trim(), next.Quote.Trim(), StringComparison.Ordinal) ? SourceMatch.Same : SourceMatch.None;
    }

    public static string Kind(NoteItem item) => item.Panels.Count > 0 ? "图组" :
        item.OriginKind is { } type ? PageAnnotation.Description(type) : item.KindLabel;

    public static bool Contains(NoteItem item, string[] terms, bool includeBody = true)
    {
        if (terms.Length == 0) return true;
        var haystack = Kind(item) + " " + (includeBody ? item.SearchText : $"{item.Source} {item.Locator} {item.Title}");
        return terms.All(word => word switch
        {
            "图" or "插图" => item.Panels.Count > 0 || item.Markup?.Pictures.Count > 0 || item.OriginKind == AnnotationKind.Figure ||
                item.OriginKind is null && item.Image != null && item.Locator.Contains("插图"),
            "表" or "表格" => item.Table.Length > 0 || item.OriginKind == AnnotationKind.Table || item.Locator.Contains("表格"),
            "式" or "公式" => item.Kind == NoteElement.Formula || item.OriginKind == AnnotationKind.Equation ||
                item.Locator.Contains("公式") || Text.MathTextParser.HasDisplayFormula(item.Body) ||
                Text.MathTextParser.HasDisplayFormula(item.Translation),
            "字" or "字符" => item.OriginKind == AnnotationKind.Character || item.Locator.Contains("字符"),
            "批注" => item.Paper != Guid.Empty && (!string.IsNullOrWhiteSpace(item.Body) || item.Markup is { IsEmpty: false }),
            "手写" => item.Ink != null || item.Markup?.Pictures.Any(p => p.Strokes != null) == true,
            "引" or "原句" or "摘录" => item.Kind == NoteElement.Excerpt && item.Quote.Length > 0,
            "图表" => item.IsVisual || item.Markup?.Pictures.Count > 0 || item.Table.Length > 0,
            _ => haystack.Contains(word, StringComparison.OrdinalIgnoreCase)
        });
    }
}
