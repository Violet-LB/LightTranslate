using LightTranslate.Core.Ocr;
using LightTranslate.Infrastructure.Ocr;

namespace LightTranslate.Infrastructure.Tests.Ocr;

public sealed class FallbackOcrServiceTests
{
    [Fact]
    public async Task RecognizeAsync_PrefersWindowsEngine()
    {
        var windows = new FakeEngine(
            OcrEngineKind.WindowsMediaOcr,
            isAvailable: true,
            "Windows text");
        var tesseract = new FakeEngine(
            OcrEngineKind.Tesseract,
            isAvailable: true,
            "Tesseract text");
        using var service = new FallbackOcrService(windows, tesseract);
        using var image = new OcrImage([1], 1, 1);

        var result = await service.RecognizeAsync(
            image,
            CancellationToken.None);

        Assert.Equal(OcrEngineKind.WindowsMediaOcr, result.Engine);
        Assert.Equal("Windows text", result.Text);
        Assert.Equal(1, windows.CallCount);
        Assert.Equal(0, tesseract.CallCount);
    }

    [Fact]
    public async Task RecognizeAsync_FallsBackWhenWindowsEngineFails()
    {
        var windows = new FakeEngine(
            OcrEngineKind.WindowsMediaOcr,
            isAvailable: true,
            exception: new InvalidOperationException());
        var tesseract = new FakeEngine(
            OcrEngineKind.Tesseract,
            isAvailable: true,
            "Fallback text");
        using var service = new FallbackOcrService(windows, tesseract);
        using var image = new OcrImage([1], 1, 1);

        var result = await service.RecognizeAsync(
            image,
            CancellationToken.None);

        Assert.Equal(OcrEngineKind.Tesseract, result.Engine);
        Assert.Equal("Fallback text", result.Text);
    }

    [Fact]
    public async Task RecognizeAsync_RejectsResultWithoutEnglish()
    {
        using var service = new FallbackOcrService(
            new FakeEngine(
                OcrEngineKind.WindowsMediaOcr,
                isAvailable: false,
                string.Empty),
            new FakeEngine(
                OcrEngineKind.Tesseract,
                isAvailable: true,
                "12345"));
        using var image = new OcrImage([1], 1, 1);

        var exception = await Assert.ThrowsAsync<OcrException>(
            () => service.RecognizeAsync(
                image,
                CancellationToken.None));

        Assert.Equal(OcrFailureKind.NoEnglishText, exception.Kind);
    }

    [Fact]
    public async Task RecognizeAsync_DoesNotRerunTesseractForResultWithoutEnglish()
    {
        var windows = new FakeEngine(
            OcrEngineKind.WindowsMediaOcr,
            isAvailable: true,
            "12345");
        var tesseract = new FakeEngine(
            OcrEngineKind.Tesseract,
            isAvailable: true,
            "Fallback text");
        using var service = new FallbackOcrService(windows, tesseract);
        using var image = new OcrImage([1], 1, 1);

        var exception = await Assert.ThrowsAsync<OcrException>(
            () => service.RecognizeAsync(
                image,
                CancellationToken.None));

        // 「识别成功但没有英文」是对图像内容的判断，不是引擎故障。把它当成
        // 引擎失败会白跑一遍 Tesseract，并在两个引擎都无所得时误报「引擎不可用」。
        Assert.Equal(OcrFailureKind.NoEnglishText, exception.Kind);
        Assert.Equal(0, tesseract.CallCount);
    }

    [Fact]
    public async Task RecognizeAsync_ReportsUnavailableWhenNoEngineExists()
    {
        using var service = new FallbackOcrService(
            new FakeEngine(
                OcrEngineKind.WindowsMediaOcr,
                isAvailable: false,
                string.Empty),
            new FakeEngine(
                OcrEngineKind.Tesseract,
                isAvailable: false,
                string.Empty));
        using var image = new OcrImage([1], 1, 1);

        var exception = await Assert.ThrowsAsync<OcrException>(
            () => service.RecognizeAsync(
                image,
                CancellationToken.None));

        Assert.Equal(OcrFailureKind.EngineUnavailable, exception.Kind);
        Assert.False(service.Status.IsAvailable);
    }

    private sealed class FakeEngine : IOcrEngine
    {
        private readonly string _text;
        private readonly Exception? _exception;

        internal FakeEngine(
            OcrEngineKind kind,
            bool isAvailable,
            string text = "",
            Exception? exception = null)
        {
            Kind = kind;
            IsAvailable = isAvailable;
            _text = text;
            _exception = exception;
        }

        internal int CallCount { get; private set; }

        public OcrEngineKind Kind { get; }

        public bool IsAvailable { get; }

        public string StatusDescription => Kind.ToString();

        public Task<string> RecognizeAsync(
            OcrImage image,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return _exception is not null
                ? Task.FromException<string>(_exception)
                : Task.FromResult(_text);
        }
    }
}
