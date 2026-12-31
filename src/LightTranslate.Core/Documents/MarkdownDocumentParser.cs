using LightTranslate.Core.Geometry;
using LightTranslate.Core.Text;

namespace LightTranslate.Core.Documents;

/// <summary>
/// Markdown 解析结果：块列表 + 元数据。解析器是纯函数（文本进、模型出），
/// 文件 IO 由调用方负责，方便单测。
/// </summary>
public static class MarkdownDocumentParser
{
    /// <summary>估算用：Markdown 没有版面，用"每行 90 个西文字符"折算块矩形。</summary>
    public const double EstimatedLineHeight = 14;

    public const double EstimatedCharWidth = 7.5;

    public static DocumentLayout Parse(
        string markdown,
        string sourcePath,
        long sourceLength)
    {
        var text = (markdown ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var lines = text.Split('\n');
        var blocks = new List<DocumentBlock>();
        var warnings = new List<string>();
        var readingOrder = 0;
        var estimatedTop = 0.0;
        var title = string.Empty;
        var references = false;
        var tableRegions = new List<DocumentTableRegion>();
        var pageBox = new ScreenRect(0, 0, 720, 100000);

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var trimmed = line.Trim();

            if (StandaloneEnvironment(lines, index, out var formulaEnd))
            {
                blocks.Add(CreateBlock(ref readingOrder, ref estimatedTop, 1, DocumentBlockKind.Formula,
                    string.Join('\n', lines[index..(formulaEnd + 1)]), new DocumentBlockStyle(EstimatedLineHeight),
                    formulaEnd - index + 1));
                index = formulaEnd;
                continue;
            }

            // 单独的公式段以原始 TeX 保留。没有闭合分隔符时只消耗本行。
            if (IsDisplayStart(trimmed))
            {
                var delimiter = trimmed.StartsWith("$$", StringComparison.Ordinal) ? "$$" : @"\]";
                var end = index;
                if (trimmed.Length == 2 || !trimmed.EndsWith(delimiter, StringComparison.Ordinal))
                {
                    var next = index + 1;
                    while (next < lines.Length && !string.IsNullOrWhiteSpace(lines[next]))
                    {
                        if (lines[next].TrimEnd().EndsWith(delimiter, StringComparison.Ordinal))
                        {
                            end = next;
                            break;
                        }
                        next++;
                    }
                }
                blocks.Add(CreateBlock(ref readingOrder, ref estimatedTop, 1,
                    DocumentBlockKind.Formula, string.Join('\n', lines[index..(end + 1)]),
                    new DocumentBlockStyle(EstimatedLineHeight), end - index + 1));
                index = end;
                continue;
            }

            // ① 代码围栏：整块原样保留。
            if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var fence = trimmed[..3];
                var language = trimmed[3..].Trim();
                var content = new List<string>();
                var start = index;
                index++;
                while (index < lines.Length &&
                       !lines[index].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    content.Add(lines[index]);
                    index++;
                }

                var raw = string.Join('\n', content);
                // 显式标成数学的围栏保留开头和结尾。其他语言及未闭合围栏沿用代码处理。
                if (index < lines.Length && (language.Equals("math", StringComparison.OrdinalIgnoreCase) ||
                    language.Equals("latex", StringComparison.OrdinalIgnoreCase)))
                {
                    var fenced = string.Join('\n', lines[start..(index + 1)]).Trim();
                    if (MathTextParser.ParseForDisplay(fenced) is [{ Kind: MathTextKind.DisplayMath }])
                    {
                        blocks.Add(CreateBlock(ref readingOrder, ref estimatedTop, 1, DocumentBlockKind.Formula,
                            fenced, new DocumentBlockStyle(EstimatedLineHeight), index - start + 1));
                        continue;
                    }
                }
                blocks.Add(CreateBlock(
                    ref readingOrder,
                    ref estimatedTop,
                    1,
                    DocumentBlockKind.Code,
                    BuildFence(fence, language, raw),
                    new DocumentBlockStyle(
                        EstimatedLineHeight * 0.9,
                        Monospace: true,
                        FontName: "monospace"),
                    Math.Max(1, content.Count)));
                continue;
            }

            if (trimmed.Length == 0)
            {
                continue;
            }

            // ② 标题。
            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                references = headingText.EndsWith("References", StringComparison.OrdinalIgnoreCase) ||
                    headingText.EndsWith("Bibliography", StringComparison.OrdinalIgnoreCase) ||
                    headingText.EndsWith("参考文献", StringComparison.Ordinal);
                if (level == 1 && title.Length == 0)
                {
                    title = headingText;
                }

                blocks.Add(CreateBlock(
                    ref readingOrder,
                    ref estimatedTop,
                    1,
                    DocumentBlockKind.Heading,
                    headingText,
                    new DocumentBlockStyle(
                        EstimatedLineHeight * (1.9 - (level * 0.1)),
                        Bold: true,
                        Centered: false,
                        FontName: "sans",
                        Level: level),
                    1));
                continue;
            }

