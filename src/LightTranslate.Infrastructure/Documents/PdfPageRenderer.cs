using System.Windows;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Documents;
using PDFtoImage;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// 用 PDFtoImage（内置 PDFium）把 PDF 页渲染成 BGRA32 位图。
///
/// 线程模型：<see cref="IDocumentPageRenderer.RenderPage"/> 会被 UI 线程按需调用，用户
/// 快速翻页时可能重入。PDFtoImage 的 <c>Conversion</c> 在内部按 Stream 缓存 PDFium 文档，
/// 同一个文档句柄不可跨线程并发使用，因此这里同时做两件事：
/// ① 每次渲染都新开一个只读 FileStream（不共享句柄）；② 用一把静态锁把渲染串行化
/// （不同 <see cref="PdfPageRenderer"/> 实例也必须互斥，锁因此是静态的）。
/// 导出等操作按路径、页码和 DPI 复用最近的原始像素。连续阅读已维护相邻页缓存，
/// 直接生成显示位图，避免在两个缓存里同时持有大幅原页。
/// </summary>
public sealed class PdfPageRenderer : IDocumentPageRenderer
{
    /// <summary>缓存页数上限。</summary>
    public const int DefaultCacheCapacity = 4;

    /// <summary>最小缩放（位图像素 ÷ PDF 点）。</summary>
    public const double MinScale = 0.5;

    /// <summary>最大缩放。</summary>
    public const double MaxScale = 4.0;

    /// <summary>DPI 换算基准：1 点 = 1/72 英寸。</summary>
    public const double PointsPerInch = 72.0;

    /// <summary>所有实例共用一把渲染锁，理由见类型摘要。</summary>
    private static readonly object RenderGate = new();

    private readonly object _cacheGate = new();
    private readonly int _capacity;
    private readonly Dictionary<CacheKey, LinkedListNode<CacheEntry>> _index;
    private readonly LinkedList<CacheEntry> _lru = new();

    /// <summary>构造渲染器。</summary>
    /// <param name="cacheCapacity">缓存页数上限，小于 1 时退回 <see cref="DefaultCacheCapacity"/>。</param>
    public PdfPageRenderer(int cacheCapacity = DefaultCacheCapacity)
    {
        _capacity = cacheCapacity < 1 ? DefaultCacheCapacity : cacheCapacity;
        _index = new Dictionary<CacheKey, LinkedListNode<CacheEntry>>();
    }

    /// <summary>
    /// 渲染一页。Markdown 文档没有页面位图，直接返回 null；渲染失败也返回 null，
    /// 由调用方决定提示文案。
    ///
    /// 命中缓存时返回的是**同一个实例**（可能被多个调用方共享），
    /// 调用方只能读 <see cref="DocumentBitmap.Pixels"/>，不得改写。
    /// </summary>
    public DocumentBitmap? RenderPage(
        string path,
        DocumentKind kind,
        int pageNumber,
        double scale)
    {
        if (kind != DocumentKind.Pdf || pageNumber < 1)
        {
            return null;
        }

        if (!TryPrepare(path, out var normalized, out var stamp))
        {
            return null;
        }

        var dpi = ToDpi(scale);
        // Windows 路径不区分大小写，缓存键统一小写，避免同一文件两份缓存。
        var key = new CacheKey(normalized.ToLowerInvariant(), stamp, pageNumber, dpi);
        if (TryGetCached(key, out var cached))
        {
            return cached;
        }

        var bitmap = TryRender(normalized, pageNumber, dpi);
        if (bitmap is null)
        {
            return null;
        }

        AddCached(key, bitmap);
        return bitmap;
    }

    /// <summary>
    /// 连续阅读用的冻结页位图。调用方持有缓存，渲染器只在拷贝期间保留原始像素。
    /// </summary>
    public BitmapSource? RenderForReading(string path, int pageNumber, double scale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (pageNumber < 1 || !TryPrepare(path, out var normalized, out _)) return null;
        using var source = RenderBitmap(normalized, pageNumber, ToDpi(scale), token);
        token.ThrowIfCancellationRequested();
        if (source is null || source.Width <= 0 || source.Height <= 0) return null;

        var pixels = ToBgra(source, out var ownsBitmap);
        try
        {
            if (pixels.ColorType != SKColorType.Bgra8888 || pixels.GetPixels() == IntPtr.Zero) return null;
            var width = pixels.Width;
            var height = pixels.Height;
            var stride = pixels.RowBytes;
            var bytes = checked((height - 1) * stride + width * 4);
            var image = new WriteableBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            image.WritePixels(new Int32Rect(0, 0, width, height), pixels.GetPixels(), bytes, stride);
            image.Freeze();
            return image;
        }
        finally
        {
            if (ownsBitmap) pixels.Dispose();
        }
    }

    /// <summary>
    /// 渲染一页并编码成 PNG 字节。OCR 兜底需要 PNG（<see cref="Core.Ocr.OcrImage"/> 的
    /// 构造参数就是 PNG 字节），这条路径不进缓存：扫描件每页只识别一次。
    /// </summary>
    public byte[]? RenderPagePng(string path, int pageNumber, double scale)
    {
        if (pageNumber < 1 || !TryPrepare(path, out var normalized, out _))
        {
            return null;
        }

        return RenderPagePngCore(normalized, pageNumber, ToDpi(scale));
    }

