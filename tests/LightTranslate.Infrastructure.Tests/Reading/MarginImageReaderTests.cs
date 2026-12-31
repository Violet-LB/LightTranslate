using System.Buffers.Binary;
using System.IO;
using LightTranslate.Infrastructure.Reading;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Tests.Reading;

public sealed class MarginImageReaderTests
{
    private static readonly SKColor[] Palette = [SKColors.Red, SKColors.Blue, SKColors.Green, SKColors.Yellow];

    private static byte[] OrientedJpeg(byte orientation)
    {
        using var source = new SKBitmap(120, 60);
        using (var canvas = new SKCanvas(source))
        using (var paint = new SKPaint())
        {
            for (var i = 0; i < 4; i++)
            {
                paint.Color = Palette[i];
                canvas.DrawRect(i % 2 * 60, i / 2 * 30, 60, 30, paint);
            }
        }
        using var jpeg = source.Encode(SKEncodedImageFormat.Jpeg, 97);
        var bytes = jpeg.ToArray();
        // 唯一的 EXIF 标签是方向。四角颜色可以同时检查旋转与翻转。
        byte[] header =
        [
            0xff, 0xe1, 0, 34, 0x45, 0x78, 0x69, 0x66, 0, 0,
            0x49, 0x49, 42, 0, 8, 0, 0, 0, 1, 0,
            0x12, 1, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, 0, 0, 0, 0
        ];
        return [.. bytes.AsSpan(0, 2), .. header, .. bytes.AsSpan(2)];
    }

    [Theory]
    [InlineData(1, "0123")]
    [InlineData(2, "1032")]
    [InlineData(3, "3210")]
    [InlineData(4, "2301")]
    [InlineData(5, "0213")]
    [InlineData(6, "2031")]
    [InlineData(7, "3120")]
    [InlineData(8, "1302")]
    public void ConvertsJpegOrientationToPixelsAndDropsSourceMetadata(byte orientation, string expected)
    {
        var input = OrientedJpeg(orientation);
        var picture = MarginImageReader.Read(new MemoryStream(input));
        Assert.True(picture.IsValid());
        Assert.Equal(-1, picture.Preview.AsSpan().IndexOf("Exif"u8));
        using var result = SKBitmap.Decode(picture.Preview);
        Assert.Equal(orientation < 5 ? 120 : 60, result.Width);
        Assert.Equal(orientation < 5 ? 60 : 120, result.Height);
        for (var i = 0; i < 4; i++)
        {
            var corner = result.GetPixel((i % 2 * 2 + 1) * result.Width / 4, (i / 2 * 2 + 1) * result.Height / 4);
            var reference = Palette[expected[i] - '0'];
            Assert.InRange(Math.Abs(corner.Red - reference.Red), 0, 4);
            Assert.InRange(Math.Abs(corner.Green - reference.Green), 0, 4);
            Assert.InRange(Math.Abs(corner.Blue - reference.Blue), 0, 4);
        }
    }

    [Theory]
    [InlineData(16, 9, 16, 9)]
    [InlineData(4000, 1000, 2048, 512)]
    [InlineData(2560, 1440, 2048, 1152)]
    [InlineData(1, 8192, 1, 2048)]
    [InlineData(900, 3600, 512, 2048)]
    public void PreservesAspectAndCompositesTransparencyOnPaper(int width, int height, int resultWidth, int resultHeight)
    {
        using var input = new SKBitmap(width, height);
        input.Erase(SKColors.Transparent);
        using var png = input.Encode(SKEncodedImageFormat.Png, 100);
        var picture = MarginImageReader.Read(new MemoryStream(png.ToArray()));
        using var result = SKBitmap.Decode(picture.Preview);
        Assert.Equal(resultWidth, result.Width);
        Assert.Equal(resultHeight, result.Height);
        Assert.Equal(SKColors.White, result.GetPixel(0, 0));
        Assert.Equal(SKColors.White, result.GetPixel(result.Width - 1, result.Height - 1));
        Assert.True(picture.IsValid());
        Assert.Equal(picture.Preview.Length, picture.Size);
    }

    [Theory]
    [InlineData(-1, 120)]
    [InlineData(1, 0)]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(16385, 100)]
    [InlineData(6000, 6000)]
    public void OversizedDimensionsRejectedBeforeAllocation(int width, int height) =>
        Assert.Throws<InvalidDataException>(() => MarginImageReader.CheckSize(width, height));

    [Fact]
    public void CorruptOrTruncatedContentDoesNotBecomeABlankNote()
    {
        var jpeg = OrientedJpeg(6);
        Assert.Throws<InvalidDataException>(() => MarginImageReader.Read(new MemoryStream()));
        Assert.Throws<InvalidDataException>(() => MarginImageReader.Read(new MemoryStream([1, 2, 3, 4])));
        Assert.Throws<InvalidDataException>(() => MarginImageReader.Read(new MemoryStream(jpeg[..(jpeg.Length / 2)])));
    }

    [Fact]
    public void WindowsBitmapCanBeAttachedWithoutPngClipboardFormat()
    {
        var bmp = new byte[70];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), 70);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(18), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(22), 2);
        bmp[26] = 1;
        bmp[28] = 24;
        bmp[56] = 255;
        var picture = MarginImageReader.Read(new MemoryStream(bmp));
        using var result = SKBitmap.Decode(picture.Preview);
        Assert.Equal(SKColors.Red, result.GetPixel(0, 1));
        Assert.True(picture.IsValid());
        var dib = bmp.ToArray();
        Array.Clear(dib, 0, 14);
        MarginImageReader.AddBitmapHeader(dib);
        Assert.Equal(bmp, dib);
        Assert.Throws<InvalidDataException>(() => MarginImageReader.AddBitmapHeader(dib[..^1]));
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(22), int.MinValue);
        Assert.Throws<InvalidDataException>(() => MarginImageReader.AddBitmapHeader(dib));
    }
}
