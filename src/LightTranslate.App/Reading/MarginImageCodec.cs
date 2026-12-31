using System.IO;
using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using Brushes = System.Windows.Media.Brushes;
using DataFormats = System.Windows.DataFormats;
using IDataObject = System.Windows.IDataObject;

namespace LightTranslate.App;

/// <summary>只在用户粘贴或选图时读取图片。解码后按像素重新编码，不带源路径、外链或截图元数据。</summary>
internal static class MarginImageCodec
{
    internal sealed class Batch(int count, Func<MarginPicture[]> decode, Action? release = null) : IDisposable
    {
        private Action? _release = release;
        internal int Count => count;
        internal MarginPicture[] Decode() => decode();
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    internal static Batch? Capture(IDataObject? data, bool preferText)
    {
        if (data == null) return null;
        // 个别截图工具同时声明空的 CF_UNICODETEXT。实际有文字时才交回编辑框。
        bool TextIn(string format) => data.GetDataPresent(format, false) &&
            data.GetData(format, false) is not (null or "");
        if (preferText && (TextIn(DataFormats.UnicodeText) || TextIn(DataFormats.Text))) return null;
        Batch? Raw(string format, bool dib = false)
        {
            if (!data.GetDataPresent(format, false)) return null;
            object? raw;
            try { raw = data.GetData(format, false); }
            // OLE 可能声明某种格式却无法交出句柄，继续尝试同一对象中的备用位图。
            catch (System.Runtime.InteropServices.ExternalException) { return null; }
            if (raw is byte[] bytes) return bytes.Length == 0 ? null : Encoded(new MemoryStream(bytes, false), dib);
            if (raw is not Stream { CanSeek: true, Length: > 0 } stream) return null;
            var original = stream.Position;
            try { return Encoded(stream, dib); }
            finally { stream.Position = original; }
        }
        var encoded = Raw("PNG") ?? Raw("image/png") ?? Raw("image/jpeg") ?? Raw("JFIF") ??
            Raw("image/jpg") ?? Raw("image/bmp");
        if (encoded != null) return encoded;
        if (data.GetDataPresent(DataFormats.Bitmap, true) &&
            data.GetData(DataFormats.Bitmap, true) is BitmapSource image)
        {
            MarginImageReader.CheckSize(image.PixelWidth, image.PixelHeight);
            var snapshot = image.IsFrozen ? image : new WriteableBitmap(image);
            if (!snapshot.IsFrozen) snapshot.Freeze();
            return new(1, () => [Normalize(snapshot)]);
        }
        if (data.GetDataPresent(DataFormats.FileDrop, false) &&
            data.GetData(DataFormats.FileDrop, false) is string[] { Length: > 0 } paths &&
            paths.All(path => IsImageFile(path) && !path.StartsWith('\\') &&
                new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network))
            return Files(paths);
        const int cfDibV5 = 17;
        return Raw(DataFormats.Dib, true) ?? Raw(DataFormats.GetDataFormat(cfDibV5).Name, true);
    }

    internal static bool IsImageFile(string path) => Path.IsPathFullyQualified(path) &&
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp";

    internal static Batch Files(string[] paths) => new(paths.Length, () => paths.Select(ReadFile).ToArray());

    // OLE 数据对象只能在发起粘贴的 STA 线程读取。后台任务只持有自己的内存副本。
    private static Batch Encoded(Stream stream, bool dib)
    {
        if (stream.Length is <= 0 or > MarginImageReader.MaxEncoded)
            throw new InvalidDataException("单张图片大小不能超过 32 MB。");
        stream.Position = 0;
        var length = (int)stream.Length + (dib ? 14 : 0);
        var bytes = ArrayPool<byte>.Shared.Rent(length);
        void Release() => ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        try
        {
            var start = dib ? 14 : 0;
            stream.ReadExactly(bytes.AsSpan(start, length - start));
            if (dib) MarginImageReader.AddBitmapHeader(bytes.AsSpan(0, length));
            return new(1, () => [MarginImageReader.Read(new MemoryStream(bytes, 0, length, false))], Release);
        }
        catch
        {
            Release();
            throw;
        }
    }

    internal static MarginPicture ReadFile(string path)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return MarginImageReader.Read(source);
    }

    internal static MarginPicture Normalize(BitmapSource source)
    {
        MarginImageReader.CheckSize(source.PixelWidth, source.PixelHeight);
        var w = source.PixelWidth;
        var h = source.PixelHeight;
        var bytes = Png(w, h, drawing => drawing.DrawImage(source, new Rect(0, 0, w, h)));
        return new MarginPicture(Guid.NewGuid(), bytes);
    }

    internal static byte[] Png(int width, int height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            draw(context);
        }
        var edge = Math.Min(MarginPicture.MaxSide, Math.Max(width, height));
        while (edge > 0)
        {
            var scale = (double)edge / Math.Max(width, height);
            var x = Math.Max(1, (int)Math.Round(width * scale));
            var y = Math.Max(1, (int)Math.Round(height * scale));
            visual.Transform = new ScaleTransform((double)x / width, (double)y / height);
            var target = new RenderTargetBitmap(x, y, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            if (buffer.Length <= MarginPicture.MaxPngBytes) return buffer.ToArray();
            edge = (int)(edge * Math.Sqrt((double)MarginPicture.MaxPngBytes / buffer.Length) * .97);
        }
        throw new InvalidDataException("图片超过保存上限，请尝试截取局部。");
    }
}
