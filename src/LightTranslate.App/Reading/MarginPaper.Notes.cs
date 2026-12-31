using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;

namespace LightTranslate.App;

public partial class MarginPaper
{
    private static readonly NoteThumbnail PreviewImages = new();
    private readonly DispatcherTimer _noteMathDelay = new() { Interval = TimeSpan.FromMilliseconds(190) };
    internal event Action<MarginColor>? MarkSelection;
    internal event Action<MarginColor>? MarkPending;
    private int _noteCount;

    internal void SetNoteCount(int count)
    {
        if (count == _noteCount) return;
        _noteCount = count;
        NoteCount.Text = $"笔记 {count}";
        if (!_updating) Fit();
    }

    private void ConnectMarkup()
    {
        NoteTools.Attach(Comment);
        _noteMathDelay.Tick += (_, _) =>
        {
            _noteMathDelay.Stop();
            var text = Comment.Text;
            NoteMath.Text = MathTextParser.ParseForDisplay(text).Any(p => p.Kind != MathTextKind.Text) ? text : "";
            MathPanel.Visibility = Show(NoteMath.Text.Length > 0);
        };
        foreach (var palette in new[] { QuickMarks, PendingMarks })
            foreach (var color in Enum.GetValues<MarginColor>().Skip(1))
            {
                var name = "标记为" + MarginMarkup.Label(color) + "并保留选文";
                var b = new Button
                {
                    Style = (Style)FindResource("ToolIcon"),
                    Width = palette == PendingMarks ? 21 : 24,
                    MinHeight = 28,
                    Focusable = false,
                    ToolTip = name,
                    Tag = color,
                    Content = new System.Windows.Shapes.Ellipse
                    {
                        Width = 14,
                        Height = 14,
                        Fill = new SolidColorBrush(MarginNoteTools.Tone(color))
                    }
                };
                AutomationProperties.SetName(b, name);
                b.Click += (_, _) =>
                {
                    _clickDelay.Stop();
                    if (_busy) return;
                    if (palette == PendingMarks) MarkPending?.Invoke(color);
                    else if (TextSelection != null) MarkSelection?.Invoke(color);
                };
                palette.Children.Add(b);
            }
    }

    private void ScheduleNoteMath()
    {
        _noteMathDelay.Stop();
        Prompt.Visibility = Show(Comment.Text.Length == 0);
        NoteMath.Text = "";
        MathPanel.Visibility = Visibility.Collapsed;
        if (Comment.Text.IndexOfAny(['$', '\\']) >= 0) _noteMathDelay.Start();
    }

    private static Color AccentFor(MarginPassage item, bool active) =>
        item.Markup is { Color: not MarginColor.Auto } mark ? MarginNoteTools.Tone(mark.Color) :
            active ? Color.FromRgb(180, 70, 44) : Color.FromRgb(48, 81, 114);

    private void ShowMarkup(MarginPassage item)
    {
        NoteTools.Display(item.Key, item.Markup);
        FormulaSource.Visibility = Show(item.Picture == null && !item.Graphic && (!item.Area || item.Saved) &&
            (MathOutputQuality.HasFormattedMath(item.Source) || MathOutputQuality.HasUnformattedMath(item.Source) ||
                item.Target.Length > 0 && (MathOutputQuality.HasUnformattedMath(item.Target) ||
                    MathTextParser.ParseForDisplay(item.Target).Any(p => p.Kind != MathTextKind.Text))));
        if (item.Markup is { Color: not MarginColor.Auto } mark)
        {
            var brush = new SolidColorBrush(MarginNoteTools.Tone(mark.Color));
            Note.BorderBrush = brush;
            Number.Foreground = brush;
        }
        else
        {
            Note.SetResourceReference(Border.BorderBrushProperty, "ReaderSun");
            Number.SetResourceReference(TextBlock.ForegroundProperty, "ReaderSun");
        }
    }

    internal BitmapSource? SourceRegion()
    {
        if (Selected is not { } item || _page == null || item.Page != CurrentPage ||
            Original.Source is not BitmapSource bitmap || item.Bounds.IsEmpty) return null;
        var x = bitmap.PixelWidth / _page.Width;
        var y = bitmap.PixelHeight / _page.Height;
        var bounds = PageAnnotationPolicy.Clip(item.Bounds.Inflate(4), _page.Width, _page.Height);
        var left = Math.Max(0, (int)Math.Floor(bounds.Left * x));
        var top = Math.Max(0, (int)Math.Floor(bounds.Top * y));
        var right = Math.Min(bitmap.PixelWidth, (int)Math.Ceiling(bounds.Right * x));
        var bottom = Math.Min(bitmap.PixelHeight, (int)Math.Ceiling(bounds.Bottom * y));
        if (right <= left || bottom <= top) return null;
        var crop = new CroppedBitmap(bitmap, new Int32Rect(left, top, right - left, bottom - top));
        crop.Freeze();
        return crop;
    }

    private void DrawPicture_Click(object sender, RoutedEventArgs e)
    {
        if (Selected?.Picture is not { Length: > 0 } bytes || !Personal.IsVisible || _busy) return;
        NoteTools.AnnotateCopy(bytes);
    }

    private void AdaptCard()
    {
        if (Selected is not { } item) return;
        var compact = Note.Width < 230;
        MarkLabel.Visibility = Show(!compact);
        var shortName = Note.Width < 258;
        var manual = _positions.ContainsKey(item.Key) || _left.ContainsKey(item.Key);
        CardMenu.Visibility = Show(compact);
        Copy.Visibility = StayOpen.Visibility = Show(!compact);
        Align.Visibility = Show(!compact && manual);
        NameLine.FontSize = shortName ? 14 : 16;
        Handle.ToolTip = $"{item.Label}　拖动可调整位置，拖过原页可换边";
        Number.Margin = new Thickness(0, 0, shortName ? 5 : 9, 0);
        Note.Padding = compact ? new Thickness(8, 7, 7, 8) : new Thickness(12, 10, 11, 10);
        var padding = new Thickness(shortName ? 4 : 7, 3, shortName ? 4 : 7, 3);
        Collect.Padding = Write.Padding = ShowExcerpt.Padding = padding;
        Translate.Padding = shortName ? new Thickness(6, 3, 6, 3) : new Thickness(10, 4, 10, 4);
        Translate.Margin = new Thickness(0, 0, shortName ? 1 : 5, 0);
        Translate.Content = item.Target.Length > 0 ? "重译" : compact ? "翻译" :
            item.Area ? "翻译选区" : item.Key == AbstractBlock?.Id ? "翻译摘要" : "翻译本段";
        ShowExcerpt.Content = _opened ? (compact ? "收起" : "收起原文") :
            item.Target.Length > 0 || compact ? "原文" : "展开原文";
    }

    private void OpenCardMenu(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item) return;
        var menu = new ContextMenu
        {
            PlacementTarget = CardMenu,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        void Add(string label, string tag, bool enabled = true)
        {
            var action = new MenuItem { Header = label, Tag = tag, IsEnabled = enabled };
            action.Click += Action;
            menu.Items.Add(action);
        }
        Add(item.Target.Length > 0 ? "复制译文" : "复制原文", "Copy", Copy.IsEnabled);
        Add(_pinned.Contains(item.Key) ? "取消固定" : "固定展开", "Keep");
        if (_positions.ContainsKey(item.Key) || _left.ContainsKey(item.Key)) Add("恢复自动对齐", "Reset");
        menu.IsOpen = true;
    }
}
