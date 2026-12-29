using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class SourcePeek : UserControl
{
    private IDocumentPageRenderer? _renderer;
    private DocumentLayout? _layout;
    private ILookup<int, DocumentBlock>? _pageBlocks;
    private DocumentBlock? _block;
    private int _page;
    private double _zoom = 1;
    private bool _fitPage;
    internal event Action? ReturnReader;
    internal void FitOriginal() { _fitPage = true; Fit(false); }
    private void FitPage_Click(object sender, RoutedEventArgs e) => FitOriginal();
    private void ExitOriginal_Click(object sender, RoutedEventArgs e) => ReturnReader?.Invoke();
    private int _generation;
    private CancellationTokenSource? _pending;

    public SourcePeek() => InitializeComponent();
    internal event Action<string>? Located;
    internal int CurrentPage => _page;

    internal void Clear()
    {
        CancelArea();
        _focusNote = null;
        _annotations = [];
        Marks.Children.Clear();
        Browse.IsChecked = true;
        _generation++;
        _pending?.Cancel();
        _pending = null;
        _renderer = null;
        _layout = null;
        _pageBlocks = null;
        _page = 0;
        _block = null;
        Original.Source = null;
        _zoom = 1;
        _fitPage = false;
    }

    internal void Select(IDocumentPageRenderer renderer, DocumentLayout layout, DocumentBlock block)
    {
        _renderer = renderer;
        if (!ReferenceEquals(_layout, layout))
            _pageBlocks = ReadingGuide.VisibleBlocks(layout).ToLookup(b => b.PageNumber);
        _layout = layout;
        _block = block;
        _focusNote = null;
        if (_page != block.PageNumber || Original.Source is null) _ = RenderAsync(block.PageNumber);
        else Fit(true);
    }

    private async Task RenderAsync(int number)
    {
        _pending?.Cancel();
        using var pending = _pending = new CancellationTokenSource();
        var version = ++_generation;
        if (_layout is not { } layout || _renderer is not { } renderer) return;
        _page = number;
        CancelArea();
        Marks.Children.Clear();
        Original.Source = null;
        CursorBox.Visibility = Visibility.Collapsed;
        Hint.Text = "正在载入原页…";
        Position.Text = $"原页  {number} / {layout.PageCount}";
        Back.IsEnabled = number > 1;
        Next.IsEnabled = number < layout.PageCount;
        try
        {
            await Task.Delay(65, pending.Token);
            var page = layout.Pages.FirstOrDefault(page => page.PageNumber == number);
            var scale = Math.Min(2.4, 2950 / Math.Max(1, Math.Max(page?.Width ?? 0, page?.Height ?? 0)));
            var bitmap = await Task.Run(() => renderer.RenderPage(layout.SourcePath,
                DocumentKind.Pdf, number, scale), pending.Token);
            if (version != _generation) return;
            Original.Source = DocumentPageView.CreateBitmap(bitmap);
            Hint.Text = Original.Source is null ? "原页不可用，文字仍可阅读。" : "";
            Fit(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (version == _generation) Hint.Text = "无法显示这一页，请检查原 PDF。";
        }
        finally
        {
            if (ReferenceEquals(_pending, pending)) _pending = null;
        }
    }

    private void Fit(bool locate)
    {
        if (Original.Source is not { } image || _layout is null || !IsVisible) return;
        var width = Math.Max(160, Viewport.ActualWidth - 38) * _zoom;
        if (_fitPage && Viewport.ActualHeight > 50)
            width = Math.Min(width / _zoom, (Viewport.ActualHeight - 26) * image.Width / image.Height);
        Page.HorizontalAlignment = _fitPage ? System.Windows.HorizontalAlignment.Center : System.Windows.HorizontalAlignment.Left;
        var height = width * image.Height / image.Width;
        Page.Width = width;
        Page.Height = height;
        Zoom.Content = _fitPage || _zoom == 1 ? "适宽" : $"{_zoom:P0}";
        WholePage.SetResourceReference(ForegroundProperty, _fitPage ? "ReaderAccent" : "ReaderSubtle");
        var info = _layout.Pages.FirstOrDefault(p => p.PageNumber == _page);
        if (info is not null) DrawMarks(info);
        if (info is not null && _focusNote is { } focused && focused.Page == _page)
        {
            CursorBox.Visibility = Visibility.Collapsed;
            if (locate)
            {
                Viewport.ScrollToVerticalOffset(Math.Max(0, focused.Bounds.Top * height / info.Height - Viewport.ActualHeight * 0.23));
                Viewport.ScrollToHorizontalOffset(Math.Max(0, focused.Bounds.CenterX * width / info.Width - Viewport.ActualWidth / 2));
            }
            return;
        }
        if (_block is not { } block || _page != block.PageNumber || info is not { Width: > 0, Height: > 0 } ||
            block.Rect.IsEmpty)
        {
            CursorBox.Visibility = Visibility.Collapsed;
            if (locate) Viewport.ScrollToHome();
            return;
        }
        var rect = block.Rect;
        var x = rect.X * width / info.Width;
        var y = rect.Y * height / info.Height;
        Canvas.SetLeft(CursorBox, x - 3);
        Canvas.SetTop(CursorBox, y - 3);
        CursorBox.Width = Math.Max(6, rect.Width * width / info.Width + 6);
        CursorBox.Height = Math.Max(6, rect.Height * height / info.Height + 6);
        CursorBox.Visibility = Visibility.Visible;
        if (locate)
        {
            Viewport.ScrollToVerticalOffset(Math.Max(0, y - Viewport.ActualHeight * 0.22));
            Viewport.ScrollToHorizontalOffset(Math.Max(0, x + CursorBox.Width / 2 - Viewport.ActualWidth / 2));
        }
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => Fit(false);

    private void Step_Click(object sender, RoutedEventArgs e)
    {
        if (_layout is null || sender is not FrameworkElement { Tag: string value }) return;
        StepBy(int.Parse(value, CultureInfo.InvariantCulture));
    }

    internal bool Paging { get; private set; }
    internal void StepBy(int delta)
    {
        if (_layout is null) return;
        var number = Math.Clamp(_page + delta, 1, _layout.PageCount);
        _focusNote = null;
        var first = ReadingGuideForPage(number).OrderBy(b => b.ReadingOrder).FirstOrDefault();
        Paging = true;
        try { if (first is not null) Located?.Invoke(first.Id); }
        finally { Paging = false; }
        if (_page != number) _ = RenderAsync(number);
    }

    private IEnumerable<DocumentBlock> ReadingGuideForPage(int page) => _pageBlocks?[page] ?? [];

    private void Zoom_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string value }) return;
        var change = int.Parse(value, CultureInfo.InvariantCulture);
        _fitPage = false;
        _zoom = change == 0 ? 1 : Math.Clamp(_zoom + 0.25 * change, 0.75, 3);
        Fit(true);
    }

    private void Locate_Click(object sender, MouseButtonEventArgs e)
    {
        if (Original.Source is null || _layout?.Pages.FirstOrDefault(p => p.PageNumber == _page) is not { } page) return;
        if (e.Handled) return;
        if (Region.IsChecked == true)
        {
            _dragStart = e.GetPosition(Overlay);
            Overlay.CaptureMouse();
            e.Handled = true;
            return;
        }
        var point = e.GetPosition(Overlay);
        var x = point.X * page.Width / Overlay.ActualWidth;
        var y = point.Y * page.Height / Overlay.ActualHeight;
        var hit = new ScreenPoint(x, y);
        if (Browse.IsChecked == true)
        {
            var nearest = PageAnnotationPolicy.At(ReadingGuideForPage(_page), hit);
            if (nearest is not null) Located?.Invoke(nearest.Id);
        }
        else RequestNote(hit, Letter.IsChecked == true);
        e.Handled = true;
    }
}
