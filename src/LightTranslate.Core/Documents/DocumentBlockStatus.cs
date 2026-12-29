namespace LightTranslate.Core.Documents;

/// <summary>
/// 块的翻译状态。文档翻译是长任务，进度与失败必须逐块可见。
/// </summary>
public enum DocumentBlockStatus
{
    /// <summary>尚未处理。</summary>
    Pending,

    /// <summary>正在请求模型。</summary>
    Translating,

    /// <summary>已有译文。</summary>
    Done,

    /// <summary>重试后仍失败，保留原文。</summary>
    Failed,

    /// <summary>按规则不翻译（表格/图片/代码/公式/参考文献）。</summary>
    Skipped
}
