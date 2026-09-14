using LightTranslate.Core.Ocr;

namespace LightTranslate.Infrastructure.Ocr;

public sealed class FallbackOcrService : IOcrService, IDisposable
{
    private readonly IOcrEngine _windowsEngine;
    private readonly IOcrEngine _tesseractEngine;

    public FallbackOcrService(
        IOcrEngine windowsEngine,
        IOcrEngine tesseractEngine)
    {
        _windowsEngine = windowsEngine;
        _tesseractEngine = tesseractEngine;
    }

    public OcrServiceStatus Status
    {
        get
        {
            if (_windowsEngine.IsAvailable)
            {
                return new OcrServiceStatus(
                    _windowsEngine.Kind,
                    true,
                    _windowsEngine.StatusDescription);
            }

            if (_tesseractEngine.IsAvailable)
            {
                return new OcrServiceStatus(
                    _tesseractEngine.Kind,
                    true,
                    _tesseractEngine.StatusDescription);
            }

            return new OcrServiceStatus(
                OcrEngineKind.Unavailable,
                false,
                "OCR 引擎不可用");
        }
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(
        OcrImage image,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        Exception? windowsFailure = null;

        if (_windowsEngine.IsAvailable)
        {
            try
            {
                return CreateResult(
                    await _windowsEngine.RecognizeAsync(
                        image,
                        cancellationToken),
                    _windowsEngine.Kind);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (OcrException)
            {
                // A successful recognition that found no English is a verdict
                // about the image, not an engine failure. Sweeping it into
                // windowsFailure would rerun Tesseract for nothing and report
                // "engine unavailable" instead of "no English text found".
                throw;
            }
            catch (Exception exception)
            {
                windowsFailure = exception;
            }
        }

        if (_tesseractEngine.IsAvailable)
        {
            try
            {
                return CreateResult(
                    await _tesseractEngine.RecognizeAsync(
                        image,
                        cancellationToken),
                    _tesseractEngine.Kind);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (OcrException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new OcrException(
                    OcrFailureKind.RecognitionFailed,
                    "OCR 识别失败，请重试。",
                    exception);
            }
        }

        throw new OcrException(
            OcrFailureKind.EngineUnavailable,
            "OCR 引擎不可用。",
            windowsFailure);
    }

    public void Dispose()
    {
        if (_windowsEngine is IDisposable disposableWindows)
        {
            disposableWindows.Dispose();
        }

        if (_tesseractEngine is IDisposable disposableTesseract)
        {
            disposableTesseract.Dispose();
        }
    }

    private static OcrRecognitionResult CreateResult(
        string rawText,
        OcrEngineKind engine)
    {
        var text = OcrTextPolicy.Normalize(rawText);
        if (!OcrTextPolicy.ContainsValidEnglish(text))
        {
            throw new OcrException(
                OcrFailureKind.NoEnglishText,
                "未识别到英文文字。");
        }

        return new OcrRecognitionResult(text, engine);
    }
}
