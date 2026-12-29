using System.IO;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class HandwritingPad : UserControl
{
    private readonly DispatcherTimer _settled = new() { Interval = TimeSpan.FromMilliseconds(680) };
    private readonly List<Stroke[]> _history = [];
    private int _position;
    private bool _changing;
    private bool _pending;
    private UIElement? _previous;
    private Action<HandwrittenPage?>? _update;
    internal event Action? Finished;
    internal bool IsOpen => _update != null;

    public HandwritingPad()
    {
        InitializeComponent();
        Paper.Strokes.StrokesChanged += StrokesChanged;
        _settled.Tick += (_, _) => Flush();
    }

    internal bool Begin(string title, HandwrittenPage? prior, Action<HandwrittenPage?> update)
    {
        if (IsOpen) return false;
        StrokeCollection strokes;
        try
        {
            strokes = prior == null ? new StrokeCollection() : new StrokeCollection(new MemoryStream(prior.Strokes, false));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or FormatException)
        {
            return false;
        }
        Replace(strokes);
        _history.Clear();
        _history.Add(Paper.Strokes.ToArray());
        _position = 0;
        _pending = false;
        _update = update;
        _previous = Keyboard.FocusedElement as UIElement;
        Heading.Text = title;
        Pen.IsChecked = true;
        SetPen("#173657");
        Status.Text = "用手写笔或鼠标直接书写。完成后仍可修改，导出时嵌入清晰的白底图片。";
        RefreshUndo();
        Visibility = Visibility.Visible;
        Paper.Focus();
        return true;
    }

    private void Replace(StrokeCollection strokes)
    {
        _changing = true;
        try
        {
            Paper.Strokes.Clear();
            if (strokes.Count > 0) Paper.Strokes.Add(strokes);
        }
        finally { _changing = false; }
    }

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (Paper != null && sender is FrameworkElement { Tag: string name }) SetPen(name);
    }

    private void SetPen(string name)
    {
        if (name == "Erase")
        {
            Paper.EditingMode = System.Windows.Controls.InkCanvasEditingMode.EraseByStroke;
            return;
        }
        Paper.EditingMode = System.Windows.Controls.InkCanvasEditingMode.Ink;
        Paper.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(name),
            Width = 3.1,
            Height = 3.1,
            FitToCurve = true,
            IgnorePressure = false
        };
    }

    private void StrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_changing || !IsOpen) return;
        _history.RemoveRange(_position + 1, _history.Count - _position - 1);
        _history.Add(Paper.Strokes.ToArray());
        if (_history.Count > 48) _history.RemoveAt(0);
        _position = _history.Count - 1;
        Schedule();
    }

    private void Schedule()
    {
        RefreshUndo();
        _pending = true;
        _settled.Stop();
        _settled.Start();
        Status.Text = "正在记录笔迹…";
    }

    private void RefreshUndo()
    {
        Undo.IsEnabled = _position > 0;
        Redo.IsEnabled = _position + 1 < _history.Count;
    }

    private void Move(int step)
    {
        if ((uint)(_position + step) >= _history.Count) return;
        _position += step;
        Replace(new StrokeCollection(_history[_position]));
        Schedule();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Redo_Click(object sender, RoutedEventArgs e) => Move(1);
    private void Done_Click(object sender, RoutedEventArgs e) => Finish();

    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Tab || e.Key == Key.System && e.SystemKey == Key.F4) return;
        e.Handled = true;
        if (e.Key == Key.Escape) Finish();
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) Move(-1);
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) Move(1);
        else if (e.Key == Key.D1) Pen.IsChecked = true;
        else if (e.Key == Key.D2) Red.IsChecked = true;
        else if (e.Key == Key.D3) Green.IsChecked = true;
        else if (e.Key == Key.E) Erase.IsChecked = true;
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) Flush();
        else if (e.Key is Key.Enter or Key.Space) e.Handled = false;
    }

    internal bool Flush()
    {
        _settled.Stop();
        if (!IsOpen || !_pending) return true;
        try
        {
            var page = Paper.Strokes.Count > 0 ? Render(Paper.Strokes) : null;
            _update!(page);
            _pending = false;
            Status.Text = page == null ? "手写纸已留空。可以撤销。" : "笔迹已放入当前笔记，可继续书写或撤销。";
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Status.Text = "暂时未能写入笔记。笔迹仍在，请稍后重试。";
            return false;
        }
    }

    internal bool Finish()
    {
        if (!IsOpen) return true;
        if (!Flush()) return false;
        _update = null;
        Visibility = Visibility.Collapsed;
        _history.Clear();
        Replace(new());
        var prior = _previous;
        _previous = null;
        if (prior is { IsVisible: true, IsEnabled: true }) prior.Focus();
        Finished?.Invoke();
        return true;
    }

    internal static HandwrittenPage Render(StrokeCollection strokes)
    {
        using var ink = new MemoryStream();
        strokes.Save(ink);
        var area = strokes.GetBounds();
        var top = Math.Clamp(Math.Floor(area.Top - 20), 0, 735);
        var height = Math.Clamp(Math.Ceiling(area.Bottom + 20 - top), 22, 756 - top + 1);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1080, height));
            drawing.PushTransform(new TranslateTransform(0, -top));
            strokes.Draw(drawing);
            drawing.Pop();
        }
        var image = new RenderTargetBitmap(1620, (int)Math.Ceiling(height * 1.5), 144, 144, PixelFormats.Pbgra32);
        image.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file = new MemoryStream();
        png.Save(file);
        return new(ink.ToArray(), file.ToArray());
    }
}
