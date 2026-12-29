using System.Security.Cryptography;

namespace LightTranslate.Core.Ocr;

public sealed class OcrImage : IDisposable
{
    private byte[]? _pngBytes;

    public OcrImage(byte[] pngBytes, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (pngBytes.Length == 0)
        {
            throw new ArgumentException(
                "图像数据不能为空。",
                nameof(pngBytes));
        }

        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "图像尺寸必须大于零。");
        }

        _pngBytes = pngBytes;
        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    public ReadOnlyMemory<byte> PngBytes =>
        _pngBytes is not null
            ? _pngBytes
            : throw new ObjectDisposedException(nameof(OcrImage));

    public void Dispose()
    {
        if (_pngBytes is null)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(_pngBytes);
        _pngBytes = null;
    }
}
