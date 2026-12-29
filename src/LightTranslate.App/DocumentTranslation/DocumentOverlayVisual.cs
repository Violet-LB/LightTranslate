using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using Brush = System.Windows.Media.Brush;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using SystemColors = System.Windows.SystemColors;

namespace LightTranslate.App;

/// <summary>
/// 译文回填层。绘制顺序固定为：原页位图 → 遮盖矩形（主题底色）→ 溢出提示底色 →
/// 逐块译文 → 提示气泡 → 失败/翻译中标记。
///
/// 页面位图很大（A4 @144DPI 约 7.8 MB），所以整页只画进一个 DrawingVisual，
/// 只有内容变化时才重画一次，不参与 WPF 每次布局的渲染管线。
/// </summary>
public sealed class DocumentOverlayVisual : FrameworkElement
{
    /// <summary>行高倍数，与 DocumentOverlayPolicy.EstimateCapacity 的估算保持一致。</summary>
    private const double LineHeightRatio = 1.45;

    private const double MaxChipWidth = 260;

    private const double ChipFontSize = 10.5;

    private const double ChipPaddingX = 6;

    private const double ChipPaddingY = 3;

    /// <summary>溢出提示底色的透明度：深色主题下也要能看清底下的主题底色。</summary>
    private const double OverflowWashOpacity = 0.24;

    /// <summary>失败标记底色的透明度。</summary>
    private const double FailureWashOpacity = 0.18;

    private static readonly Typeface SansTypeface =
        new("Noto Sans SC, Microsoft YaHei UI");

    private static readonly Typeface MonoTypeface =
        new("Consolas, Microsoft YaHei UI");

    private readonly DrawingVisual _visual = new();
    private WriteableBitmap? _image;
    private DocumentLayout? _layout;
    private DocumentPageInfo? _page;
    private IReadOnlyList<DocumentBlock> _pageBlocks = [];
    private double _dipPerPoint = 96.0 / 72.0;
    private double _bodyFontSize = 10;
    private bool _translated;
    private double _pixelsPerDip = 1.0;

    /// <summary>创建回填层。主题色全部走资源引用，换肤时自动重画。</summary>
    public DocumentOverlayVisual()
    {
        AddVisualChild(_visual);
        // 页面图像是白纸黑字，遮盖与译文固定用纸色/墨色，不能跟随深色主题的主题色，
        // 否则右页会出现一块块灰底、深色主题下还会变成浅色字。
        SetValue(MaskBrushProperty, System.Windows.Media.Brushes.White);
        SetValue(TextBrushProperty, System.Windows.Media.Brushes.Black);
        SetResourceReference(DangerBrushProperty, "DangerBrush");
        SetResourceReference(AccentBrushProperty, "AccentBrush");
        // 两个字典里还没有 Warning 令牌时，保留系统"信息提示"配色作为兜底。
        SetResourceReference(OverflowSurfaceProperty, "WarningSoftBrush");
        SetResourceReference(OverflowTextProperty, "WarningBrush");
        Loaded += (_, _) =>
        {
            UpdatePixelsPerDip();
            Render();
        };
    }

    /// <summary>点击失败块时触发"重试此段"。</summary>
    internal event Action<DocumentBlock>? RetryRequested;

    internal static readonly DependencyProperty MaskBrushProperty = DependencyProperty.Register(
        nameof(MaskBrush),
        typeof(Brush),
        typeof(DocumentOverlayVisual),
        new FrameworkPropertyMetadata(SystemColors.WindowBrush, OnBrushChanged));

