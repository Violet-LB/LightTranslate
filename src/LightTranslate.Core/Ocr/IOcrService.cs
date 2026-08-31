namespace LightTranslate.Core.Ocr;

public interface IOcrService
{
    OcrServiceStatus Status { get; }

    Task<OcrRecognitionResult> RecognizeAsync(
        OcrImage image,
        CancellationToken cancellationToken);
}
