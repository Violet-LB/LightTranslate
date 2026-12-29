namespace LightTranslate.App;

/// <summary>
/// 文档对照翻译窗口的用户可见文案。集中一处便于校对，也避免同一句话在多处各写一份。
/// </summary>
public static class DocumentTranslationStrings
{
    public const string WindowTitle = "文档对照翻译 · 轻译";

    public const string HeaderIdle = "打开 PDF 或 Markdown，左侧原文、右侧译文逐段出现。";

    public const string OpenFile = "打开文件";

    public const string OpenFileDialogTitle = "选择要对照翻译的文档";

    public const string OpenFileFilter =
        "支持的文档 (*.pdf;*.md;*.markdown)|*.pdf;*.md;*.markdown"
        + "|PDF 文档 (*.pdf)|*.pdf"
        + "|Markdown 文档 (*.md;*.markdown)|*.md;*.markdown";

    public const string SourcePaneTitle = "原文";

    public const string TranslationPaneTitle = "译文";

    public const string ZoomLabel = "缩放";

    public const string PreviousPage = "上一页";

    public const string NextPage = "下一页";

    public const string PageNumberToolTip = "输入页码后回车";

    public const string PageNumberFormat = "第 {0} 页";

    public const string PageCountFormat = "共 {0} 页";

    public const string MarkdownPageCount = "整篇";

    public const string Export = "导出";

    public const string Exporting = "正在导出…";

    public const string ExportDialogTitle = "导出对照文档";

    public const string ExportNeedsTranslation = "翻译完成后才能导出。";

    public const string ExportSucceededFormat = "已导出到 {0}";

    public const string ExportFailed = "导出失败，请检查目标文件是否被其它程序占用。";

    public const string ExportCancelled = "已取消导出。";

    public const string Retranslate = "重新翻译";

    public const string CancelTranslation = "取消翻译";

    public const string RetryBlock = "重试此段";

    public const string OverflowHint = "译文可能超出原框";

    public const string FailureChip = "翻译失败，可重试";

    public const string IssuesTitleFormat = "问题段落 · {0}";

    public const string IssuesCollapse = "收起";

    public const string IssuesExpand = "展开";

    public const string EmptyTitle = "还没有打开文档";

    public const string EmptyHint = "支持 PDF 与 Markdown；原文与译文左右对照，可切换只看译文或只看原文。";

    public const string StatusReading = "正在读取文档并抽取文字…";

    public const string StatusCompleted = "翻译完成。";

    public const string StatusCancelled = "翻译已取消，可重试失败段落，也可以重新翻译整篇。";

    public const string StatusTranslating = "正在翻译文档…";

    public const string StatusRetried = "这一段已重新翻译。";

    public const string StatusRetryFailed = "重译失败，请稍后再试。";

    public const string StatusTranslateFailed = "文档翻译未完成，请检查翻译设置后重试。";

    public const string StatusFileMissingFormat = "找不到文件：{0}";

    public const string StatusUnsupported = "只支持 PDF 与 Markdown 文件。";

    public const string StatusAlreadyOpen = "这篇文档已经在另一个窗口里打开了。";

    public const string ProgressFormat = "翻译中 {0}% · {1}/{2} · 失败 {3} · 跳过 {4}";

    public const string ProgressDoneFormat = "翻译完成 · 共 {0} 段 · 失败 {1} · 跳过 {2}";

    public const string ZoomFormat = "{0}%";

    public const string PageRenderingFormat = "正在渲染第 {0} 页…";

    public const string PageRenderFailedFormat = "第 {0} 页渲染失败，暂时无法显示页面图像。";

    public const string PagePendingHint = "这一页还没有抽取到文字，翻译可能仍在进行。";

    public const string SkippedFormat = "不翻译：{0}";

    public const string SkippedFallback = "按规则保留原文";

    public const string MarkdownTranslating = "翻译中…";

    public const string MarkdownWaiting = "等待翻译…";

    public const string FailureFormat = "翻译失败：{0}";

    public const string FailureFallback = "可重试此段";

    public const string MarkdownNoTranslation = "没有译文，保留原文";

    public const string ViewModeFormat = "已切换到{0}";

    public const string HintKeys = "Ctrl+滚轮 缩放 · Ctrl+O 打开 · Ctrl+E 导出 · Esc 关闭";
}