            // ③ 表格：连续以 | 开头且含分隔行的块，原样保留。
            if (trimmed.StartsWith('|') && index + 1 < lines.Length &&
                IsTableSeparator(lines[index + 1]))
            {
                var tableLines = new List<string> { line };
                index++;
                tableLines.Add(lines[index]);
                while (index + 1 < lines.Length &&
                       lines[index + 1].Trim().StartsWith('|'))
                {
                    index++;
                    tableLines.Add(lines[index]);
                }

                var blockIndex = blocks.Count;
                blocks.Add(CreateBlock(
                    ref readingOrder,
                    ref estimatedTop,
                    1,
                    DocumentBlockKind.Table,
                    string.Join('\n', tableLines),
                    new DocumentBlockStyle(EstimatedLineHeight * 0.85),
                    tableLines.Count));
                tableRegions.Add(new DocumentTableRegion(
                    blocks[blockIndex].Rect,
                    "Markdown 管道表格",
                    1));
                continue;
            }

            // ④ 引用块。
            if (trimmed.StartsWith('>'))
            {
                var quote = new List<string>();
                while (index < lines.Length &&
                       lines[index].TrimStart().StartsWith('>'))
                {
                    quote.Add(lines[index].TrimStart().TrimStart('>').Trim());
                    index++;
                }

                index--;
                var quoteText = string.Join(' ', quote).Trim();
                blocks.Add(CreateBlock(
                    ref readingOrder,
                    ref estimatedTop,
                    1,
                    ClassifyParagraph(quoteText, null, true),
                    quoteText,
                    new DocumentBlockStyle(EstimatedLineHeight),
                    quote.Count));
                continue;
            }

            // ⑤ 图片：独立成行时保留原语法，并把它作为后续图注的邻居。
            if (TryParseImage(trimmed, out var alt, out var target))
            {
                var imageBlock = CreateBlock(
                    ref readingOrder,
                    ref estimatedTop,
                    1,
                    DocumentBlockKind.Figure,
                    trimmed,
                    new DocumentBlockStyle(EstimatedLineHeight * 0.9),
                    4);
                blocks.Add(imageBlock);
                continue;
            }

            // ⑥ 段落：吃到空行、下一个特殊块或下一个列表项为止。
            var paragraph = new List<string>();
            while (index < lines.Length)
            {
                var candidate = lines[index].Trim();
                if (candidate.Length == 0 ||
                    candidate.StartsWith("```", StringComparison.Ordinal) ||
                    candidate.StartsWith("~~~", StringComparison.Ordinal) ||
                    candidate.StartsWith('>') ||
                    // 单独的竖线并非表格。首行必须被消费，否则会反复解析同一行。
                    (paragraph.Count > 0 && candidate.StartsWith('|')) ||
                    IsDisplayStart(candidate) ||
                    paragraph.Count > 0 && StandaloneEnvironment(lines, index, out _) ||
                    TryParseHeading(candidate, out _, out _) ||
                    TryParseImage(candidate, out _, out _) ||
                    // 列表项逐条成块：否则"- 第一条 - 第二条"会被拼成一个段落，
                    // 列表结构丢失、译文也会变成一坨。第一行必须无条件消费，
                    // 否则外层循环会在同一行上打转。
                    (paragraph.Count > 0 && (LooksLikeListItem(candidate) ||
                        (references && candidate.StartsWith('[')))))
                {
                    break;
                }

                paragraph.Add(candidate);
                index++;
            }

