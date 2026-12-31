using System.Buffers.Binary;
using LightTranslate.Core.Reading;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>只解码一帧，保留 EXIF 方向，不将来源信息写进笔记。逐张释放解码缓冲。</summary>
public static class MarginImageReader
{
    public const int MaxEncoded = 32 * 1024 * 1024;

    // 部分桌面应用只给 CF_DIB，没有 BMP 文件头。仅接收无调色板的标准真彩色位图。
    // 输入前 14 个字节由调用者预留，数据始终交给同一个受尺寸限制的图片解码器。
    public static void AddBitmapHeader(Span<byte> file)
    {
        const int prefix = 14;
        if (file.Length < prefix + 40 || file.Length > MaxEncoded)
            throw new InvalidDataException("位图大小无效。");
        var dib = file[prefix..];
        var header = BinaryPrimitives.ReadInt32LittleEndian(dib);
        var w = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        var h = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
        var planes = BinaryPrimitives.ReadUInt16LittleEndian(dib[12..]);
        var depth = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        var compression = BinaryPrimitives.ReadInt32LittleEndian(dib[16..]);
        var palette = BinaryPrimitives.ReadUInt32LittleEndian(dib[32..]);
        if (header is not (40 or 108 or 124) || header > dib.Length || h == int.MinValue ||
            planes != 1 || depth is not (24 or 32) || compression is not (0 or 3) || palette != 0)
            throw new InvalidDataException("请将图片另存为 PNG 或 JPEG 后插入。");
        CheckSize(w, Math.Abs(h));
        var offset = prefix + header + (header == 40 && compression == 3 ? 12 : 0);
        var stride = ((long)w * depth + 31) / 32 * 4;
        if (offset + stride * Math.Abs(h) > file.Length) throw new InvalidDataException("剪贴板中的位图不完整。");
        file[..prefix].Clear();
        "BM"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file[2..], file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file[10..], offset);
    }

    public static async Task SavePreviewAsync(string target, MarginPicture picture, CancellationToken token)
    {
        if (!Path.GetExtension(target).Equals(".png", StringComparison.OrdinalIgnoreCase) || !picture.IsValid())
            throw new InvalidDataException("请选择 PNG 文件。");
        var path = Path.GetFullPath(target);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, picture.Preview, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void CheckSize(int width, int height)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || (long)width * height > 32_000_000)
            throw new InvalidDataException("图片尺寸过大，请先截取需要的部分。");
    }

    public static MarginPicture Read(Stream stream)
    {
        if (!stream.CanSeek || stream.Length is <= 0 or > MaxEncoded)
            throw new InvalidDataException("单张图片大小不能超过 32 MB。");
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Bmp))
            throw new InvalidDataException("请选择可读取的 PNG、JPEG 或 BMP 图片。");
        var w = codec.Info.Width;
        var h = codec.Info.Height;
        CheckSize(w, h);
        using var original = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (codec.GetPixels(original.Info, original.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("无法完整读取图片，请重新复制或选择其他文件。");
        var orientation = codec.EncodedOrigin;
        var sideways = orientation is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var edge = Math.Min(MarginPicture.MaxSide, Math.Max(w, h));
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        while (edge > 0)
        {
            var scale = (double)edge / Math.Max(w, h);
            var x = Math.Max(1, (int)Math.Round(w * scale));
            var y = Math.Max(1, (int)Math.Round(h * scale));
            using var target = new SKBitmap(new SKImageInfo(sideways ? y : x, sideways ? x : y,
                SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(target))
            {
                canvas.Clear(SKColors.White);
                canvas.Translate(target.Width / 2f, target.Height / 2f);
                canvas.RotateDegrees(orientation switch
                {
                    SKEncodedOrigin.BottomRight or SKEncodedOrigin.BottomLeft => 180,
                    SKEncodedOrigin.LeftTop or SKEncodedOrigin.LeftBottom => -90,
                    SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom => 90,
                    _ => 0
                });
                if (orientation is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomLeft or
                    SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom) canvas.Scale(-1, 1);
                canvas.DrawBitmap(original, new SKRect(-x / 2f, -y / 2f, x / 2f, y / 2f), paint);
            }
            using var pixels = target.PeekPixels();
            using var png = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up, 4));
            if (png == null || png.Size == 0) throw new InvalidDataException("无法生成笔记配图。");
            if (png.Size <= MarginPicture.MaxPngBytes) return new MarginPicture(Guid.NewGuid(), png.ToArray());
            edge = (int)(edge * Math.Sqrt((double)MarginPicture.MaxPngBytes / png.Size) * .97);
        }
        throw new InvalidDataException("图片超过保存上限，请尝试截取局部。");
    }
}
