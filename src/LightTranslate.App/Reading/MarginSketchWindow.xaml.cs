using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;

namespace LightTranslate.App;

public partial class MarginSketchWindow : Window
{
    private static readonly (string Name, string Hex)[] Colors =
    [
        ("朱红", "#CC402F"), ("琥珀", "#F5B826"), ("青绿", "#008376"),
        ("湖蓝", "#246BD6"), ("藤紫", "#8C4CC6"), ("墨色", "#1F3246")
    ];
    private readonly MarginPicture? _previous;
    private readonly List<Stroke[]> _history = [];
    private int _step;
    private bool _restoring;
    private Point? _start;
    private (Point From, Point Offset, MouseButton Button)? _pan;
    private int _color;
    private int _penColor;
    private int _markerColor = 1;
    private string _tool = "Pen";
    private double _zoom = 1;
    private readonly Stroke[] _initial;
    private readonly long _budget;
    internal MarginPicture? Result { get; private set; }

    internal MarginSketchWindow(MarginPicture? previous, long budget = MarginMarkup.MaxBookBytes)
    {
        InitializeComponent();
        _previous = previous;
        _budget = budget;
        var area = SystemParameters.WorkArea;
        Width = Math.Clamp(area.Width - 32, MinWidth, Width);
        Height = Math.Clamp(area.Height - 36, MinHeight, Height);
        Caption.MaxLength = MarginPicture.MaxCaption;
        Caption.Text = previous?.Caption ?? "";
        if (previous?.Background is { } image)
        {
            var source = NoteThumbnail.Read(image, MarginPicture.MaxSide, MarginPicture.MaxSide);
            (Surface.Width, Surface.Height) = SheetSize(source);
            Backdrop.Source = source;
        }
        else Heading.Text = "手写笔记";
        if (previous != null) Apply.Content = "保存修改";
        if (previous?.Strokes is { } ink)
        {
            using var memory = new MemoryStream(ink, false);
            Paper.Strokes.Add(new StrokeCollection(memory));
        }
        _initial = Paper.Strokes.ToArray();
        _history.Add(_initial);
        Paper.Strokes.StrokesChanged += StrokesChanged;
        // 图片入口只接收已规范化的位图。禁止 InkCanvas 私下粘贴任意子控件。
        System.Windows.DataObject.AddPastingHandler(Paper, (_, e) => e.CancelCommand());
        for (var i = 0; i < Colors.Length; i++)
        {
            var index = i;
            var name = Colors[i].Name + "  " + (i + 1);
            var swatch = new Button
            {
                Width = 29,
                Height = 30,
                MinHeight = 26,
                Padding = new Thickness(0),
                Style = (Style)FindResource("ToolIcon"),
                ToolTip = name,
                Content = new System.Windows.Shapes.Ellipse { Width = 17, Height = 17, Fill = InkBrush(index) }
            };
            AutomationProperties.SetName(swatch, name);
            swatch.Click += (_, _) => ChooseColor(index);
            Swatches.Children.Add(swatch);
        }
        ChooseColor(0);
        Pen.IsChecked = true;
        Refresh();
    }

    private static SolidColorBrush InkBrush(int index) =>
        new((Color)System.Windows.Media.ColorConverter.ConvertFromString(Colors[index].Hex));

    private void ChooseColor(int index)
    {
        if (_tool == "Erase") Pen.IsChecked = true;
        _color = index;
        if (_tool == "Marker") _markerColor = index;
        else _penColor = index;
        foreach (Button button in Swatches.Children)
        {
            var selected = button == Swatches.Children[index];
            button.SetResourceReference(BorderBrushProperty, selected ? "ReaderAccent" : "ReaderPaper");
            button.SetResourceReference(BackgroundProperty, selected ? "ReaderActive" : "ReaderPaper");
            AutomationProperties.SetHelpText(button, selected ? "已选用" : "");
        }
        ConfigurePen();
    }

