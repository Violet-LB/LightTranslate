using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>BabelDOC 跟踪文件 → 可重排 Markdown 的结果。</summary>
public sealed record BabelDocMarkdownResult(
    bool Succeeded,
    string Message,
    string? Path = null);

/// <summary>
/// 从 BabelDOC 的 <c>translate_tracking.json</c> 导出可重排 Markdown。
///
/// tracking 里的段落顺序就是 BabelDOC 的阅读顺序，且每段已带译文；这里只做：
/// 去掉 &lt;style&gt; 之类内联标签、清掉 {vN} 占位符、按原文/译文特征推断标题层级，
/// 然后把段落用空行分开。图片、公式不是文本，不会进入 Markdown；需要公式原样时
/// 仍以 BabelDOC 生成的 PDF 为准。
/// </summary>
public static class BabelDocMarkdownExporter
{
    /// <summary>仅复用 tracking 已有的原译对。它不提供可靠坐标，因此不虚构原页位置。</summary>
    public static async Task<ReadingSnapshot> ReadForStudyAsync(
        string trackingPath, CancellationToken token)
    {
        await using var stream = File.OpenRead(trackingPath);
        if (stream.Length > 128 * 1024 * 1024) throw new InvalidDataException("跟踪文件过大。");
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        var pairs = new List<(string Input, string Output)>();
        CollectParagraphs(json.RootElement, pairs);
        var blocks = new List<DocumentBlock>();
        foreach (var (input, output) in pairs)
        {
            token.ThrowIfCancellationRequested();
            var source = Clean(input);
            var translated = Clean(output);
            if (source.Length == 0 || translated.Length == 0) continue;
            var index = blocks.Count;
            var level = HeadingPrefix(source, translated, index == 0 && source.Length <= 180) switch
            {
                "# " => 1, "## " => 2, _ => 0
            };
            var kind = level != 0 ? DocumentBlockKind.Heading :
                source.StartsWith("Figure ", StringComparison.OrdinalIgnoreCase) ?
                    DocumentBlockKind.FigureCaption :
                source.StartsWith("Table ", StringComparison.OrdinalIgnoreCase) ?
                    DocumentBlockKind.TableCaption : DocumentBlockKind.Body;
            blocks.Add(new DocumentBlock
            {
                Id = $"babel-{index}", Text = source, Translation = translated,
                Kind = kind, ReadingOrder = index, PageNumber = 1,
                Rect = new ScreenRect(0, index * 30, 720, 24),
                Style = new DocumentBlockStyle(14, Bold: level > 0, Level: level),
                SourceHash = DocumentBlock.ComputeSourceHash(source, kind, index),
                Status = DocumentBlockStatus.Done
            });
        }
        if (blocks.Count == 0) throw new InvalidDataException("没有可用的双语段落。");
        return new ReadingSnapshot
        {
            Layout = new DocumentLayout
            {
                Title = blocks[0].Style.Level == 1 ? blocks[0].Text : "BabelDOC 双语研读",
                Kind = DocumentKind.Markdown, Blocks = blocks, BodyFontSize = 14,
                Pages = [new DocumentPageInfo(1, new ScreenRect(0, 0, 720, blocks.Count * 30))],
                Warnings = ["已载入 BabelDOC 跟踪文件中的双语段落。图表、公式和原页位置请以原 PDF 为准。"]
            }
        };
    }

