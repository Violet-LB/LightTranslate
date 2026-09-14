using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;

namespace LightTranslate.App;

internal sealed class ScreenCaptureService
{
    private const double MaximumPixelArea = 40_000_000;

    internal OcrImage Capture(ScreenRect region)
    {
        var left = (int)Math.Floor(region.Left);
        var top = (int)Math.Floor(region.Top);
        var width = (int)Math.Ceiling(region.Right) - left;
        var height = (int)Math.Ceiling(region.Bottom) - top;
        if (width < 5 || height < 5)
        {
            throw new OcrException(
                OcrFailureKind.CaptureTooSmall,
                "框选范围太小。");
        }

        if ((double)width * height > MaximumPixelArea)
        {
            throw new OcrException(
                OcrFailureKind.RecognitionFailed,
                "框选范围过大，请缩小范围。");
        }

        try
        {
            using var bitmap = new System.Drawing.Bitmap(
                width,
                height,
                PixelFormat.Format32bppArgb);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(
                    left,
                    top,
                    0,
                    0,
                    new System.Drawing.Size(width, height),
                    System.Drawing.CopyPixelOperation.SourceCopy);
            }

            using var stream = new MemoryStream();
            try
            {
                bitmap.Save(stream, ImageFormat.Png);
                return new OcrImage(
                    stream.ToArray(),
                    width,
                    height);
            }
            finally
            {
                if (stream.TryGetBuffer(out var buffer) &&
                    buffer.Array is not null)
                {
                    CryptographicOperations.ZeroMemory(
                        buffer.Array.AsSpan());
                }
            }
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new OcrException(
                OcrFailureKind.ProtectedCapture,
                "截图受系统保护，无法识别。",
                exception);
        }
        catch (ExternalException exception)
        {
            throw new OcrException(
                OcrFailureKind.ProtectedCapture,
                "截图受系统保护，无法识别。",
                exception);
        }
    }
}
