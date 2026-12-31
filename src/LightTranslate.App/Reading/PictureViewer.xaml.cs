using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using Cursors = System.Windows.Input.Cursors;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class PictureViewer : UserControl
{
    private UIElement? _returnFocus;
    private FrameworkElement? _owner;
    private TextBox? _editor;
    private Action? _annotate;
    private Border? _spacer;
    private int _version;
    private Point? _drag;
    private PictureViewport _view;
    private readonly MatrixTransform _transform = new();
    internal PictureViewport Viewport => _view;
    internal bool IsOpen => Visibility == Visibility.Visible;
    private ScreenSize SizeAvailable => new(Stage.ActualWidth, Stage.ActualHeight);

    public PictureViewer()
    {
        InitializeComponent();
        Sheet.RenderTransform = _transform;
        Unloaded += (_, _) => Close(false);
    }

    internal void Attach(FrameworkElement frame, Image thumbnail, TextBox editor,
        Func<string> caption, Func<byte[]?> original, MarginNoteTools? tools = null)
    {
        frame.Cursor = Cursors.Hand;
        frame.Focusable = true;
        frame.ToolTip = "放大查看笔记图片";
        System.Windows.Automation.AutomationProperties.SetName(frame, "放大查看笔记图片");
        frame.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (thumbnail.Source is not BitmapSource image) return;
            e.Handled = true;
            Open(frame, image, editor, caption(), original(), tools);
        };
        frame.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space) || thumbnail.Source is not BitmapSource image) return;
            e.Handled = true;
            Open(frame, image, editor, caption(), original(), tools);
        };
        frame.IsVisibleChanged += (_, _) =>
        {
            if (!frame.IsVisible && _owner == frame) Close(false);
        };
    }

    internal void OpenSource(FrameworkElement owner, BitmapSource image, TextBox editor, string title, MarginNoteTools tools) =>
        Open(owner, image, editor, title, null, tools);

    private void AnnotateCopy_Click(object sender, RoutedEventArgs args)
    {
        var draw = _annotate;
        Close();
        draw?.Invoke();
    }

    private async void Open(FrameworkElement owner, BitmapSource initial, TextBox editor, string title, byte[]? bytes,
        MarginNoteTools? tools)
    {
        if (IsOpen || !owner.IsVisible) return;
        var version = ++_version;
        Back.Visibility = Visibility.Visible;
        _owner = owner;
        _annotate = tools == null || !tools.IsVisible ? null : () =>
        {
            if (bytes != null) tools.AnnotateCopy(bytes);
            else tools.AnnotateCopy(initial);
        };
        AnnotateCopy.Visibility = _annotate == null ? Visibility.Collapsed : Visibility.Visible;
        _editor = editor;
        MemoLine.Visibility = editor.IsVisible && editor.IsEnabled && !editor.IsReadOnly
            ? Visibility.Visible : Visibility.Collapsed;
        MemoSummary.Text = string.IsNullOrWhiteSpace(editor.Text) ? "写下对这张图的观察…" :
            LightTranslate.Core.Reading.ReadingGuide.Snippet(editor.Text, length: 130);
        _returnFocus = Keyboard.FocusedElement as UIElement;
        Caption.Text = string.IsNullOrWhiteSpace(title) ? "笔记图片" :
            LightTranslate.Core.Reading.ReadingGuide.Snippet(title, length: 110);
        Hint.Text = "滚轮缩放　·　拖动平移　·　双击放大或还原　·　Esc 返回";
        Artwork.Source = initial;
        Visibility = Visibility.Visible;
        UpdateLayout();
        Focus();
        RenderImage(initial);
        if (bytes == null || initial is BitmapImage { DecodePixelWidth: 0, DecodePixelHeight: 0 }) return;

        // 立即显示缩略图，原图在后台按需解码。关闭或换图后不再回写。
        try
        {
            var full = await Task.Run(() => NoteThumbnail.Read(bytes, 4096, 4096));
            if (_version == version && IsOpen) RenderImage(full);
        }
        catch (Exception e) when (e is System.IO.IOException or FormatException or NotSupportedException
            or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (_version == version && IsOpen) Hint.Text = "未能载入大图，正在显示缩略图。按 Esc 返回。";
        }
    }

    private void RenderImage(BitmapSource image)
    {
        Artwork.Source = image;
        Dimensions.Text = $"{image.PixelWidth} × {image.PixelHeight}";
        Sheet.Width = image.PixelWidth;
        Sheet.Height = image.PixelHeight;
        var size = new ScreenSize(image.PixelWidth, image.PixelHeight);
        _view = _view.Bounds.IsEmpty ? PictureViewport.Fit(size, SizeAvailable) : _view.ReplaceImage(size);
        Paint();
    }

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsOpen || Artwork.Source is not BitmapSource source || Stage.ActualWidth <= 0 || Stage.ActualHeight <= 0) return;
        _view = _view.Bounds.IsEmpty
            ? PictureViewport.Fit(new(source.PixelWidth, source.PixelHeight), SizeAvailable)
            : _view.Resize(SizeAvailable);
        Paint();
    }

    private void Paint()
    {
        if (_view.Bounds.IsEmpty) return;
        var box = _view.Bounds;
        _transform.Matrix = new Matrix(box.Width / _view.Image.Width, 0, 0, box.Height / _view.Image.Height, box.Left, box.Top);
        UpdateMarker();
        ScaleText.Text = _view.Zoom <= 1 ? "适合窗口" : $"{_view.Zoom * 100:0}%";
        Sheet.Cursor = _drag != null ? Cursors.SizeAll : Cursors.Hand;
    }

    internal void ZoomAt(Point at, double factor)
    {
        if (!IsOpen) return;
        _view = _view.ZoomAt(new(at.X, at.Y), factor);
        Paint();
    }

    private void Stage_Wheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        ZoomAt(e.GetPosition(Stage), Math.Pow(1.2, Math.Clamp(e.Delta / 120d, -4, 4)));
    }

    private void Stage_Down(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(Stage);
        e.Handled = true;
        if (!_view.Bounds.Contains(new ScreenRect(point.X, point.Y, 0, 0)))
        {
            if (!_diagram) Close();
            return;
        }
        _pressLabel = _diagram && e.ClickCount == 1 ? DiagramAt(point) : null;
        _startLabel = point;
        Focus();
        if (e.ClickCount == 2)
        {
            ZoomAt(point, _view.Zoom > 1 ? 1 / _view.Zoom : 2);
            return;
        }
        if (_view.Zoom > 1 && Stage.CaptureMouse())
        {
            _drag = point;
            Sheet.Cursor = Cursors.SizeAll;
        }
    }

    private void Stage_Move(object sender, MouseEventArgs e)
    {
        if (_diagram && _drag == null) Mark(Hovered, DiagramAt(e.GetPosition(Stage)));
        if (_drag is not { } from) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        var at = e.GetPosition(Stage);
        _view = _view.Pan(at.X - from.X, at.Y - from.Y);
        _drag = at;
        Paint();
    }

    private void Stage_Up(object sender, MouseButtonEventArgs e)
    {
        var hit = _pressLabel;
        _pressLabel = null;
        EndDrag();
        if (_diagram && hit != null && (e.GetPosition(Stage) - _startLabel).Length < 5) LabelSelected?.Invoke(hit);
    }
    private void Stage_LostCapture(object sender, MouseEventArgs e) => EndDrag();

    private void EndDrag()
    {
        _drag = null;
        if (Stage.IsMouseCaptured) Stage.ReleaseMouseCapture();
        Paint();
    }

    private void Memo_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        StartWriting();
    }

    private void StartWriting()
    {
        if (_editor is not { IsVisible: true, IsEnabled: true, IsReadOnly: false } editor) return;
        if (_spacer == null && editor.Parent is Panel panel)
        {
            // 只移动编辑框，不复制正文。保留文本选择、撤销栈、输入法和原有保存事件。
            var index = panel.Children.IndexOf(editor);
            if (index < 0) return;
            _spacer = new Border { Height = editor.ActualHeight };
            panel.Children.RemoveAt(index);
            panel.Children.Insert(index, _spacer);
            MemoHost.Height = Math.Max(72, editor.MinHeight);
            MemoHost.Child = editor;
            MemoPanel.Visibility = Visibility.Visible;
            MemoLine.Visibility = Visibility.Collapsed;
            UpdateLayout();
            if (_returnFocus != editor) editor.CaretIndex = editor.Text.Length;
        }
        editor.Focus();
    }

    private void RestoreEditor()
    {
        if (_editor == null || _spacer?.Parent is not Panel panel) return;
        MemoHost.Child = null;
        var index = panel.Children.IndexOf(_spacer);
        panel.Children.RemoveAt(index);
        panel.Children.Insert(index, _editor);
        _spacer = null;
        MemoPanel.Visibility = Visibility.Collapsed;
    }

    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Key != Key.Escape && _editor?.IsKeyboardFocusWithin == true) return;
        if (e.Key == Key.Tab || e.Key == Key.System && e.SystemKey == Key.F4 ||
            e.Key is Key.Enter or Key.Space && (Back.IsKeyboardFocused || AnnotateCopy.IsKeyboardFocused)) return;
        e.Handled = true;
        var center = new Point(Stage.ActualWidth / 2, Stage.ActualHeight / 2);
        switch (e.Key)
        {
            case Key.Escape: Close(); return;
            case Key.E or Key.Enter: StartWriting(); return;
            case Key.Add or Key.OemPlus: ZoomAt(center, 1.2); return;
            case Key.Subtract or Key.OemMinus: ZoomAt(center, 1 / 1.2); return;
            case Key.D0 or Key.NumPad0 or Key.Home: _view = PictureViewport.Fit(_view.Image, SizeAvailable); break;
            case Key.Left: _view = _view.Pan(64, 0); break;
            case Key.Right: _view = _view.Pan(-64, 0); break;
            case Key.Up: _view = _view.Pan(0, 64); break;
            case Key.Down: _view = _view.Pan(0, -64); break;
            default: return;
        }
        Paint();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Close();

    private void Backdrop_Click(object sender, MouseButtonEventArgs e)
    {
        if (_diagram || e.OriginalSource != sender) return;
        e.Handled = true;
        Close();
    }

    internal void Close(bool restore = true)
    {
        if (!IsOpen) return;
        ++_version;
        EndDrag();
        var prior = _spacer != null ? _editor : _returnFocus;
        RestoreEditor();
        _editor = null;
        MemoSummary.Text = "";
        Visibility = Visibility.Collapsed;
        ClearDiagram();
        Artwork.Source = null;
        Caption.Text = Dimensions.Text = "";
        _view = default;
        _owner = null;
        _annotate = null;
        AnnotateCopy.Visibility = Visibility.Collapsed;
        _returnFocus = null;
        if (restore && prior is { IsVisible: true, IsEnabled: true }) prior.Focus();
    }
}