    private static readonly Regex TagRegex = new(
        "<[^>]+>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PlaceholderRegex = new(
        @"\{v\d+\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SectionHeadingRegex = new(
        @"^\d+(\.\d+)*\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static async Task<BabelDocMarkdownResult> ExportAsync(
        string trackingPath,
        string targetPath,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(trackingPath) || !File.Exists(trackingPath))
        {
            return new BabelDocMarkdownResult(
                false,
                "BabelDOC 没有留下 translate_tracking.json，无法导出 Markdown。");
        }

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return new BabelDocMarkdownResult(false, "没有指定 Markdown 导出路径。");
        }

        if (File.Exists(targetPath) && !overwrite)
        {
            return new BabelDocMarkdownResult(
                false,
                $"目标文件已存在，未覆盖：{targetPath}");
        }

        try
        {
            var json = await File.ReadAllTextAsync(trackingPath, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var paragraphs = new List<(string Input, string Output)>();
            CollectParagraphs(document.RootElement, paragraphs);
            if (paragraphs.Count == 0)
            {
                return new BabelDocMarkdownResult(
                    false,
                    "跟踪文件里没有可导出的段落。");
            }

            var builder = new StringBuilder();
            var first = true;
            foreach (var (input, output) in paragraphs)
            {
                var translated = Clean(output);
                if (translated.Length == 0)
                {
                    continue;
                }

                var source = Clean(input);
                if (!first)
                {
                    builder.AppendLine();
                }

                var prefix = HeadingPrefix(source, translated, first);
                var line = NormalizeList(translated);
                if (prefix.Length > 0)
                {
                    builder.Append(prefix);
                    if (prefix == "**" )
                    {
                        builder.Append(line).AppendLine("**");
                    }
                    else
                    {
                        builder.AppendLine(line);
                    }
                }
                else
                {
                    builder.AppendLine(line);
                }

                first = false;
            }

            var markdown = builder.ToString().TrimEnd() + Environment.NewLine;
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(targetPath, markdown, encoding, cancellationToken);
            return new BabelDocMarkdownResult(
                true,
                $"Markdown 已导出：{targetPath}",
                targetPath);
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or JsonException or
            NotSupportedException)
        {
            return new BabelDocMarkdownResult(
                false,
                $"导出 Markdown 失败：{exception.Message}");
        }
    }

    private static void CollectParagraphs(
        JsonElement root,
        List<(string Input, string Output)> paragraphs)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (root.TryGetProperty("page", out var pages) &&
            pages.ValueKind == JsonValueKind.Array)
        {
            foreach (var page in pages.EnumerateArray())
            {
                CollectFromPage(page, paragraphs);
            }

            return;
        }

        CollectFromPage(root, paragraphs);
    }

    private static void CollectFromPage(
        JsonElement page,
        List<(string Input, string Output)> paragraphs)
    {
        if (page.ValueKind != JsonValueKind.Object ||
            !page.TryGetProperty("paragraph", out var items) ||
            items.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in items.EnumerateArray())
        {
            var input = item.TryGetProperty("input", out var inputElement)
                ? inputElement.GetString() ?? string.Empty
                : string.Empty;
            var output = item.TryGetProperty("output", out var outputElement)
                ? outputElement.GetString() ?? string.Empty
                : string.Empty;
            if (!string.IsNullOrWhiteSpace(output))
            {
                paragraphs.Add((input, output));
            }
        }
    }

    private static string Clean(string text)
    {
        var value = TagRegex.Replace(text, string.Empty);
        value = PlaceholderRegex.Replace(value, string.Empty);
        value = WebUtility.HtmlDecode(value)
            .Replace("\r", string.Empty)
            .Replace("\n", " ")
            .Trim();
        return Regex.Replace(value, @"\s{2,}", " ");
    }

    private static string HeadingPrefix(
        string source,
        string translated,
        bool first)
    {
        if (first)
        {
            return "# ";
        }

        if (SectionHeadingRegex.IsMatch(source) &&
            source.Length <= 120)
        {
            return "## ";
        }

        var normalized = translated.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (normalized is "摘要" or "引言" or "结论" or "参考文献" or
            "相关工作" or "方法" or "实验")
        {
            return "## ";
        }

        if (source.StartsWith("Figure ", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("Table ", StringComparison.OrdinalIgnoreCase))
        {
            return "**";
        }

        return string.Empty;
    }

    private static string NormalizeList(string text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith("•", StringComparison.Ordinal))
        {
            var rest = trimmed[1..].TrimStart();
            return "- " + rest;
        }

        return trimmed;
    }
}
