using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;

namespace LightTranslate.App;

internal sealed class ScreenCaptureService
{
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

        if ((double)width * height > OcrImageSizePolicy.MaximumPixelArea)
        {
            throw new OcrException(
                OcrFailureKind.RecognitionFailed,
                "框选范围过大，请缩小范围。");
        }

        try
        {
            using var captured = CaptureScreen(
                left,
                top,
                width,
                height);

            if (!OcrImageSizePolicy.TryGetUpscaledSize(
                    width,
                    height,
                    out var scaledWidth,
                    out var scaledHeight))
            {
                return EncodePng(captured, width, height);
            }

            // 小区域的字形只有几个像素高，上下标与帽子会在 Tesseract 的 LSTM
            // 与视觉模型的内部缩放里一起丢掉。放大后的 PNG 同时用于本机识别
            // 和视觉请求，所以两条链路一起受益。
            TechnicalDiagnostics.Write(
                "ocr_image_upscaled",
                new { width, height, scaledWidth, scaledHeight });

            using var scaled = Upscale(
                captured,
                scaledWidth,
                scaledHeight);
            return EncodePng(scaled, scaledWidth, scaledHeight);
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

    private static System.Drawing.Bitmap CaptureScreen(
        int left,
        int top,
        int width,
        int height)
    {
        var bitmap = new System.Drawing.Bitmap(
            width,
            height,
            PixelFormat.Format32bppArgb);
        try
        {
            using var graphics =
                System.Drawing.Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(
                left,
                top,
                0,
                0,
                new System.Drawing.Size(width, height),
                System.Drawing.CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static System.Drawing.Bitmap Upscale(
        System.Drawing.Bitmap source,
        int width,
        int height)
    {
        var bitmap = new System.Drawing.Bitmap(
            width,
            height,
            PixelFormat.Format32bppArgb);
        try
        {
            using var graphics =
                System.Drawing.Graphics.FromImage(bitmap);
            graphics.InterpolationMode =
                InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // 屏幕像素是不透明的，SourceCopy 保证是整体替换而不是混合，
            // 避免预乘 alpha 在缩放采样时渗出边缘。
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(source, 0, 0, width, height);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static OcrImage EncodePng(
        System.Drawing.Bitmap bitmap,
        int width,
        int height)
    {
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
}
