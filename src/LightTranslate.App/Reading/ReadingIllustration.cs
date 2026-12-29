using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Documents;

namespace LightTranslate.App;

/// <summary>只为当前可见的图表加载位图。复用虚拟化行时使上一行的迟到结果失效。</summary>
public sealed class ReadingIllustration : System.Windows.Controls.Image
{
    public static System.Windows.Data.IValueConverter HasImage { get; } = new ImagePredicate();
    private sealed class ImagePredicate : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type target, object parameter, System.Globalization.CultureInfo culture) =>
            value is ImageSource;
        public object ConvertBack(object value, Type target, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private CancellationTokenSource? _load;
    public static readonly DependencyProperty BlockProperty = DependencyProperty.Register(nameof(Block),
        typeof(DocumentBlock), typeof(ReadingIllustration),
        new PropertyMetadata(null, (element, _) => ((ReadingIllustration)element).Refresh()));

    public DocumentBlock? Block
    {
        get => (DocumentBlock?)GetValue(BlockProperty);
        set => SetValue(BlockProperty, value);
    }

    public ReadingIllustration()
    {
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) =>
        {
            _load?.Cancel();
            Source = null;
        };
        Stretch = Stretch.Uniform;
        Cursor = System.Windows.Input.Cursors.Hand;
        ToolTip = "点击 PDF 图表或公式，截取原图并记录笔记。";
        StretchDirection = System.Windows.Controls.StretchDirection.DownOnly;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    private async void Refresh()
    {
        _load?.Cancel();
        Source = null;
        if (!IsLoaded || Window.GetWindow(this) is not ReadingWindow window ||
            Block is not { } block || block.Kind is not (DocumentBlockKind.Table or
                DocumentBlockKind.Figure or DocumentBlockKind.Formula)) return;
        using var request = _load = new CancellationTokenSource();
        try
        {
            await Task.Delay(55, request.Token);
            var source = await window.LoadIllustrationAsync(block, request.Token);
            if (!request.IsCancellationRequested && Block == block)
            {
                Source = source;
                if (source is not null) window.IllustrationReady(this, block);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 不可信或损坏的图片仅显示原始块及其定位信息。
        }
        finally
        {
            if (ReferenceEquals(_load, request)) _load = null;
        }
    }

    internal static BitmapSource? ReadFigure(string directory, string markdown)
    {
        var i = markdown.IndexOf("](", StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(directory) || !markdown.StartsWith("![", StringComparison.Ordinal) ||
            !markdown.EndsWith(')') || i < 0)
            return null;
        var target = markdown[(i + 2)..^1].Trim().Trim('<', '>');
        // 不接触网络 URL、UNC、盘符或父目录。用文件流防止 URI 解码后跳出当前目录。
        if (target.Length == 0 || target.Contains(':') || Path.IsPathRooted(target) ||
            !Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var path = Path.GetFullPath(target, root);
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".." || relative.StartsWith(@"..\", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative) ||
            Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp"))
            return null;
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 24 * 1024 * 1024) return null;
        using var stream = File.OpenRead(path);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if ((long)frame.PixelWidth * frame.PixelHeight > 40_000_000 || frame.PixelWidth == 0) return null;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = Math.Min(1440, frame.PixelWidth);
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static BitmapSource? Region(DocumentBitmap? page, DocumentBlock block)
    {
        if (page is null || block.Rect.IsEmpty || page.WidthPixels <= 0 || page.HeightPixels <= 0 ||
            page.Stride < page.WidthPixels * 4 || (long)page.Stride * page.HeightPixels > page.Pixels.LongLength) return null;
        var margin = block.Kind == DocumentBlockKind.Formula ? (int)Math.Ceiling(6 * page.Scale) : 2;
        var left = Math.Clamp((int)Math.Floor(block.Rect.Left * page.Scale) - margin, 0, page.WidthPixels);
        var top = Math.Clamp((int)Math.Floor(block.Rect.Top * page.Scale) - margin, 0, page.HeightPixels);
        var right = Math.Clamp((int)Math.Ceiling(block.Rect.Right * page.Scale) + margin, 0, page.WidthPixels);
        var bottom = Math.Clamp((int)Math.Ceiling(block.Rect.Bottom * page.Scale) + margin, 0, page.HeightPixels);
        var width = right - left;
        var height = bottom - top;
        if (width < 4 || height < 4 || (long)width * height > 20_000_000) return null;
        var stride = 4 * width;
        var region = new byte[stride * height];
        for (var y = 0; y < height; y++)
            Buffer.BlockCopy(page.Pixels, (y + top) * page.Stride + left * 4, region, y * stride, stride);

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, region, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
