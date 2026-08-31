namespace LightTranslate.Core.Ocr;

public sealed record OcrServiceStatus(
    OcrEngineKind ActiveEngine,
    bool IsAvailable,
    string Description);
