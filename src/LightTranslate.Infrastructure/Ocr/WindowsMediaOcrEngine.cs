using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LightTranslate.Core.Ocr;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace LightTranslate.Infrastructure.Ocr;

public sealed class WindowsMediaOcrEngine : IOcrEngine
{
    private const int AppModelErrorNoPackage = 15700;
    private readonly OcrEngine? _engine;

    public WindowsMediaOcrEngine()
    {
        if (!HasPackageIdentity())
        {
            StatusDescription =
                "Windows OCR 不可用（当前进程没有 MSIX 包身份）";
            return;
        }

        try
        {
            var language = new Language("en-US");
            _engine = OcrEngine.TryCreateFromLanguage(language);
            StatusDescription = _engine is not null
                ? "Windows Media OCR · English"
                : "Windows OCR 不可用（缺少英语识别能力）";
        }
        catch (Exception)
        {
            StatusDescription = "Windows OCR 初始化失败";
        }
    }

    public OcrEngineKind Kind => OcrEngineKind.WindowsMediaOcr;

    public bool IsAvailable => _engine is not null;

    public string StatusDescription { get; } =
        "Windows OCR 不可用";

    public async Task<string> RecognizeAsync(
        OcrImage image,
        CancellationToken cancellationToken)
    {
        if (_engine is null)
        {
            throw new InvalidOperationException("Windows OCR 不可用。");
        }

        if (image.Width > OcrEngine.MaxImageDimension ||
            image.Height > OcrEngine.MaxImageDimension)
        {
            throw new InvalidOperationException("截图尺寸超过 Windows OCR 限制。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var randomAccessStream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(randomAccessStream))
        {
            var bytes = image.PngBytes.ToArray();
            try
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            writer.DetachStream();
        }

        randomAccessStream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(randomAccessStream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied);
        cancellationToken.ThrowIfCancellationRequested();
        var result = await _engine.RecognizeAsync(bitmap);
        cancellationToken.ThrowIfCancellationRequested();
        return string.Join(
            Environment.NewLine,
            result.Lines.Select(line => line.Text));
    }

    private static bool HasPackageIdentity()
    {
        uint length = 0;
        var result = GetCurrentPackageFullName(ref length, null);
        if (result == AppModelErrorNoPackage)
        {
            return false;
        }

        if (result != 122 || length == 0)
        {
            return result == 0;
        }

        var packageName = new StringBuilder((int)length);
        return GetCurrentPackageFullName(ref length, packageName) == 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(
        ref uint packageFullNameLength,
        StringBuilder? packageFullName);
}
