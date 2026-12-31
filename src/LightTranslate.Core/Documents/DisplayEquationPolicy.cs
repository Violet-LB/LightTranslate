using System.Text.RegularExpressions;

namespace LightTranslate.Core.Documents;

/// <summary>从相邻正文拆出有编号的独立算式。保留分式同一竖带上的小行，不猜测其 LaTeX。</summary>
public static class DisplayEquationPolicy
{
    private static readonly Regex Number = new(@"\(\s*(?:[A-Za-z]\.?)?[0-9]{1,4}(?:\.[0-9]+){0,2}[a-z]?\s*\)",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    private static readonly Regex Words = new(@"[a-zA-Z]{3,}", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    private static readonly Regex SentenceWords = new(@"\b(we|the|this|our|with|using|patients|included|was|were|from|across|those)\b",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly char[] Operators = ['=', '≈', '∝', '≤', '≥', '∑', '∫', '√'];

    public static bool MayContainEquation(string text) => text.IndexOfAny(Operators) >= 0 && Number.IsMatch(text);

    public static bool IsProseWithMeasurement(string text)
    {
        if (text.IndexOfAny(Operators) < 0 || text.Contains('\\') || text.Contains("[CLS]", StringComparison.Ordinal))
            return false;
        return text.Count(c => c is >= '\u3400' and <= '\u9fff') >= 8 ||
            Words.Count(text) >= 6 && SentenceWords.IsMatch(text);
    }

    private static bool Numbered(DocumentTextLine line)
    {
        var text = line.Text.Trim();
        if (text.Length is < 5 or > 155 || text[^1] != ')' || text.IndexOfAny(Operators) < 0 ||
            line.Style.Monospace || AcademicParagraphs.CaptionLine(text) || text.Contains(". ", StringComparison.Ordinal))
            return false;
        if (!Number.Matches(text).Any(m => m.Index + m.Length == text.Length)) return false;
        if (text.Any(c => c is >= '\u3400' and <= '\u9fff')) return false;
        // 包含统计量或文献引用的完整叙述句仍可翻译。
        return Words.Count(text) <= 3 && text.Count(c => c == ' ') <= 18;
    }

    private static bool Satellite(DocumentTextLine small, DocumentTextLine basis)
    {
        var em = Math.Max(4, basis.Style.FontSize);
        var value = small.Text.Trim();
        if (value.Length is < 1 or > 35 || value.EndsWith('.') || value.EndsWith(':') || value.EndsWith('。') ||
            Number.IsMatch(value) || small.Style.Monospace || Words.Count(value) > 1 ||
            value.Any(c => c is >= '\u3400' and <= '\u9fff')) return false;
        var a = small.Rect;
        var b = basis.Rect;
        return a.Width <= Math.Min(b.Width * .72, 14 * em) && a.CenterX >= b.Left - em && a.CenterX <= b.Right + em &&
            Math.Abs(a.CenterY - b.CenterY) <= 1.4 * em && Math.Max(a.Top - b.Bottom, b.Top - a.Bottom) <= .54 * em;
    }

    public static IEnumerable<DocumentTextLine[]> Separate(DocumentTextLine[] lines)
    {
        var start = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var basis = lines[i];
            if (!Numbered(basis)) continue;
            var first = i;
            var last = i;
            if (i > start && Satellite(lines[i - 1], basis)) first--;
            if (i + 1 < lines.Length && Satellite(lines[i + 1], basis)) last++;
            if (first == start && last == lines.Length - 1) break;
            // 无分式小行时，另需验证缩进或与上下文的垂直空白，避免拆开正文中的 (1)。
            if (first == last)
            {
                var em = Math.Max(4, basis.Style.FontSize);
                var before = first > start ? lines[first - 1].Rect : default;
                var after = last + 1 < lines.Length ? lines[last + 1].Rect : default;
                var indent = !before.IsEmpty && basis.Rect.Left - before.Left > 1.5 * em ||
                    !after.IsEmpty && basis.Rect.Left - after.Left > 1.5 * em;
                var gap = !before.IsEmpty && basis.Rect.Top - before.Bottom > em ||
                    !after.IsEmpty && after.Top - basis.Rect.Bottom > em;
                if (!indent && !gap) continue;
            }
            if (first > start) yield return lines[start..first];
            yield return lines[first..(last + 1)];
            start = last + 1;
            i = last;
        }
        if (start < lines.Length) yield return start == 0 ? lines : lines[start..];
    }
}
