using LightTranslate.Core.Ocr;

namespace LightTranslate.Infrastructure.Ocr;

public interface IOcrEngine
{
    OcrEngineKind Kind { get; }

    bool IsAvailable { get; }

    string StatusDescription { get; }

    Task<string> RecognizeAsync(
        OcrImage image,
        CancellationToken cancellationToken);
}
