namespace LightTranslate.Core.Documents;

/// <summary>
/// 单个块的翻译结果。<see cref="Succeeded"/> 为 false 时保留原文，不炸整篇。
/// </summary>
public sealed record DocumentBlockTranslation(
    string BlockId,
    bool Succeeded,
    string Translation,
    string FailureMessage)
{
    public static DocumentBlockTranslation Ok(string blockId, string translation) =>
        new(blockId, true, translation, string.Empty);

    public static DocumentBlockTranslation Failed(string blockId, string message) =>
        new(blockId, false, string.Empty, message);
}

/// <summary>
/// 一次文档翻译的进度。UI 只依赖这个快照，不需要自己数块。
/// </summary>
public sealed record DocumentTranslationProgress(
    int Total,
    int Completed,
    int Failed,
    int Skipped,
    int Translating)
{
    public static readonly DocumentTranslationProgress Empty = new(0, 0, 0, 0, 0);

    public int Pending => Math.Max(0, Total - Completed - Failed - Skipped);

    public double Fraction => Total == 0
        ? 0
        : (double)(Completed + Failed + Skipped) / Total;
}
