using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.App;

/// <summary>独立研读模式没有 HTTP 客户端或模型凭据，误触发的调用也无法发送。</summary>
internal sealed class LocalOnlyTranslationService : ITranslationService
{
    private static TranslationException Disabled() =>
        new(TranslationFailureKind.NotConfigured, "本机研读不连接翻译服务。");

    public Task<TranslationResult> TranslateAsync(string text, TranslationMode mode,
        TranslationServiceOptions options, IProgress<string>? progress, CancellationToken token) =>
        throw Disabled();

    public Task<string> ConvertToLatexAsync(LatexConversionRequest request,
        TranslationServiceOptions options, CancellationToken token) => throw Disabled();

    public Task<ConnectionTestResult> TestConnectionAsync(
        TranslationServiceOptions options, CancellationToken token) => throw Disabled();
}
