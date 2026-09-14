using System.Security.Cryptography;
using LightTranslate.Core.Ocr;
using Tesseract;

namespace LightTranslate.Infrastructure.Ocr;

public sealed class TesseractOcrEngine : IOcrEngine, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TesseractEngine? _engine;

    public TesseractOcrEngine(string tessdataPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tessdataPath);
        var trainedData = Path.Combine(
            tessdataPath,
            "eng.traineddata");
        if (!File.Exists(trainedData))
        {
            StatusDescription =
                "Tesseract 不可用（缺少 eng.traineddata）";
            return;
        }

        try
        {
            _engine = new TesseractEngine(
                tessdataPath,
                "eng",
                EngineMode.LstmOnly);
            StatusDescription = "Tesseract 5 · English";
        }
        catch (Exception)
        {
            StatusDescription =
                "Tesseract 不可用（本地运行库加载失败）";
        }
    }

    public OcrEngineKind Kind => OcrEngineKind.Tesseract;

    public bool IsAvailable => _engine is not null;

    public string StatusDescription { get; } =
        "Tesseract 不可用";

    public async Task<string> RecognizeAsync(
        OcrImage image,
        CancellationToken cancellationToken)
    {
        if (_engine is null)
        {
            throw new InvalidOperationException("Tesseract OCR 不可用。");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var bytes = image.PngBytes.ToArray();
                    try
                    {
                        using var pix = Pix.LoadFromMemory(bytes);
                        using var page = _engine.Process(
                            pix,
                            PageSegMode.Auto);
                        cancellationToken.ThrowIfCancellationRequested();
                        var text = page.GetText();

                        // GetText is the expensive part, so a cancellation that
                        // lands while it runs must still be observed. Otherwise
                        // the caller receives a successful result for an
                        // operation the user already cancelled.
                        cancellationToken.ThrowIfCancellationRequested();
                        return text;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                    }
                },
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _gate.Dispose();
    }
}
