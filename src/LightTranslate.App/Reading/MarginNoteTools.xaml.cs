using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Infrastructure.Selection;
using Button = System.Windows.Controls.Button;
using DataFormats = System.Windows.DataFormats;
using Color = System.Windows.Media.Color;
using IDataObject = System.Windows.IDataObject;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class MarginNoteTools : UserControl
{
    internal Func<MarginMarkup?, bool>? Commit { get; set; }
    internal Func<long>? RemainingBytes { get; set; }
    internal event Action<string>? Message;
    internal Task Import { get; private set; } = Task.CompletedTask;
    private int _generation;
    private int _queued;
    private string? _key;
    private MarginPicture? _removed;
    private int _removedAt;
    private int _index;
    private MarginMarkup _value = new();
    private Action? _previewChanged;
    internal MarginMarkup Value => _value;
    private MarginPicture? Current => _value.Pictures.ElementAtOrDefault(_index);
    private long Remaining => RemainingBytes?.Invoke() ?? MarginMarkup.MaxBookBytes - _value.Size;

    public MarginNoteTools()
    {
        InitializeComponent();
        ConnectPictureMenu();
        foreach (var color in Enum.GetValues<MarginColor>())
        {
            var label = color == MarginColor.Auto ? "恢复默认颜色" : MarginMarkup.Label(color);
            var b = Mark(color, label);
            var dot = new System.Windows.Shapes.Ellipse { Width = 13, Height = 13, StrokeThickness = 1 };
            if (color == MarginColor.Auto)
            {
                dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ReaderSubtle");
                b.Content = new Grid
                {
                    Children =
                    {
                        dot, new System.Windows.Shapes.Path
                        {
                            Data = Geometry.Parse("M2 11L11 2"), Style = (Style)FindResource("Glyph"),
                            Height = 10, Width = 10
                        }
                    }
                };
            }
            else
            {
                dot.Fill = new SolidColorBrush(Tone(color));
                b.Content = dot;
            }
            b.Click += (_, _) => Change(_value with { Color = color });
        }
        foreach (var symbol in Enum.GetValues<MarginSymbol>().Skip(1))
        {
            var b = Mark(symbol, MarginMarkup.Label(symbol) + "，再点取消");
            b.Content = new System.Windows.Shapes.Path
            {
                Style = (Style)FindResource("Glyph"),
                Width = 14,
                Height = 14,
                Data = Geometry.Parse(symbol switch
                {
                    MarginSymbol.Star => "M12,2 L15,8.5 22,9.5 17,14.4 18.2,21.5 12,18 5.8,21.5 7,14.4 2,9.5 9,8.5 Z",
                    MarginSymbol.Question => "M6,7 A6,5 0 1 1 15,11 Q12,12 12,15 M12,19 V20",
                    _ => "M3,12 L9,18 21,5"
                }),
                StrokeThickness = symbol == MarginSymbol.Star ? 1.7 : 2.3
            };
            b.Click += (_, _) => Change(_value with { Symbol = _value.Symbol == symbol ? MarginSymbol.None : symbol });
        }
        SizeChanged += (_, _) =>
        {
            PasteLabel.Visibility = Visible(ActualWidth >= 164);
            NoteLabel.Text = ActualWidth >= 143 ? "我的笔记" : "笔记";
            // 常见双栏宽度下一行排完。更窄时将记号整体换行。
            var compact = ActualWidth < 9 * 19;
            foreach (Button b in Marks.Children)
            {
                b.Width = Math.Clamp(Math.Floor((ActualWidth - 2) / (compact ? 6 : 9)), 18, 27);
                b.MinHeight = 24;
            }
        };
    }

    private Button Mark(object tag, string label)
    {
        var b = new Button
        {
            Width = 22,
            MinHeight = 24,
            Padding = new Thickness(0),
            Tag = tag,
            ToolTip = label,
            Style = (Style)FindResource("MarkIcon")
        };
        AutomationProperties.SetName(b, label);
        Marks.Children.Add(b);
        return b;
    }

    internal static Color Tone(MarginColor color) => color switch
    {
        MarginColor.Amber => Color.FromRgb(204, 133, 16),
        MarginColor.Coral => Color.FromRgb(209, 77, 61),
        MarginColor.Teal => Color.FromRgb(15, 137, 116),
        MarginColor.Blue => Color.FromRgb(45, 111, 197),
        MarginColor.Violet => Color.FromRgb(134, 88, 187),
        _ => Color.FromRgb(68, 104, 142)
    };

    internal static string Symbol(MarginSymbol symbol) => symbol switch
    {
        MarginSymbol.Star => "★ ",
        MarginSymbol.Question => "? ",
        MarginSymbol.Check => "✓ ",
        _ => ""
    };

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    // 编辑中只在停顿后排版。切换笔记或隐藏编辑区时马上移除旧条目的预览。
    internal void AttachPreview(TextBox editor, MathTextView preview, FrameworkElement? panel = null)
    {
        var host = panel ?? preview;
        var delay = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(190) };
        void Refresh(string text)
        {
            if (preview.Text != text) preview.Text = text;
            host.Visibility = Visible(text.Length != 0);
        }
        void Schedule(bool reset)
        {
            delay.Stop();
            var possible = editor.IsVisible && MathTextParser.MayContainMath(editor.Text);
            if (reset || !possible) Refresh("");
            if (possible) delay.Start();
        }
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            var text = editor.Text;
            Refresh(editor.IsVisible && MathTextParser.HasDisplayFormula(text) ? text : "");
        };
        _previewChanged = () => Schedule(true);
        editor.IsVisibleChanged += (_, _) => Schedule(true);
        editor.TextChanged += (_, _) => Schedule(false);
    }

    internal void Attach(TextBox editor)
    {
        editor.PreviewKeyDown += PasteKey;
        PreviewKeyDown += PasteKey;
        editor.AllowDrop = true;
        AllowDrop = true;
        foreach (var host in new UIElement[] { editor, this })
        {
            host.PreviewDragOver += (_, e) =>
            {
                if (!IsImageDrop(e)) return;
                e.Effects = System.Windows.DragDropEffects.Copy;
                e.Handled = true;
            };
            host.PreviewDrop += (_, e) =>
            {
                if (!IsImageDrop(e) || e.Data.GetData(DataFormats.FileDrop, false) is not string[] paths) return;
                e.Handled = true;
                e.Effects = System.Windows.DragDropEffects.Copy;
                StartImport(MarginImageCodec.Files(paths));
            };
        }
        var context = new ContextMenu();
        foreach (var (label, command) in new[]
        {
            ("撤销", ApplicationCommands.Undo), ("重做", ApplicationCommands.Redo),
            ("剪切", ApplicationCommands.Cut), ("复制", ApplicationCommands.Copy),
            ("粘贴文字", ApplicationCommands.Paste), ("全选", ApplicationCommands.SelectAll)
        })
            context.Items.Add(new MenuItem { Header = label, Command = command, CommandTarget = editor });
        var paste = new MenuItem { Header = "粘贴图片", InputGestureText = "Ctrl+V" };
        paste.Click += Paste_Click;
        context.Items.Insert(5, paste);
        editor.ContextMenu = context;
    }

    internal static bool IsImageDrop(System.Windows.DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop, false) &&
        e.Data.GetData(DataFormats.FileDrop, false) is string[] { Length: > 0 } paths &&
        paths.All(MarginImageCodec.IsImageFile);

    private void PasteKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || !IsVisible || !IsEnabled || sender is TextBox { IsReadOnly: true }) return;
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control ||
            e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift)
            e.Handled = TryPaste(sender is TextBox);
    }

    internal void Display(string? key, MarginMarkup? value)
    {
        if (key != _key)
        {
            _previewChanged?.Invoke();
            _generation++;
            _queued = 0;
            ImportStatus.Visibility = Visibility.Collapsed;
            _index = 0;
            _removed = null;
            Report("");
        }
        else if (ReferenceEquals(value, _value) || value == null && _value.IsEmpty) return;
        _key = key;
        _value = value ?? new MarginMarkup();
        Update();
    }

    private void Update()
    {
        foreach (Button b in Marks.Children)
        {
            var active = b.Tag.Equals(_value.Color) || b.Tag.Equals(_value.Symbol);
            b.SetResourceReference(BackgroundProperty, active ? "ReaderActive" : "ReaderPaper");
            b.SetResourceReference(BorderBrushProperty, active ? "ReaderAccent" : "ReaderPaper");
            b.SetResourceReference(ForegroundProperty, active ? "ReaderAccent" : "ReaderSubtle");
            AutomationProperties.SetHelpText(b, active ? "已选用" : "");
        }
        var count = _value.Pictures.Count;
        _index = Math.Clamp(_index, 0, Math.Max(0, count - 1));
        Position.Text = $"{_index + 1}/{count}";
        Prev.IsEnabled = _index > 0;
        Next.IsEnabled = _index + 1 < count;
        Prev.Visibility = Next.Visibility = Position.Visibility = Visible(count > 1);
        Gallery.Visibility = Visible(count > 0);
        Restore.Visibility = Visible(_removed != null);
        Restore.IsEnabled = count < MarginMarkup.MaxPictures;
        Caption.Text = Current?.Caption ?? "";
        Caption.Visibility = Visible(Caption.Text.Length > 0);
        Caption.ToolTip = Caption.Text;
        try
        {
            var image = Current?.Preview;
            if (!ReferenceEquals(Photo.Tag, image))
            {
                Photo.Source = image == null ? null : NoteThumbnail.Read(image, 760, 460);
                Photo.Tag = image;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Photo.Source = null;
            Photo.Tag = null;
            Report("暂时无法显示这张图片，原笔记已保留。");
        }
    }

    private void Report(string message)
    {
        Hint.Text = message;
        Hint.Visibility = Visible(message.Length > 0);
        if (message.Length > 0) Hint.BringIntoView();
    }

    internal bool Change(MarginMarkup next)
    {
        Report("");
        if (next == _value) return true;
        if (next.Pictures.Count > MarginMarkup.MaxPictures)
        {
            Report($"每条笔记最多 {MarginMarkup.MaxPictures} 张图，可在另一条笔记继续添加。");
            return false;
        }
        if (!next.IsValid() || next.Size - _value.Size > Remaining)
        {
            Report("配图无法保存。本篇配图和笔迹上限为 32 MB，请精简图片。");
            return false;
        }
        if (Commit?.Invoke(next.IsEmpty ? null : next) != true)
        {
            Report("未写入，请重新选中笔记后重试。");
            return false;
        }
        _value = next;
        Update();
        return true;
    }

    internal bool Insert(params MarginPicture[] pictures)
    {
        if (pictures.Length == 0 || !Change(_value with { Pictures = [.. _value.Pictures, .. pictures] })) return false;
        _index = _value.Pictures.Count - 1;
        Update();
        Gallery.BringIntoView();
        return true;
    }

    private void Previous_Click(object sender, RoutedEventArgs e) { _index--; Update(); }
    private void Next_Click(object sender, RoutedEventArgs e) { _index++; Update(); }

    private void ConnectPictureMenu()
    {
        var menu = Preview.ContextMenu = new ContextMenu();
        MenuItem Add(string name, RoutedEventHandler handler)
        {
            var item = new MenuItem { Header = name };
            item.Click += handler;
            menu.Items.Add(item);
            return item;
        }
        Add("放大、圈画或编辑图注", Edit_Click);
        Add("复制带标记的图片", CopyPhoto_Click);
        Add("图片另存为 PNG…", SavePhoto_Click);
        var left = Add("向前移一张", (_, _) => MovePhoto(-1));
        var right = Add("向后移一张", (_, _) => MovePhoto(1));
        Add("移出这张图片", Remove_Click);
        menu.Opened += (_, _) =>
        {
            left.IsEnabled = _index > 0;
            right.IsEnabled = _index + 1 < _value.Pictures.Count;
        };
    }

    internal void MovePhoto(int step)
    {
        var target = _index + step;
        if (Current == null || (uint)target >= _value.Pictures.Count) return;
        var list = _value.Pictures.ToArray();
        (list[_index], list[target]) = (list[target], list[_index]);
        if (!Change(_value with { Pictures = list })) return;
        _index = target;
        Update();
    }

    private async void CopyPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } picture) return;
        try
        {
            var result = await PlainTextCopy.WritePictureAsync(picture.Preview,
                () => IsVisible && ReferenceEquals(Current, picture));
            if (result == ClipboardWriteResult.Superseded || !ReferenceEquals(Current, picture)) return;
            if (result != ClipboardWriteResult.Written) Report(PlainTextCopy.Message(result));
            else
            {
                var label = "已复制图片与圈画。";
                if (Message != null) Message.Invoke(label);
                else Report(label);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report("无法复制图片，请稍后重试或另存为 PNG。");
        }
    }

    private async void SavePhoto_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } picture) return;
        var choose = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存带标记的图片",
            Filter = "PNG 图片|*.png",
            FileName = $"笔记配图-{_index + 1}.png",
            DefaultExt = ".png",
            AddExtension = true,
            AddToRecent = false,
            OverwritePrompt = true
        };
        if (choose.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await LightTranslate.Infrastructure.Reading.MarginImageReader.SavePreviewAsync(
                choose.FileName, picture, CancellationToken.None);
            if (Message != null) Message.Invoke("已保存当前配图。");
            else Report("已保存当前配图。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report("图片未保存。请确认扩展名为 .png，并选择可写入的位置。");
        }
    }
    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } picture) return;
        var index = _index;
        if (!Change(_value with { Pictures = _value.Pictures.Where(p => p.Id != picture.Id).ToArray() })) return;
        _removed = picture;
        _removedAt = index;
        Update();
        Restore.BringIntoView();
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_removed == null) return;
        var list = _value.Pictures.ToList();
        var index = Math.Min(list.Count, _removedAt);
        list.Insert(index, _removed);
        if (!Change(_value with { Pictures = list.ToArray() })) return;
        _index = index;
        _removed = null;
        Update();
        Gallery.BringIntoView();
    }

    private void Paste_Click(object sender, RoutedEventArgs e) => TryPaste(false);

    internal bool TryPaste(bool preferText, IDataObject? data = null)
    {
        if (!IsEnabled || !IsVisible || _key == null) return false;
        try
        {
            var batch = MarginImageCodec.Capture(data ?? System.Windows.Clipboard.GetDataObject(), preferText);
            if (batch == null)
            {
                if (!preferText) Report("请先复制截图或图片，也可从本地插入。");
                return false;
            }
            StartImport(batch);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(ex is InvalidDataException ? ex.Message : "未能读取图片，请重新复制或从本地插入。");
            return true;
        }
    }

    internal void StartImport(MarginImageCodec.Batch batch)
    {
        if (batch.Count < 1 || !IsEnabled || !IsVisible || _key == null)
        {
            batch.Dispose();
            return;
        }
        if (batch.Count > MarginMarkup.MaxPictures - _value.Pictures.Count - _queued)
        {
            batch.Dispose();
            Report($"每条笔记最多 {MarginMarkup.MaxPictures} 张图。请减少图片数量或换一条笔记。");
            return;
        }
        Report("");
        _queued += batch.Count;
        ImportStatus.Visibility = Visibility.Visible;
        Import = ImportAsync(Import, batch, _generation);
    }

    private async Task ImportAsync(Task previous, MarginImageCodec.Batch batch, int generation)
    {
        try
        {
            await previous;
            if (_generation != generation) return;
            var pictures = await Task.Run(batch.Decode);
            if (_generation != generation || !IsVisible)
            {
                Message?.Invoke("笔记已切换，未将图片插入其他位置。请回到原笔记重新粘贴。");
                return;
            }
            Insert(pictures);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_generation == generation)
                Report(ex is InvalidDataException ? ex.Message : "图片未插入。请检查文件是否可读，支持 PNG、JPEG 或 BMP。");
        }
        finally
        {
            batch.Dispose();
            if (_generation == generation)
            {
                _queued -= batch.Count;
                ImportStatus.Visibility = Visible(_queued > 0);
            }
        }
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        var choose = new Microsoft.Win32.OpenFileDialog
        {
            Title = "插入笔记图片",
            Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true,
            AddToRecent = false,
            Multiselect = true
        };
        var key = _key;
        if (choose.ShowDialog(Window.GetWindow(this)) != true || _key != key) return;
        StartImport(MarginImageCodec.Files(choose.FileNames));
    }

    private void Sketch_Click(object sender, RoutedEventArgs e) => OpenSketch(null);
    internal void AnnotateCopy(byte[] bytes)
    {
        try
        {
            var bitmap = NoteThumbnail.Read(bytes, MarginPicture.MaxSide, MarginPicture.MaxSide);
            AnnotateCopy(bitmap);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report("无法创建圈画副本。原页截图已保留。");
        }
    }

    internal void AnnotateCopy(System.Windows.Media.Imaging.BitmapSource bitmap)
    {
        try { OpenSketch(MarginImageCodec.Normalize(bitmap), true); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report("暂时无法制作配图副本，请缩小原页选区再试。");
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e) => OpenSketch(Current);
    internal void OpenSketch(MarginPicture? previous, bool copy = false)
    {
        if ((previous == null || copy) && _value.Pictures.Count >= MarginMarkup.MaxPictures)
        {
            Report("这条笔记已有 8 张配图，请先移出一张。");
            return;
        }
        var key = _key;
        try
        {
            var dialog = new MarginSketchWindow(previous, Remaining + (copy ? 0 : previous?.Size ?? 0))
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true || dialog.Result is not { } next || key != _key) return;
            if (previous == null || copy) Insert(next);
            else Change(_value with { Pictures = _value.Pictures.Select(p => p.Id == previous.Id ? next : p).ToArray() });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report("无法打开这张图的笔迹。原图和预览已保留。");
        }
    }
}