    private void ToolChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tool }) return;
        _tool = tool;
        if (tool == "Erase") { ConfigurePen(); return; }
        ChooseColor(tool == "Marker" ? _markerColor : _penColor);
    }

    private void WeightChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Paper != null) ConfigurePen();
    }

    private void ConfigurePen()
    {
        var marker = _tool == "Marker";
        Paper.EditingMode = _tool switch
        {
            "Pen" or "Marker" => InkCanvasEditingMode.Ink,
            "Erase" => InkCanvasEditingMode.EraseByStroke,
            _ => InkCanvasEditingMode.None
        };
        Paper.UseCustomCursor = Paper.EditingMode == InkCanvasEditingMode.None;
        Paper.Cursor = Paper.UseCustomCursor ? Cursors.Cross : null;
        Paper.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = InkBrush(_color).Color,
            Width = Weight.Value * (marker ? 3 : 1),
            Height = Weight.Value * (marker ? 6 : 1),
            FitToCurve = _tool == "Pen",
            IgnorePressure = _tool != "Pen",
            StylusTip = marker ? StylusTip.Rectangle : StylusTip.Ellipse,
            IsHighlighter = marker
        };
    }

    private void StrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_restoring) return;
        _history.RemoveRange(_step + 1, _history.Count - _step - 1);
        _history.Add(Paper.Strokes.ToArray());
        if (_history.Count > 64) _history.RemoveAt(0);
        _step = _history.Count - 1;
        Refresh();
    }

    private void Refresh()
    {
        Undo.IsEnabled = _step > 0;
        Redo.IsEnabled = _step + 1 < _history.Count;
        Clear.IsEnabled = Paper.Strokes.Count > 0;
        Apply.IsEnabled = Clear.IsEnabled || Backdrop.Source != null;
    }

    private void MoveStep(int delta)
    {
        if ((uint)(_step + delta) >= _history.Count) return;
        _step += delta;
        _restoring = true;
        try
        {
            Paper.Strokes.Clear();
            if (_history[_step].Length > 0) Paper.Strokes.Add(new StrokeCollection(_history[_step]));
        }
        finally { _restoring = false; }
        Refresh();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => MoveStep(-1);
    private void Redo_Click(object sender, RoutedEventArgs e) => MoveStep(1);
    private void Clear_Click(object sender, RoutedEventArgs e) => Paper.Strokes.Clear();

    private void BeginShape(object sender, MouseButtonEventArgs e)
    {
        // 自绘形状会拦截 InkCanvas 的默认点击。先把撤销和调色快捷键从图注交还给画布。
        if (Caption.IsKeyboardFocusWithin) Paper.Focus();
        if (Paper.EditingMode != InkCanvasEditingMode.None || !Paper.CaptureMouse()) return;
        _start = e.GetPosition(Paper);
        e.Handled = true;
    }

    private void UpdateShape(object sender, MouseEventArgs e)
    {
        if (_start is not { } start) return;
        var pos = e.GetPosition(Paper);
        var end = new Point(Math.Clamp(pos.X, 0, Surface.Width), Math.Clamp(pos.Y, 0, Surface.Height));
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) end = Snap(start, end, _tool, Surface.Width, Surface.Height);
        Shape.Strokes.Clear();
        if ((end - start).Length > 3) Shape.Strokes.Add(MakeShape(start, end));
        e.Handled = true;
    }

    internal Stroke MakeShape(Point start, Point end) => MakeShape(_tool, start, end, Paper.DefaultDrawingAttributes);

    internal static Point Snap(Point start, Point end, string tool, double width, double height)
    {
        var v = end - start;
        if (v.Length < .01) return start;
        if (tool is "Box" or "Ellipse")
        {
            var size = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
            v = new Vector(Math.CopySign(size, v.X), Math.CopySign(size, v.Y));
        }
        else if (tool == "Arrow")
        {
            var angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
            v = new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
        }
        var xLimit = Math.Abs(v.X) < .0001 ? 1 : (v.X > 0 ? width - start.X : -start.X) / v.X;
        var yLimit = Math.Abs(v.Y) < .0001 ? 1 : (v.Y > 0 ? height - start.Y : -start.Y) / v.Y;
        return start + v * Math.Clamp(Math.Min(xLimit, yLimit), 0, 1);
    }

    internal static Stroke MakeShape(string tool, Point start, Point end, DrawingAttributes attributes)
    {
        var points = new List<Point>();
        if (tool == "Ellipse")
        {
            var rect = new Rect(start, end);
            for (var i = 0; i <= 96; i++)
            {
                var angle = Math.Tau * i / 96;
                points.Add(new Point(rect.X + rect.Width * .5 * (1 + Math.Cos(angle)),
                    rect.Y + rect.Height * .5 * (1 + Math.Sin(angle))));
            }
        }
        else if (tool == "Arrow")
        {
            var v = end - start;
            var size = Math.Min(v.Length * .45, attributes.Width * 3 + 12);
            v.Normalize();
            var normal = new Vector(-v.Y, v.X);
            points.AddRange([start, end, end - size * (v + normal * .48), end, end - size * (v - normal * .48)]);
        }
        else points.AddRange([start, new(end.X, start.Y), end, new(start.X, end.Y), start]);
        return new Stroke(new StylusPointCollection(points), attributes.Clone());
    }

    private void EndShape(object sender, MouseButtonEventArgs e)
    {
        if (_start == null) return;
        UpdateShape(sender, e);
        if (Shape.Strokes.Count > 0) Paper.Strokes.Add(Shape.Strokes[0]);
        Paper.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void CancelShape(object sender, MouseEventArgs e)
    {
        _start = null;
        Shape.Strokes.Clear();
    }

    private void Zoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 1, 6);
        var fit = Math.Min((CanvasView.ActualWidth - 6) / Surface.Width,
            (CanvasView.ActualHeight - 6) / Surface.Height);
        Scale.ScaleX = Scale.ScaleY = Math.Max(.01, fit * _zoom);
        FitButton.Content = _zoom == 1 ? "适合窗口" : _zoom.ToString("P0");
    }

    private void ViewportChanged(object sender, SizeChangedEventArgs e) => Zoom(_zoom);
    private void ZoomOut(object sender, RoutedEventArgs e) => ZoomAt(_zoom / 1.25);
    private void ZoomIn(object sender, RoutedEventArgs e) => ZoomAt(_zoom * 1.25);
    private void ZoomFit(object sender, RoutedEventArgs e) => ZoomAt(1);

    internal void ZoomAt(double value, Point? pointer = null)
    {
        if (_start != null || _pan != null || Paper.IsMouseCaptured) return;
        CanvasView.UpdateLayout();
        var cursor = pointer ?? new Point(CanvasView.ViewportWidth / 2, CanvasView.ViewportHeight / 2);
        var focus = CanvasView.TranslatePoint(cursor, Surface);
        Zoom(value);
        CanvasView.UpdateLayout();
        var delta = Surface.TranslatePoint(focus, CanvasView) - cursor;
        CanvasView.ScrollToHorizontalOffset(Math.Clamp(CanvasView.HorizontalOffset + delta.X, 0, CanvasView.ScrollableWidth));
        CanvasView.ScrollToVerticalOffset(Math.Clamp(CanvasView.VerticalOffset + delta.Y, 0, CanvasView.ScrollableHeight));
    }

    private void ZoomWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _start != null) return;
        ZoomAt(_zoom * (e.Delta > 0 ? 1.25 : .8), e.GetPosition(CanvasView));
        e.Handled = true;
    }

    private void PanDown(object sender, MouseButtonEventArgs e)
    {
        if (_pan != null || _start != null || Paper.IsMouseCaptured ||
            e.ChangedButton != MouseButton.Middle && !(e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
            return;
        e.Handled = true;
        if (!CanvasView.CaptureMouse()) return;
        _pan = (e.GetPosition(CanvasView), new Point(CanvasView.HorizontalOffset, CanvasView.VerticalOffset), e.ChangedButton);
        CanvasView.ForceCursor = true;
        CanvasView.Cursor = Cursors.SizeAll;
    }

    private void PanMove(object sender, MouseEventArgs e)
    {
        if (_pan is not { } pan) return;
        if (pan.Button == MouseButton.Left && e.LeftButton != MouseButtonState.Pressed ||
            pan.Button == MouseButton.Middle && e.MiddleButton != MouseButtonState.Pressed)
        {
            CanvasView.ReleaseMouseCapture();
            return;
        }
        var delta = e.GetPosition(CanvasView) - pan.From;
        CanvasView.ScrollToHorizontalOffset(pan.Offset.X - delta.X);
        CanvasView.ScrollToVerticalOffset(pan.Offset.Y - delta.Y);
        e.Handled = true;
    }

    private void PanUp(object sender, MouseButtonEventArgs e)
    {
        if (_pan?.Button != e.ChangedButton) return;
        CanvasView.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void PanLost(object sender, MouseEventArgs e)
    {
        if (_pan == null || CanvasView.IsMouseCaptured) return;
        _pan = null;
        CanvasView.ForceCursor = false;
        CanvasView.ClearValue(CursorProperty);
    }

    internal MarginPicture Snapshot()
    {
        var caption = Caption.Text.Trim();
        if (_previous != null && _initial.SequenceEqual(Paper.Strokes)) return _previous with { Caption = caption };
        if (Paper.Strokes.Count == 0)
        {
            if (_previous?.Background is not { } plain) throw new InvalidDataException("请先写下笔记。");
            return new MarginPicture(_previous.Id, plain, caption);
        }
        return Render(_previous, Backdrop.Source as System.Windows.Media.Imaging.BitmapSource, Paper.Strokes, caption);
    }

    private static (int Width, int Height) SheetSize(System.Windows.Media.Imaging.BitmapSource source)
    {
        var scale = 1440d / Math.Max(source.PixelWidth, source.PixelHeight);
        return (Math.Max(1, (int)Math.Round(source.PixelWidth * scale)),
            Math.Max(1, (int)Math.Round(source.PixelHeight * scale)));
    }

    internal static MarginPicture Render(MarginPicture? previous, System.Windows.Media.Imaging.BitmapSource? source,
        StrokeCollection strokes, string caption)
    {
        using var ink = new MemoryStream();
        strokes.Save(ink);
        if (ink.Length > MarginPicture.MaxStrokeBytes) throw new InvalidDataException("笔迹过多，请分成两张图片。");
        var (width, height) = source == null ? (1200, 740) : SheetSize(source);
        var preview = MarginImageCodec.Png(width, height, drawing =>
        {
            if (source != null) drawing.DrawImage(source, new Rect(0, 0, width, height));
            strokes.Draw(drawing);
        });
        return new MarginPicture(previous?.Id ?? Guid.NewGuid(), preview, caption)
        {
            Original = previous?.Background,
            Strokes = ink.ToArray()
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!Apply.IsEnabled) return;
        try
        {
            var picture = Snapshot();
            if (picture.Size > _budget) throw new InvalidDataException("本篇配图已达 32 MB，请先精简其他配图。");
            Result = picture;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status.Text = ex is InvalidDataException ? ex.Message : "图片暂未保存。笔迹仍在，请重试。";
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void BeforeClose(object? sender, CancelEventArgs e)
    {
        if (Result != null || _initial.SequenceEqual(Paper.Strokes) && Caption.Text == (_previous?.Caption ?? "")) return;
        e.Cancel = System.Windows.MessageBox.Show(this, "本次圈画或图注尚未保存。要放弃修改吗？", "页边笔记",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        // 拖动未松手时不要改变正在画的形状，也不要在预览笔画落纸前保存。
        if ((_start != null || _pan != null) && e.Key != Key.Escape)
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (_pan != null) CanvasView.ReleaseMouseCapture();
            else if (_start != null) Paper.ReleaseMouseCapture();
            else Close();
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) Save_Click(sender, e);
        else if (Caption.IsKeyboardFocusWithin) return;
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Add or Key.OemPlus) ZoomAt(_zoom * 1.25);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Subtract or Key.OemMinus) ZoomAt(_zoom / 1.25);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.D0 or Key.NumPad0) ZoomAt(1);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) MoveStep(-1);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y ||
            Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z) MoveStep(1);
        else if (Keyboard.Modifiers != ModifierKeys.None) return;
        else if (e.Key is >= Key.D1 and <= Key.D6) ChooseColor(e.Key - Key.D1);
        else if (e.Key == Key.P) Pen.IsChecked = true;
        else if (e.Key == Key.H) Marker.IsChecked = true;
        else if (e.Key == Key.O) Ellipse.IsChecked = true;
        else if (e.Key == Key.R) Box.IsChecked = true;
        else if (e.Key == Key.A) Arrow.IsChecked = true;
        else if (e.Key == Key.E) Erase.IsChecked = true;
        else if (e.Key == Key.Space && CanvasView.IsMouseOver) { e.Handled = true; return; }
        else return;
        e.Handled = true;
    }
}