    internal static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        nameof(TextBrush),
        typeof(Brush),
        typeof(DocumentOverlayVisual),
        new FrameworkPropertyMetadata(SystemColors.WindowTextBrush, OnBrushChanged));

    internal static readonly DependencyProperty DangerBrushProperty = DependencyProperty.Register(
        nameof(DangerBrush),
        typeof(Brush),
        typeof(DocumentOverlayVisual),
        new FrameworkPropertyMetadata(SystemColors.WindowTextBrush, OnBrushChanged));

    internal static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush),
        typeof(Brush),
        typeof(DocumentOverlayVisual),
        new FrameworkPropertyMetadata(SystemColors.HighlightBrush, OnBrushChanged));

    internal static readonly DependencyProperty OverflowSurfaceProperty = DependencyProperty.Register(
        nameof(OverflowSurface),
        typeof(Brush),
        typeof(DocumentOverlayVisual),
        new FrameworkPropertyMetadata(SystemColors.InfoBrush, OnBrushChanged));

    internal static readonly DependencyProperty OverflowTextProperty = DependencyProperty.Register(
        nameof(OverflowText),
        typeof(Brush),
        typeof(DocumentOverlayVisual),
        new FrameworkPropertyMetadata(SystemColors.InfoTextBrush, OnBrushChanged));

    internal Brush? MaskBrush => (Brush?)GetValue(MaskBrushProperty);

    internal Brush? TextBrush => (Brush?)GetValue(TextBrushProperty);

    internal Brush? DangerBrush => (Brush?)GetValue(DangerBrushProperty);

    internal Brush? AccentBrush => (Brush?)GetValue(AccentBrushProperty);

    internal Brush? OverflowSurface => (Brush?)GetValue(OverflowSurfaceProperty);

    internal Brush? OverflowText => (Brush?)GetValue(OverflowTextProperty);

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _visual;

    /// <summary>
    /// 更新一页。坐标一律是 PDF 点；<paramref name="dipPerPoint"/> 把点换算成屏幕 DIP，
    /// <paramref name="translated"/> 为 false 时只画原页像素（只看原文）。
    /// </summary>
    internal void ShowPage(
        WriteableBitmap? image,
        DocumentLayout? layout,
        DocumentPageInfo? page,
        double dipPerPoint,
        double fontScale,
        double bodyFontSize,
        bool translated)
    {
        _image = image;
        _dipPerPoint = dipPerPoint > 0 ? dipPerPoint : 96.0 / 72.0;
        _bodyFontSize = bodyFontSize > 0 ? bodyFontSize : 10;
        _translated = translated;
        _layout = translated ? layout : null;
        _page = translated ? page : null;
        _pageBlocks = _layout is not null && _page is not null
            ? _layout.Blocks
                .Where(block => block.PageNumber == _page.PageNumber)
                .OrderBy(block => block.ReadingOrder)
                .ToArray()
            : [];
        Render();
    }

    /// <summary>命中失败块（点红框即可重试）。</summary>
    internal DocumentBlock? HitTestFailedBlock(Point position)
    {
        foreach (var block in _pageBlocks)
        {
            if (block.Status != DocumentBlockStatus.Failed)
            {
                continue;
            }

            if (ToDip(block.Rect).Contains(position))
            {
                return block;
            }
        }

        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var block = HitTestFailedBlock(e.GetPosition(this));
        if (block is not null)
        {
            e.Handled = true;
            RetryRequested?.Invoke(block);
            return;
        }

        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        _pixelsPerDip = newDpi.PixelsPerDip > 0 ? newDpi.PixelsPerDip : 1.0;
        Render();
        base.OnDpiChanged(oldDpi, newDpi);
    }

    private static void OnBrushChanged(
        DependencyObject owner,
        DependencyPropertyChangedEventArgs args) =>
        ((DocumentOverlayVisual)owner).Render();

    private double PageWidth =>
        !double.IsNaN(Width) && Width > 0 ? Width : ActualWidth;

    private double PageHeight =>
        !double.IsNaN(Height) && Height > 0 ? Height : ActualHeight;

    private void UpdatePixelsPerDip()
    {
        try
        {
            _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        }
        catch (InvalidOperationException)
        {
            _pixelsPerDip = 1.0;
        }
    }

    private Rect ToDip(ScreenRect rect) =>
        new(
            rect.X * _dipPerPoint,
            rect.Y * _dipPerPoint,
            rect.Width * _dipPerPoint,
            rect.Height * _dipPerPoint);

    private void Render()
    {
        using var context = _visual.RenderOpen();
        var pageWidth = Math.Max(0, PageWidth);
        var pageHeight = Math.Max(0, PageHeight);
        var pageRect = new Rect(0, 0, pageWidth, pageHeight);
        if (_image is not null)
        {
            context.DrawImage(_image, pageRect);
        }

        if (_translated)
        {
            DrawOverlay(context, pageRect);
        }
    }

    private void DrawOverlay(DrawingContext context, Rect pageRect)
    {
        var layout = _layout;
        var page = _page;
        if (layout is null || page is null || pageRect.Width <= 0 || pageRect.Height <= 0)
        {
            return;
        }

        var maskBrush = MaskBrush ?? SystemColors.WindowBrush;
        var textBrush = TextBrush ?? SystemColors.WindowTextBrush;
        var dangerBrush = DangerBrush ?? SystemColors.WindowTextBrush;
        var accentBrush = AccentBrush ?? SystemColors.HighlightBrush;
        var overflowSurface = OverflowSurface ?? SystemColors.InfoBrush;
        var overflowText = OverflowText ?? SystemColors.InfoTextBrush;
        // 对照页必须和导出 PDF 一样按原块位置回填：左页英文段落与右页中文段落
        // 落在同一个矩形里，而不是按栏顺次重排（后者会让左右两页完全对不上）。
        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            page,
            1.0,
            DocumentOverlayLayoutMode.PreserveBlock);

        // ① 遮盖原文文字：图片与表格不在 Masks 里，像素原样保留。
        foreach (var mask in overlay.Masks)
        {
            context.DrawRectangle(maskBrush, null, ToDip(mask.Rect));
        }

        // ② 溢出块先铺一层淡黄底，再画译文。
        var overflowWash = Translucent(overflowSurface, OverflowWashOpacity);
        foreach (var item in overlay.Items)
        {
            if (item.IsOverflowing)
            {
                context.DrawRectangle(overflowWash, null, ToDip(item.Rect));
            }
        }

        // ③ 逐块回填译文，超出块高的部分裁掉。
        foreach (var item in overlay.Items)
        {
            DrawItem(context, item, textBrush);
        }

        // ④ 提示气泡与状态标记。
        foreach (var item in overlay.Items)
        {
            if (item.IsOverflowing)
            {
                DrawChip(
                    context,
                    pageRect,
                    ToDip(item.Rect),
                    DocumentTranslationStrings.OverflowHint,
                    overflowSurface,
                    overflowText);
            }
        }

        var failureWash = Translucent(dangerBrush, FailureWashOpacity);
        var failurePen = new Pen(dangerBrush, 1.2) { DashStyle = DashStyles.Dash };
        var busyPen = new Pen(accentBrush, 1.0) { DashStyle = DashStyles.Dot };
        foreach (var block in _pageBlocks)
        {
            var rect = ToDip(block.Rect);
            if (rect.Width <= 1 || rect.Height <= 1)
            {
                continue;
            }

            if (block.Status == DocumentBlockStatus.Failed)
            {
                context.DrawRectangle(null, failurePen, rect);
                DrawChip(
                    context,
                    pageRect,
                    rect,
                    DocumentTranslationStrings.FailureChip,
                    failureWash,
                    dangerBrush);
            }
            else if (block.Status == DocumentBlockStatus.Translating)
            {
                context.DrawRectangle(null, busyPen, rect);
            }
        }
    }

    private void DrawItem(DrawingContext context, DocumentOverlayItem item, Brush textBrush)
    {
        var rect = ToDip(item.Rect);
        if (item.Text.Length == 0 || rect.Width <= 1 || rect.Height <= 1)
        {
            return;
        }

        var layoutWidth = item.LayoutWidth > 0
            ? Math.Min(item.LayoutWidth, rect.Width)
            : rect.Width;
        var formatted = CreateText(
            item.Text,
            ResolveTypeface(item.Style),
            ResolveFontSize(item),
            textBrush,
            layoutWidth);
        var lineHeightRatio = item.LineHeightRatio is > 0 and <= 2.5
            ? item.LineHeightRatio
            : LineHeightRatio;
        formatted.LineHeight = ResolveFontSize(item) * lineHeightRatio;
        formatted.TextAlignment = item.Style.Centered
            ? TextAlignment.Center
            : TextAlignment.Left;

        context.PushClip(new RectangleGeometry(rect));
        context.DrawText(formatted, rect.TopLeft);
        context.Pop();
    }

    private void DrawChip(
        DrawingContext context,
        Rect pageRect,
        Rect anchor,
        string text,
        Brush surface,
        Brush foreground)
    {
        if (text.Length == 0)
        {
            return;
        }

        var formatted = CreateText(text, SansTypeface, ChipFontSize, foreground, MaxChipWidth);
        var width = Math.Min(MaxChipWidth, Math.Ceiling(formatted.Width)) + (ChipPaddingX * 2);
        var height = Math.Ceiling(formatted.Height) + (ChipPaddingY * 2);
        var maxX = Math.Max(0, pageRect.Width - width);
        var x = Math.Min(Math.Max(0, anchor.Right - width), maxX);
        var y = anchor.Top - height - 2;
        if (y < 0)
        {
            y = Math.Min(anchor.Bottom + 2, Math.Max(0, pageRect.Height - height));
        }

        var chip = new Rect(x, y, width, height);
        context.DrawRoundedRectangle(surface, null, chip, 4, 4);
        context.DrawText(formatted, new Point(chip.X + ChipPaddingX, chip.Y + ChipPaddingY));
    }

    private FormattedText CreateText(
        string text,
        Typeface typeface,
        double fontSize,
        Brush brush,
        double maxWidth) =>
        new(
            text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            Math.Max(5, fontSize),
            brush,
            _pixelsPerDip > 0 ? _pixelsPerDip : 1.0)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            Trimming = TextTrimming.None
        };

    private static Typeface ResolveTypeface(DocumentBlockStyle style) =>
        new(
            style.Monospace ? MonoTypeface.FontFamily : SansTypeface.FontFamily,
            style.Italic ? FontStyles.Italic : FontStyles.Normal,
            style.Bold ? FontWeights.SemiBold : FontWeights.Normal,
            FontStretches.Normal);

    private double ResolveFontSize(DocumentOverlayItem item)
    {
        var points = item.Style.FontSize > 0 ? item.Style.FontSize : _bodyFontSize;
        var scale = item.FontScale is > 0 and <= 1.0 ? item.FontScale : 1.0;
        return points * scale * _dipPerPoint;
    }

    private static Brush Translucent(Brush source, double opacity)
    {
        var copy = source.Clone();
        copy.Opacity = opacity;
        copy.Freeze();
        return copy;
    }
}
