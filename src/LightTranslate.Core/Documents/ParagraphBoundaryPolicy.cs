using System.Text.RegularExpressions;

namespace LightTranslate.Core.Documents;

/// <summary>处理学术 PDF 中没有段间距、仅以首行缩进分段的连续正文。不依赖图像模型。</summary>
public static class ParagraphBoundaryPolicy
{
    private static readonly Regex Reference = new(@"^\[\d{1,4}\]\s+[A-Z]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex NumberedHeading = new(@"^(?:\d+(?:\.\d+)*\.?|[IVX]+\.)\s+[A-Z\u4e00-\u9fff]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static IReadOnlyList<int> Starts(IReadOnlyList<DocumentTextLine> lines)
    {
        if (lines.Count < 3 || DocumentCaptionPolicy.HasFigurePrefix(lines[0].Text) ||
            DocumentCaptionPolicy.HasTablePrefix(lines[0].Text) || lines[0].Style.Monospace) return [];
        var left = lines.Select(line => line.Rect.Left).Order().ElementAt(lines.Count / 4);
        var right = lines.Select(line => line.Rect.Right).Order().ElementAt(lines.Count * 3 / 4);
        var size = lines.Select(line => line.Style.FontSize).Order().ElementAt(lines.Count / 2);
        if (size < 4 || right - left < 10 * size) return [];
        var starts = new List<int>();
        var list = lines.Count(line => Reference.IsMatch(line.Text.Trim())) >= 2;
        for (var i = 1; i < lines.Count; i++)
        {
            var previous = lines[i - 1];
            var current = lines[i];
            var text = current.Text.Trim();
            if (text.Length == 0 || current.Style.Monospace || current.PageNumber != previous.PageNumber) continue;
            if (list && Reference.IsMatch(text))
            {
                starts.Add(i);
                continue;
            }
            var level = current.Style.Bold || current.Style.FontSize > 1.12 * size;
            var heading = level && text.Length <= 100 && NumberedHeading.IsMatch(text);
            if (heading || ((previous.Style.Bold || previous.Style.FontSize > 1.12 * size) &&
                            NumberedHeading.IsMatch(previous.Text.Trim()) && !level))
            {
                starts.Add(i);
                continue;
            }
            if (i == lines.Count - 1 || current.Rect.Width < 0.62 * (right - left)) continue;
            var indent = (current.Rect.Left - left) / size;
            var alignedNext = Math.Abs(lines[i + 1].Rect.Left - left) < 0.35 * size;
            if (!alignedNext || indent is < 0.58 or > 3.2 ||
                !char.IsUpper(text[0]) && !DocumentTextBlockBuilder.IsCjk(text[0])) continue;
            var end = previous.Text.TrimEnd(' ', '"', '”', '’', ')', '）');
            if (end.Length == 0 || end[^1] is not ('.' or '。' or '!' or '！' or '?' or '？')) continue;
            // 不把作者缩写和句内例子当作段落的结束。
            if (end.EndsWith("et al.", StringComparison.OrdinalIgnoreCase) ||
                end.EndsWith("e.g.", StringComparison.OrdinalIgnoreCase) ||
                end.EndsWith("i.e.", StringComparison.OrdinalIgnoreCase)) continue;
            starts.Add(i);
        }
        return starts;
    }

    public static bool IsSection(string text, DocumentBlockStyle style) =>
        style.Bold && text.Length < 110 && !text.EndsWith('.') && NumberedHeading.IsMatch(text.Trim());
}
