namespace LightTranslate.Core.Documents;

/// <summary>导出格式。默认 PDF（用户需求），Markdown 是第二档。</summary>
public enum DocumentExportFormat
{
    Pdf,
    Markdown
}

/// <summary>导出内容档位。</summary>
public enum DocumentExportContent
{
    /// <summary>双语对照（原文 + 译文）。</summary>
    Bilingual,

    /// <summary>只有译文。</summary>
    TranslationOnly
}

/// <summary>
/// 双语 PDF 的两种「原 / 译」排布：
/// 左右并排（1.8.0 的现状，页宽翻倍）与逐页交替（对齐 PDFMathTranslate 的 dual，
/// 每张源页各占原文页、译文页两页，保持原页面尺寸）。
/// </summary>
public enum DocumentDualLayout
{
    /// <summary>左右并排：左原文页、右译文页，页面宽度 = 原宽 × 2 + 留白。</summary>
    SideBySide,

    /// <summary>逐页交替：每张源页先出原文页、再出译文页，两页都是原页面尺寸。</summary>
    AlternatingPages
}

/// <summary>
/// 导出请求。<see cref="DualLayout"/> 只影响「双语 + PDF」：仅译文档只有一页份内容，
/// 两种排布没有区别；Markdown 导出也不看它。
/// </summary>
public sealed record DocumentExportRequest(
    DocumentLayout Layout,
    DocumentExportFormat Format,
    DocumentExportContent Content,
    string TargetPath,
    double FontScale = 1.0,
    DocumentDualLayout DualLayout = DocumentDualLayout.SideBySide);

/// <summary>导出结果。<see cref="Message"/> 是可直接展示的中文说明。</summary>
public sealed record DocumentExportResult(
    bool Succeeded,
    string TargetPath,
    string Message)
{
    public static DocumentExportResult Ok(string path) =>
        new(true, path, string.Empty);

    public static DocumentExportResult Failed(string message) =>
        new(false, string.Empty, message);
}

/// <summary>
/// 导出端口的公共形状：Markdown 与 PDF 各自实现一个。
/// </summary>
public interface IDocumentExporter
{
    DocumentExportFormat Format { get; }

    /// <summary>该实现能否导出这篇文档（例如 PDF 导出需要源文件可渲染）。</summary>
    bool CanExport(DocumentLayout layout);

    Task<DocumentExportResult> ExportAsync(
        DocumentExportRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// 导出档位与文件命名。默认 PDF；两种输入都能导出 md 与 pdf。
/// </summary>
public static class DocumentExportPolicy
{
    public static DocumentExportFormat DefaultFormat => DocumentExportFormat.Pdf;

    public const string DefaultExtension = ".pdf";
    public const string MarkdownExtension = ".md";

    public static string ExtensionFor(DocumentExportFormat format) =>
        format == DocumentExportFormat.Pdf
            ? DefaultExtension
            : MarkdownExtension;

    public static string Describe(DocumentExportFormat format) =>
        format == DocumentExportFormat.Pdf ? "PDF" : "Markdown";

    /// <summary>
    /// 默认文件名：<c>论文标题.zh.pdf</c> / <c>论文标题.bilingual.pdf</c>。
    /// 传入源路径时保留源文件所在目录与基本名。
    /// </summary>
    public static string SuggestFileName(
        string sourcePath,
        DocumentExportFormat format,
        DocumentExportContent content)
    {
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "document";
        }

        var suffix = content == DocumentExportContent.Bilingual ? ".bilingual" : ".zh";
        return baseName + suffix + ExtensionFor(format);
    }

    /// <summary>导出对话框的过滤器：PDF 在前，因为它是默认档。</summary>
    public static string FileDialogFilter =>
        "PDF 文档 (*.pdf)|*.pdf|Markdown 文档 (*.md)|*.md";

    /// <summary>按扩展名反推格式；无法识别时返回默认（PDF）。</summary>
    public static DocumentExportFormat FormatFromPath(string path)
    {
        var extension = Path.GetExtension(path);
        return string.Equals(extension, MarkdownExtension, StringComparison.OrdinalIgnoreCase)
            ? DocumentExportFormat.Markdown
            : DocumentExportFormat.Pdf;
    }
}

/// <summary>
/// 双语排布的名称与解析。设置页只把名称落盘，导出请求再还原成枚举；
/// 解析失败一律回退默认值——坏设置不能挡住导出。
/// </summary>
public static class DocumentDualLayoutPolicy
{
    /// <summary>
    /// 默认左右并排：与 BabelDOC 的 dual 输出一致，原页与译页同在一张加宽页上，
    /// 左边原文、右边译文，适合左右对照阅读（页面宽度翻倍）。
    /// </summary>
    public static DocumentDualLayout Default => DocumentDualLayout.SideBySide;

    /// <summary>设置页下拉框的展示顺序（默认档在前）。</summary>
    public static readonly IReadOnlyList<DocumentDualLayout> Options =
        [DocumentDualLayout.SideBySide, DocumentDualLayout.AlternatingPages];

    /// <summary>设置页展示用的中文名称。</summary>
    public static string Describe(DocumentDualLayout layout) =>
        layout == DocumentDualLayout.AlternatingPages ? "原译交替页" : "左右并排";

    /// <summary>设置页提示文字：一句话讲清该排布对导出页面的影响。</summary>
    public static string DescribeEffect(DocumentDualLayout layout) =>
        layout == DocumentDualLayout.AlternatingPages
            ? "每张源页后追加一页译文页，页面尺寸保持不变，总页数翻倍。"
            : "原文页与译文页左右并排，页面宽度翻倍。";

    /// <summary>
    /// 解析设置文件里的值：接受枚举名（不区分大小写）与中文名称，
    /// 空值或无法识别时回退 <see cref="Default"/>，绝不抛异常。
    /// </summary>
    public static DocumentDualLayout Parse(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return Default;
        }

        if (Enum.TryParse<DocumentDualLayout>(text, ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed))
        {
            return parsed;
        }

        // 中文名称必须逐个显式映射：默认档会变，不能靠"不匹配就回默认"。
        if (text == Describe(DocumentDualLayout.AlternatingPages))
        {
            return DocumentDualLayout.AlternatingPages;
        }

        if (text == Describe(DocumentDualLayout.SideBySide))
        {
            return DocumentDualLayout.SideBySide;
        }

        return Default;
    }
}
