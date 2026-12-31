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
        if (data == null || preferText && (data.GetDataPresent(DataFormats.UnicodeText, false) ||
            data.GetDataPresent(DataFormats.Text, false))) return null;
        foreach (var format in new[] { "PNG", "image/png" })
        {
            if (!data.GetDataPresent(format, false)) continue;
            var raw = data.GetData(format, false);
            if (raw is byte[] bytes) return Encoded(new MemoryStream(bytes, false));
            if (raw is Stream stream)
            {
                if (!stream.CanSeek) continue;
                var original = stream.Position;
                try { return Encoded(stream); }
                finally { stream.Position = original; }
            }
        }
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
        return null;
    }

    internal static bool IsImageFile(string path) => Path.IsPathFullyQualified(path) &&
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp";

    internal static Batch Files(string[] paths) => new(paths.Length, () => paths.Select(ReadFile).ToArray());

    // OLE 数据对象只能在发起粘贴的 STA 线程读取。后台任务只持有自己的内存副本。
    private static Batch Encoded(Stream stream)
    {
        if (stream.Length is <= 0 or > MarginImageReader.MaxEncoded)
            throw new InvalidDataException("单张图片大小不能超过 32 MB。");
        stream.Position = 0;
        var length = (int)stream.Length;
        var bytes = ArrayPool<byte>.Shared.Rent(length);
        void Release() => ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        try
        {
            stream.ReadExactly(bytes.AsSpan(0, length));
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