            index--;
            var paragraphText = string.Join(
                ' ',
                paragraph.Where(part => part.Length > 0));
            if (paragraphText.Length == 0)
            {
                continue;
            }

            var precedingFigure = blocks.LastOrDefault() is { } last &&
                last.Kind == DocumentBlockKind.Figure
                    ? last
                    : null;
            var kind = references ? DocumentBlockKind.Reference : ClassifyParagraph(
                paragraphText,
                precedingFigure,
                quoted: false);
            blocks.Add(CreateBlock(
                ref readingOrder,
                ref estimatedTop,
                1,
                kind,
                paragraphText,
                new DocumentBlockStyle(EstimatedLineHeight),
                paragraph.Count));
        }

        if (blocks.Count == 0)
        {
            warnings.Add("Markdown 文件中没有解析出可读内容。");
        }

        var translatable = blocks.Count(block => block.IsTranslatable);
        return new DocumentLayout
        {
            Kind = DocumentKind.Markdown,
            Title = title.Length > 0
                ? title
                : Path.GetFileNameWithoutExtension(sourcePath),
            SourcePath = sourcePath,
            SourceLength = sourceLength,
            BodyFontSize = EstimatedLineHeight,
            Warnings = warnings,
            Pages =
            [
                new DocumentPageInfo(
                    1,
                    new ScreenRect(0, 0, pageBox.Width, Math.Max(estimatedTop, 200)))
                {
                    HasTextLayer = true
                }
            ],
            Blocks = blocks
        };
    }

    /// <summary>段落分类：图注仅在紧跟图片时成立；表注按词表判定。</summary>
    public static DocumentBlockKind ClassifyParagraph(
        string text,
        DocumentBlock? precedingFigure,
        bool quoted)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return DocumentBlockKind.Body;
        }

        if (DocumentCaptionPolicy.HasTablePrefix(trimmed) ||
            trimmed.StartsWith("Note.", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("注：", StringComparison.Ordinal) ||
            trimmed.StartsWith("注:", StringComparison.Ordinal))
        {
            var verdict = DocumentCaptionPolicy.ClassifyText(trimmed);
            return verdict.IsCaption ? verdict.Kind : DocumentBlockKind.Body;
        }

        if (DocumentCaptionPolicy.HasFigurePrefix(trimmed) &&
            (precedingFigure is not null || quoted))
        {
            return DocumentBlockKind.FigureCaption;
        }

        if (quoted)
        {
            return DocumentBlockKind.Quote;
        }

        return LooksLikeListItem(trimmed)
            ? DocumentBlockKind.ListItem
            : DocumentBlockKind.Body;
    }

    private static bool StandaloneEnvironment(string[] lines, int index, out int last)
    {
        last = index;
        var line = lines[index].TrimStart();
        if (!line.StartsWith(@"\begin{", StringComparison.Ordinal)) return false;
        var brace = line.IndexOf('}');
        if (brace is < 8 or > 25) return false;
        var close = @"\end{" + line[7..brace] + "}";
        var length = 0;
        for (; last < lines.Length && !string.IsNullOrWhiteSpace(lines[last]); last++)
        {
            length += lines[last].Length + 1;
            if (length > 8000) return false;
            if (lines[last].TrimEnd().EndsWith(close, StringComparison.Ordinal))
                return MathTextParser.ParseForDisplay(string.Join('\n', lines[index..(last + 1)]).Trim()) is
                    [{ Kind: MathTextKind.DisplayMath }];
        }
        return false;
    }

    private static bool IsDisplayStart(string line) =>
        line.StartsWith("$$", StringComparison.Ordinal) ||
        line.StartsWith(@"\[", StringComparison.Ordinal);

    private static bool LooksLikeListItem(string text) =>
        text.StartsWith("- ", StringComparison.Ordinal) ||
        text.StartsWith("* ", StringComparison.Ordinal) ||
        text.StartsWith("+ ", StringComparison.Ordinal) ||
        System.Text.RegularExpressions.Regex.IsMatch(
            text,
            @"^(?:\(?\d{1,2}[.)]|[a-z][.)])\s",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static DocumentBlock CreateBlock(
        ref int readingOrder,
        ref double estimatedTop,
        int pageNumber,
        DocumentBlockKind kind,
        string text,
        DocumentBlockStyle style,
        int sourceLineCount)
    {
        var height = Math.Max(style.FontSize, sourceLineCount * style.FontSize * 1.45);
        var width = Math.Min(
            720,
            Math.Max(60, EstimateWidth(text, style.FontSize)));
        var rect = new ScreenRect(0, estimatedTop, width, height);
        estimatedTop += height + 6;

        var skipped = DocumentBlockClassifier.IsSkipped(kind);
        return new DocumentBlock
        {
            Id = $"p{pageNumber}-b{readingOrder}",
            PageNumber = pageNumber,
            Rect = rect,
            Kind = kind,
            Text = text,
            Style = style,
            ReadingOrder = readingOrder++,
            SourceHash = DocumentBlock.ComputeSourceHash(text, kind, readingOrder - 1),
            Status = skipped
                ? DocumentBlockStatus.Skipped
                : DocumentBlockStatus.Pending,
            SkipReason = skipped
                ? DocumentBlockClassifier.SkipReasonFor(kind)
                : string.Empty
        };
    }

    private static double EstimateWidth(string text, double fontSize)
    {
        var longest = 0;
        foreach (var line in text.Split('\n'))
        {
            longest = Math.Max(longest, line.Length);
        }

        var charWidth = fontSize * 0.5;
        var width = longest * charWidth;
        // CJK 占两倍宽度，粗略折算。
        var cjk = text.Count(DocumentTextBlockBuilder.IsCjk);
        return width + (cjk * charWidth * 0.9);
    }

    private static string BuildFence(
        string fence,
        string language,
        string content) =>
        fence + language + "\n" + content;

    internal static bool TryParseHeading(
        string line,
        out int level,
        out string text)
    {
        level = 0;
        text = string.Empty;
        if (!line.StartsWith('#'))
        {
            return false;
        }

        var hashes = 0;
        while (hashes < line.Length && line[hashes] == '#')
        {
            hashes++;
        }

        if (hashes is 0 or > 6 ||
            hashes >= line.Length ||
            line[hashes] != ' ')
        {
            return false;
        }

        level = hashes;
        text = line[hashes..].Trim().TrimEnd('#').Trim();
        return text.Length > 0;
    }

    internal static bool TryParseImage(
        string line,
        out string alt,
        out string target)
    {
        alt = string.Empty;
        target = string.Empty;
        var trimmed = line.Trim();
        if (!trimmed.StartsWith("![", StringComparison.Ordinal))
        {
            return false;
        }

        var close = trimmed.IndexOf("](", StringComparison.Ordinal);
        if (close < 0 || !trimmed.EndsWith(')'))
        {
            return false;
        }

        alt = trimmed[2..close];
        target = trimmed[(close + 2)..^1].Trim();
        return true;
    }

    internal static bool IsTableSeparator(string line)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('|'))
        {
            return false;
        }

        var cells = trimmed
            .Trim('|')
            .Split('|')
            .Select(cell => cell.Trim())
            .ToArray();
        return cells.Length > 0 && cells.All(cell =>
            cell.Length >= 3 &&
            cell.All(value => value is '-' or ':' or ' '));
    }
}