    private static byte[]? RenderPagePngCore(string path, int pageNumber, int dpi)
    {
        using var source = RenderBitmap(path, pageNumber, dpi);
        if (source is null)
        {
            return null;
        }

        var bitmap = ToBgra(source, out var ownsBitmap);
        try
        {
            using var buffer = new MemoryStream();
            return bitmap.Encode(buffer, SKEncodedImageFormat.Png, 90)
                ? buffer.ToArray()
                : null;
        }
        finally
        {
            if (ownsBitmap)
            {
                bitmap.Dispose();
            }
        }
    }

    /// <summary>清空缓存。源文件变化后无需调用（缓存键含文件时间戳）。</summary>
    public void ClearCache()
    {
        lock (_cacheGate)
        {
            _index.Clear();
            _lru.Clear();
        }
    }

    /// <summary>按缓存键取页位图；命中时把它移到"最近使用"一端。</summary>
    private bool TryGetCached(CacheKey key, out DocumentBitmap? bitmap)
    {
        lock (_cacheGate)
        {
            if (_index.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                bitmap = node.Value.Bitmap;
                return true;
            }
        }

        bitmap = null;
        return false;
    }

    /// <summary>写入缓存，超出容量时淘汰最久未使用的一项。</summary>
    private void AddCached(CacheKey key, DocumentBitmap bitmap)
    {
        lock (_cacheGate)
        {
            if (_index.ContainsKey(key))
            {
                return;
            }

            var node = _lru.AddFirst(new CacheEntry(key, bitmap));
            _index[key] = node;
            while (_index.Count > _capacity && _lru.Last is { } last)
            {
                _lru.RemoveLast();
                _index.Remove(last.Value.Key);
            }
        }
    }

    /// <summary>把缩放换算成 PDFium 的整数 DPI（DPI = 缩放 × 72）。</summary>
    private static int ToDpi(double scale)
    {
        var safe = double.IsFinite(scale)
            ? Math.Clamp(scale, MinScale, MaxScale)
            : 1.0;
        return (int)Math.Round(safe * PointsPerInch, MidpointRounding.AwayFromZero);
    }

    private static bool TryPrepare(
        string path,
        out string normalized,
        out long stamp)
    {
        normalized = string.Empty;
        stamp = 0;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            normalized = Path.GetFullPath(path);
            if (!File.Exists(normalized))
            {
                return false;
            }

            stamp = File.GetLastWriteTimeUtc(normalized).Ticks;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static DocumentBitmap? TryRender(string path, int pageNumber, int dpi)
    {
        using var source = RenderBitmap(path, pageNumber, dpi);
        if (source is null || source.Width <= 0 || source.Height <= 0)
        {
            return null;
        }

        var bgra = ToBgra(source, out var ownsBitmap);
        try
        {
            var stride = bgra.Width * 4;
            var pixels = new byte[stride * bgra.Height];
            var span = bgra.GetPixelSpan();
            if (bgra.RowBytes == stride)
            {
                span.CopyTo(pixels);
            }
            else
            {
                for (var row = 0; row < bgra.Height; row++)
                {
                    span.Slice(row * bgra.RowBytes, stride)
                        .CopyTo(pixels.AsSpan(row * stride, stride));
                }
            }

            return new DocumentBitmap(
                bgra.Width,
                bgra.Height,
                stride,
                pixels,
                dpi / PointsPerInch);
        }
        finally
        {
            if (ownsBitmap)
            {
                bgra.Dispose();
            }
        }
    }

    /// <summary>真正调用 PDFium；调用点必须持有 <see cref="RenderGate"/>。</summary>
    private static SKBitmap? RenderBitmap(
        string path, int pageNumber, int dpi, CancellationToken token = default)
    {
        lock (RenderGate)
        {
            // 等待其他页面退出 PDFium 时，读者可能已经跳到远处或关掉文档。
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);

                // 4.1.0 的 int page 重载已标 [Obsolete]（CS0618），这里用 Index 重载，
                // 顺带支持将来改成 from-end 语义而不用改调用点。
                return Conversion.ToImage(
                    stream,
                    new Index(pageNumber - 1),
                    options: new RenderOptions(Dpi: dpi));
            }
            catch (Exception)
            {
                // PDFium 与 PDFtoImage 的异常类型不稳定（原生层异常、密码、页面越界
                // 都会从不同层抛出），而 IDocumentPageRenderer 只有 null 这一条失败通道。
                return null;
            }
        }
    }

    /// <summary>
    /// 确保像素格式是 BGRA32。<paramref name="ownsBitmap"/> 为 false 时返回的是
    /// <paramref name="source"/> 本身，调用方不得重复释放。
    /// </summary>
    private static SKBitmap ToBgra(SKBitmap source, out bool ownsBitmap)
    {
        if (source.ColorType == SKColorType.Bgra8888)
        {
            ownsBitmap = false;
            return source;
        }

        var copy = source.Copy(SKColorType.Bgra8888);
        if (copy is null)
        {
            ownsBitmap = false;
            return source;
        }

        ownsBitmap = true;
        return copy;
    }

    private readonly record struct CacheKey(
        string Path,
        long Stamp,
        int PageNumber,
        int Dpi);

    private readonly record struct CacheEntry(CacheKey Key, DocumentBitmap Bitmap);
}
