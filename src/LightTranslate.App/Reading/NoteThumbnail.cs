using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace LightTranslate.App;

/// <summary>以原图字节数组为弱键。修改标题或评论时共用缩略图，关文档时可以一起回收。</summary>
public sealed class NoteThumbnail : IValueConverter
{
    private readonly ConditionalWeakTable<byte[], BitmapImage> _cache = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] bytes || bytes.Length == 0) return DependencyProperty.UnsetValue;
        try { return _cache.GetValue(bytes, Decode); }
        catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or ArgumentException)
        {
            return DependencyProperty.UnsetValue;
        }
    }

    private static BitmapImage Decode(byte[] bytes) => Read(bytes, 144, 112);

    internal static BitmapImage Read(byte[] bytes, int maxWidth, int maxHeight)
    {
        using var stream = new MemoryStream(bytes, false);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        stream.Position = 0;
        var thumb = new BitmapImage();
        thumb.BeginInit();
        thumb.StreamSource = stream;
        thumb.CacheOption = BitmapCacheOption.OnLoad;
        if (width > maxWidth || height > maxHeight)
        {
            if ((long)width * maxHeight >= (long)height * maxWidth) thumb.DecodePixelWidth = maxWidth;
            else thumb.DecodePixelHeight = maxHeight;
        }
        thumb.EndInit();
        thumb.Freeze();
        return thumb;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
