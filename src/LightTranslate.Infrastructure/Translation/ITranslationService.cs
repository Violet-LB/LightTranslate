using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;

namespace LightTranslate.Infrastructure.Translation;

public interface ITranslationService
{
    Task<TranslationResult> TranslateAsync(
        string text,
        TranslationMode mode,
        TranslationServiceOptions options,
        IProgress<string>? progress,
        CancellationToken cancellationToken);

    Task<string> ConvertToLatexAsync(
        LatexConversionRequest request,
        TranslationServiceOptions options,
        CancellationToken cancellationToken);

    Task<ConnectionTestResult> TestConnectionAsync(
        TranslationServiceOptions options,
        CancellationToken cancellationToken);
}
