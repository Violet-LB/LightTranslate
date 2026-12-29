using System.Text.RegularExpressions;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>先按印刷层次分开标题、署名、摘要和章节，再做普通段落的首行缩进判断。</summary>
public static class AcademicParagraphs
{
    private static Regex Pattern(string pattern, bool insensitive = false) =>
        new(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking |
            (insensitive ? RegexOptions.IgnoreCase : RegexOptions.None));
    private static readonly Regex AbstractStart = Pattern(@"^(?:abstract|摘要|摘\s+要)\s*(?:[.:：—‐‑–-]|$)",true);
    private static readonly Regex AbstractLabel = Pattern(@"^(?:abstract|摘\s*要)\s*[.:：—‐‑–-]?$",true);
    public static bool IsAbstractLabel(string text) => AbstractLabel.IsMatch(text.Trim());
    private static readonly Regex KeywordsStart = Pattern(@"^(?:index\s+terms|key\s*words?|关键词|关键字)\s*(?:[.:：—‐‑–-]|$)",true);
    private static readonly Regex Roman = Pattern(@"^(?:[IVXLCDM]{1,6}[.)]|[IVXLCDM]{1,5}\s+)\s*[A-Z][A-Z0-9′ '/()\-–&,.:]{2,}$");
    private static readonly Regex Numbered = Pattern(@"^(?:[A-Z]\.|\d+(?:\.\d+){0,4}\.?|[IVXLCDM]{1,6}\.)\s+[A-Z\u4e00-\u9fff]");
    private static readonly Regex Tag = Pattern(@"^(?:\d+(?:\.\d+)*\.?|[IVXLCDM]+[.]?|[A-Z]\.)\s+");
    private static readonly HashSet<string> SectionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "abstract","introduction","background","related work","methods","method","materials and methods",
        "methodology","experiments","experiment","evaluation","results","result","results and discussion",
        "discussion","limitation","limitations","conclusion","conclusions","summary","references","bibliography",
        "acknowledgements","acknowledgments","appendix","supplementary material",
        "摘要","引言","绪论","相关工作","研究方法","实验","结果","讨论","结论","参考文献","致谢"
    };
    private static readonly Regex CaptionStart = Pattern(@"^(?:fig(?:ure)?\.?|table|tab\.?|[图表])\s*(?:\d+[a-z]?|[ivxlc]+)\s*(?:[.:：．]|$)",true);

    public static bool CaptionLine(string text) => CaptionStart.IsMatch(text.Trim());
    public static bool IsAbstract(string text) => AbstractStart.IsMatch(text.TrimStart());
    public static bool IsKeywords(string text) => KeywordsStart.IsMatch(text.TrimStart());
    public static bool IsHeading(string text, DocumentBlockStyle style)
    {
        var s = text.Trim();
        if (s.Length is < 2 or > 120 || style.Monospace || s.EndsWith('.') ||
            s.EndsWith('。') || s.EndsWith(',') || s.EndsWith(';')) return false;
        return SectionWords.Contains(Tag.Replace(s,"",1)) || Roman.IsMatch(s) ||
            Numbered.IsMatch(s) && (style.Italic || style.Bold || style.Centered) &&
            s.IndexOf(". ",s.IndexOf(' ')+1,StringComparison.Ordinal) < 0;
    }

    public static IEnumerable<DocumentTextLine[]> Separate(IReadOnlyList<DocumentTextLine> lines, ScreenRect page)
    {
        var start = 0;
        for (var i = 1; i < lines.Count; i++)
        {
            var before = lines[i-1];
            var next = lines[i];
            var text = next.Text.Trim();
            var a = before.Style.FontSize;
            var b = next.Style.FontSize;
            var em = Math.Max(a,b);
            var whitespace = next.Rect.Top-before.Rect.Bottom;
            var titleEnd = Math.Max(a,b) >= 13 && Math.Min(a,b) < em*.79 && whitespace >= em*.13;
            var caption = CaptionStart.IsMatch(text) &&
                (whitespace > 4 || b < a*.94 || text.Length < 17);
            var label = IsAbstract(text) || IsKeywords(text);
            var headingEnd = IsHeading(before.Text,before.Style);
            var headingStart = IsHeading(text,next.Style);
            var previousCaption = CaptionStart.IsMatch(lines[start].Text.Trim());
            var captionEnd = previousCaption && b > a*1.13 && whitespace > 3;
            if (!titleEnd && !headingStart && !headingEnd && !caption && !label && !captionEnd) continue;
            yield return lines.Skip(start).Take(i-start).ToArray();
            start = i;
        }
        if (start < lines.Count) yield return lines.Skip(start).ToArray();
    }
}
