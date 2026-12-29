using System.IO;
using LightTranslate.Core.Ocr;
using LightTranslate.Infrastructure.Ocr;

namespace LightTranslate.Infrastructure.Tests.Ocr;

public sealed class TesseractOcrEngineTests
{
    [Fact]
    public async Task RecognizeAsync_ReadsBundledEnglishTestImage()
    {
        var tessdata = Path.Combine(
            AppContext.BaseDirectory,
            "tessdata");
        var imagePath = Path.Combine(
            AppContext.BaseDirectory,
            "assets",
            "ocr-test.png");
        using var engine = new TesseractOcrEngine(tessdata);
        using var image = new OcrImage(
            await File.ReadAllBytesAsync(imagePath),
            1100,
            240);

        Assert.True(
            engine.IsAvailable,
            engine.StatusDescription);
        var text = await engine.RecognizeAsync(
            image,
            CancellationToken.None);

        Assert.Contains(
            "Academic research improves patient care",
            text,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "Local OCR keeps screenshots private",
            text,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RecognizeAsync_WithNonAsciiTessdataPath_UsesAsciiFallback()
    {
        var source = Path.Combine(
            AppContext.BaseDirectory,
            "tessdata",
            "eng.traineddata");
        var directory = Path.Combine(
            Path.GetTempPath(),
            "轻译-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.Copy(
                source,
                Path.Combine(directory, "eng.traineddata"));
            using var engine = new TesseractOcrEngine(directory);
            using var image = new OcrImage(
                await File.ReadAllBytesAsync(
                    Path.Combine(
                        AppContext.BaseDirectory,
                        "assets",
                        "ocr-test.png")),
                1100,
                240);

            Assert.True(
                engine.IsAvailable,
                engine.StatusDescription);
            var text = await engine.RecognizeAsync(
                image,
                CancellationToken.None);
            Assert.Contains(
                "Local OCR keeps screenshots private",
                text,
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constructor_ReportsMissingLanguageData()
    {
        using var engine = new TesseractOcrEngine(
            Path.Combine(
                AppContext.BaseDirectory,
                "missing-tessdata"));

        Assert.False(engine.IsAvailable);
        Assert.Contains(
            "eng.traineddata",
            engine.StatusDescription);
    }
}
