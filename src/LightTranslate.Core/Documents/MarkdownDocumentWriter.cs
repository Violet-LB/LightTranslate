using System.Text;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 把已翻译的文档序列化成 Markdown。
///
/// 目标格式（用户需求："按原文排版，图片和表格数据不翻译，要翻译图注和表注"）：
/// <code>
/// ## 3. Method
///
/// &gt; The readout is benchmarked by integrating ...
///
/// 读出性能通过对读出信号积分来评测……
///
/// ![Figure 1](fig1.png)
/// &gt; Figure 1. A syndrome detection cycle.
///
/// 图 1. 综合征检测循环。
///
/// | Qubit | T1 |
/// |---|---|
/// &gt; Table 1. Device parameters.
///
/// 表 1. 器件参数。
/// </code>
/// 表格、代码、公式、图片语法逐字保留；只对图注/表注/正文/标题追加译文。
/// </summary>
public static class MarkdownDocumentWriter
{
    public static string Write(
        DocumentLayout layout,
        DocumentExportContent content)
    {
        var builder = new StringBuilder();
        var titleWritten = false;
        var previousKind = DocumentBlockKind.Body;
        foreach (var block in layout.Blocks.OrderBy(block => block.ReadingOrder))
        {
            if (block.Kind == DocumentBlockKind.Code)
            {
                AppendCode(builder, block);
                previousKind = block.Kind;
                continue;
            }

            if (block.Kind == DocumentBlockKind.Table)
            {
                builder.Append(block.Text).Append('\n').Append('\n');

                // 表格数据本身不翻译；"仅译文"档里没有可替换的文字，不能再把原文
                // 当译文输出一次（那会让同一张表在导出文件里出现两遍）。
                if (content == DocumentExportContent.Bilingual &&
                    !string.IsNullOrWhiteSpace(block.Translation))
                {
                    builder.Append("> ")
                        .Append(block.Translation!.Trim())
                        .Append('\n')
                        .Append('\n');
                }

                previousKind = block.Kind;
                continue;
            }

            if (block.Kind == DocumentBlockKind.Formula)
            {
                var formula = block.Text.Trim();
                if (formula.StartsWith("$$", StringComparison.Ordinal) ||
                    formula.StartsWith(@"\[", StringComparison.Ordinal) ||
                    formula.StartsWith(@"\begin{", StringComparison.Ordinal) ||
                    formula.StartsWith("```", StringComparison.Ordinal) ||
                    formula.StartsWith("~~~", StringComparison.Ordinal))
                    builder.Append(formula).Append("\n\n");
                else
                    builder.Append("$$\n").Append(formula).Append("\n$$\n\n");
                previousKind = block.Kind;
                continue;
            }

            if (block.Kind == DocumentBlockKind.Figure)
            {
                builder.Append(block.Text).Append('\n').Append('\n');
                // 图片下的图注紧跟其后，不加空行，保持 Markdown 语义上的相邻。
                previousKind = block.Kind;
                continue;
            }

            if (block.Kind == DocumentBlockKind.Reference)
            {
                builder.Append(block.Text).Append('\n');
                previousKind = block.Kind;
                continue;
            }

            if (block.Kind == DocumentBlockKind.Heading)
            {
                // 保留原文的标题级别：解析器把级别存在 Style.Level 里（1–6），
                // 缺失时退回二级（Markdown 输入没有级别的合成块）。
                var level = block.Style.Level is >= 1 and <= 6
                    ? block.Style.Level
                    : 2;

                // 文档标题只出现一次：Markdown 输入的首个一级标题既是 layout.Title
                // 也是块本身，两处都写会让标题在导出文件里重复。
                var isDocumentTitle =
                    level == 1 &&
                    layout.Title.Length > 0 &&
                    string.Equals(
                        block.Text.Trim(),
                        layout.Title.Trim(),
                        StringComparison.Ordinal);
                if (isDocumentTitle)
                {
                    if (titleWritten)
                    {
                        continue;
                    }

                    titleWritten = true;
                }

                var translatedHeading = content == DocumentExportContent.TranslationOnly &&
                    !string.IsNullOrWhiteSpace(block.Translation);
                builder.Append(new string('#', level)).Append(' ')
                    .Append(translatedHeading ? block.Translation : block.Text).Append("\n\n");
                if (content == DocumentExportContent.Bilingual)
                    AppendTranslation(builder, block, content, asQuote: false);
                previousKind = block.Kind;
                continue;
            }

            if (block.Kind == DocumentBlockKind.FigureCaption &&
                previousKind == DocumentBlockKind.Figure)
            {
                // 紧接图片的图注：原文用引用行，译文紧随其后。
                if (content == DocumentExportContent.Bilingual)
                {
                    builder.Append("> ").Append(block.Text).Append('\n');
                }

                if (!string.IsNullOrWhiteSpace(block.Translation))
                {
                    builder.Append(block.Translation!.Trim()).Append('\n');
                }
                else if (content == DocumentExportContent.TranslationOnly)
                {
                    builder.Append(block.Text.Trim()).Append('\n');
                }

                builder.Append('\n');
                previousKind = block.Kind;
                continue;
            }

            AppendParagraph(builder, block, content);
            previousKind = block.Kind;
        }

        return builder.ToString().TrimEnd() + "\n";
    }

    private static void AppendParagraph(
        StringBuilder builder,
        DocumentBlock block,
        DocumentExportContent content)
    {
        if (content == DocumentExportContent.Bilingual)
        {
            builder.Append(block.Text.Trim()).Append('\n').Append('\n');
        }

        AppendTranslation(builder, block, content, asQuote: false);
    }

    private static void AppendTranslation(
        StringBuilder builder,
        DocumentBlock block,
        DocumentExportContent content,
        bool asQuote)
    {
        if (string.IsNullOrWhiteSpace(block.Translation))
        {
            if (content == DocumentExportContent.TranslationOnly)
            {
                // 没有译文的块在"只看译文"档里保留原文，否则用户会以为文档缺内容。
                var fallback = block.Text.Trim();
                if (fallback.Length > 0)
                {
                    builder.Append(fallback).Append('\n').Append('\n');
                }
            }

            return;
        }

        var text = block.Translation!.Trim();
        if (asQuote)
        {
            builder.Append("> ").Append(text).Append('\n').Append('\n');
            return;
        }

        builder.Append(text).Append('\n').Append('\n');
    }

    private static void AppendCode(StringBuilder builder, DocumentBlock block)
    {
        // 解析器把代码块存成"围栏首行（含语言标记）+ 正文"，闭合围栏由写回时补上。
        var text = block.Text;
        var newline = text.IndexOf('\n');
        var header = newline < 0 ? text : text[..newline];
        var body = newline < 0 ? string.Empty : text[(newline + 1)..];
        var fence = header.StartsWith("~~~", StringComparison.Ordinal)
            ? "~~~"
            : "```";
        builder.Append(header).Append('\n');
        if (body.Length > 0)
        {
            builder.Append(body).Append('\n');
        }

        builder.Append(fence).Append('\n').Append('\n');
    }
}
