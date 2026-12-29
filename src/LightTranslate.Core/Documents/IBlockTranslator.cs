namespace LightTranslate.Core.Documents;

/// <summary>
/// 翻译端口的输入。
/// </summary>
public sealed record DocumentTranslationRequest(
    IReadOnlyList<DocumentBlock> Blocks,
    string DocumentTitle);

/// <summary>
/// 把文档块译成中文的端口。实现位于 Infrastructure：它负责分批、限速、重试与缓存，
/// Core 只关心"给我一批块，还我一批结果"。
/// </summary>
public interface IBlockTranslator
{
    Task<IReadOnlyList<DocumentBlockTranslation>> TranslateBlocksAsync(
        DocumentTranslationRequest request,
        IProgress<DocumentBlockTranslation>? progress,
        CancellationToken cancellationToken);
}
