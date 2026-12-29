namespace LightTranslate.Core.Ocr;

public sealed record OcrRecognitionResult(
    string Text,
    OcrEngineKind Engine);
