using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using Image = System.Windows.Controls.Image;
using static LightTranslate.Infrastructure.Reading.NotebookExport;

namespace LightTranslate.App;

public partial class NotebookExportWindow : Window
{
    private readonly ReadingSnapshot _book;
    private readonly PageAnnotation? _active;
    private readonly PageAnnotation[] _matches;
    private readonly ReadingNote[] _matchedNotes;
    private bool _ready;

    internal NotebookExportWindow(ReadingSnapshot book, PageAnnotation? active, PageAnnotation[] matches, bool filtered,
        ReadingNote[]? matchedNotes = null)
    {
        _book = Selected = book;
        _active = active;
        _matches = matches;
        _matchedNotes = matchedNotes ?? [];
        InitializeComponent();
        if (SystemParameters.WorkArea is { Width: > 0, Height: > 0 } area)
        {
            Width = Math.Clamp(area.Width - 50, MinWidth, Width);
            Height = Math.Clamp(area.Height - 42, MinHeight, Height);
        }
        Current.Visibility = active is null ? Visibility.Collapsed : Visibility.Visible;
        Matches.Visibility = matches.Length == 0 || matches.Length == book.Annotations.Count ? Visibility.Collapsed : Visibility.Visible;
        Matches.Content = $"当前筛选的 {matches.Length + _matchedNotes.Length} 条";
        KeepImages.Content = $"原页图文（{book.Annotations.Count}）";
        KeepNotes.Content = $"段落摘录（{book.Notes.Count}）";
        KeepTerms.Content = $"本文术语（{book.Glossary.Count}）";
        KeepAnalysis.Visibility = book.Notes.Any(n => n.Analysis.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
        KeepImages.IsEnabled = book.Annotations.Count > 0;
        KeepNotes.IsEnabled = book.Notes.Count > 0;
        KeepTerms.IsEnabled = book.Glossary.Count > 0;
        if (filtered)
        {
            Matches.Visibility = Visibility.Visible;
            Matches.IsChecked = true;
        }
        _ready = true;
        Rebuild();
    }

    internal ReadingSnapshot Selected { get; private set; }
    internal bool IsFeishu => Cloud.IsChecked == true;
    internal string Extension => Pdf.IsChecked == true ? ".pdf" : Markdown.IsChecked == true ? ".md" : ".docx";

    private void Change(object sender, RoutedEventArgs args)
    {
        if (_ready) Rebuild();
    }

    internal void Rebuild()
    {
        var entire = Entire.IsChecked == true;
        Include.Visibility = entire ? Visibility.Visible : Visibility.Collapsed;
        KeepAnalysis.IsEnabled = KeepNotes.IsChecked == true;
        FormatTip.Text = IsFeishu ? "单文件内嵌原图。导入飞书云文档后可编辑文字，并通过标题定位图表。" :
            Extension == ".md" ? "图片保存在同名资源目录，移动时请一并带走。" :
            Extension == ".pdf" ? "保留版面和原图，适合归档、打印与传阅。" :
            "可编辑的 Word 正文。配图和公式内嵌，公式源码保存在图片说明中。";
        var subset = !entire && Current.IsChecked != true;
        Selected = _book with
        {
            Annotations = entire ? KeepImages.IsChecked == true ? _book.Annotations : [] :
                Current.IsChecked == true && _active is not null ? [_active] : _matches,
            Notes = subset ? _matchedNotes : !entire || KeepNotes.IsChecked != true ? [] : KeepAnalysis.IsChecked == true ? _book.Notes :
                _book.Notes.Select(n => n with { Analysis = "" }).ToArray(),
            Glossary = entire && KeepTerms.IsChecked == true ? _book.Glossary : []
        };
        var pictures = Selected.Notes.Sum(n => n.Markup?.Pictures.Count ?? 0) +
            Selected.Annotations.Sum(n => n.Markup?.Pictures.Count ?? 0);
        KeepPictures.Visibility = pictures > 0 ? Visibility.Visible : Visibility.Collapsed;
        KeepPictures.Content = $"保留配图和手写（{pictures}）";
        if (pictures > 0 && KeepPictures.IsChecked != true)
        {
            Selected = Selected with
            {
                Annotations = Selected.Annotations.Select(a => a with { Markup = a.Markup?.WithoutPictures() }).ToArray(),
                Notes = Selected.Notes.Select(n => n with { Markup = n.Markup?.WithoutPictures() }).ToArray()
            };
            pictures = 0;
        }
        var count = Selected.Annotations.Count;
        var notes = Selected.Notes.Count;
        var terms = Selected.Glossary.Count;
        Summary.Text = $"{count} 张原图    {notes} 条摘录    {terms} 组术语" +
            (pictures > 0 ? $"    {pictures} 张配图" : "");
        Confirm.Content = IsFeishu ? "保存飞书版 .docx" : "选择保存位置";
        Confirm.IsEnabled = count + notes + terms > 0;
        Pages.ItemsSource = null;
        try
        {
            if (Confirm.IsEnabled)
            {
                Pages.ItemsSource = Contents(Selected, IsFeishu).ToArray();
                if (Pages.Items.Count > 0) Pages.ScrollIntoView(Pages.Items[0]);
            }
            Empty.Text = "请选择至少一类笔记。";
        }
        catch (InvalidDataException ex)
        {
            Empty.Text = ex.Message;
            Confirm.IsEnabled = false;
        }
        Empty.Visibility = Confirm.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Confirm_Click(object sender, RoutedEventArgs args) => DialogResult = true;
}

/// <summary>只为视口中的段落创建预览，不修改导出时使用的原始像素。</summary>
public sealed class NotebookPreview : Decorator
{
    public static readonly DependencyProperty PartProperty = DependencyProperty.Register(nameof(Part),
        typeof(Part), typeof(NotebookPreview), new PropertyMetadata(null, (d, _) => ((NotebookPreview)d).Refresh()));

    public Part? Part
    {
        get => (Part?)GetValue(PartProperty);
        set => SetValue(PartProperty, value);
    }

    private void Refresh()
    {
        if (Part is not { } part) { Child = null; return; }
        if (part.Style == Format.Grid)
        {
            try
            {
                var rows = TableCells(part.Text);
                var grid = new Grid();
                for (var i = 0; i < rows[0].Length; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 112 });
                for (var row = 0; row < rows.Length; row++)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    for (var col = 0; col < rows[row].Length; col++)
                    {
                        var cell = new Border { BorderThickness = new Thickness(.5), Padding = new Thickness(9,7,9,7),
                            Child = new TextBlock { Text = rows[row][col], TextWrapping = TextWrapping.Wrap, LineHeight = 21,
                                FontWeight = row == 0 ? FontWeights.SemiBold : FontWeights.Normal } };
                        ((TextBlock)cell.Child).SetResourceReference(TextBlock.ForegroundProperty, "ReaderInk");
                        cell.SetResourceReference(Border.BorderBrushProperty, "ReaderLine");
                        cell.SetResourceReference(Border.BackgroundProperty, row == 0 ? "ReaderActive" : "ReaderPaper");
                        Grid.SetRow(cell,row);
                        Grid.SetColumn(cell,col);
                        grid.Children.Add(cell);
                    }
                }
                Child = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            }
            catch (InvalidDataException bad) { Child = new TextBlock { Text = bad.Message }; }
            return;
        }
        if (part.Png is { } png)
        {
            using var stream = new MemoryStream(png, false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (part.Width > part.Height) image.DecodePixelWidth = Math.Min(1040, part.Width);
            else image.DecodePixelHeight = Math.Min(740, part.Height);
            image.EndInit();
            image.Freeze();
            var picture = new Image { Source = image, Stretch = System.Windows.Media.Stretch.Uniform, MaxHeight = 260,
                MaxWidth = Math.Min(580, part.Width < 90 ? part.Width * 1.17 : part.Width * .58) };
            Child = new Border { Background = System.Windows.Media.Brushes.White, Padding = new Thickness(5), Child = picture };
            return;
        }
        if (part.Style is Format.Text or Format.Quote &&
            Core.Text.MathTextParser.ParseForDisplay(part.Text).Any(p => p.Kind != Core.Text.MathTextKind.Text))
        {
            Child = new MathTextView { Text = part.Text, ReadingScale = .94, Role = ReadingRole.Translation };
            return;
        }
        var heading = part.Style is Format.Title or Format.Heading or Format.Section;
        var font = part.Style switch { Format.Title => 24, Format.Section => 20, Format.Heading => 17,
            Format.Detail => 12.5, Format.Quote => 15.5, _ => 15 };
        var text = new TextBlock
        {
            Text = part.Text, FontSize = font, LineHeight = font * 1.66, TextWrapping = TextWrapping.Wrap,
            FontFamily = new System.Windows.Media.FontFamily(heading || part.Style == Format.Quote ? "Georgia, Noto Serif SC, Microsoft YaHei UI" : "Segoe UI, Microsoft YaHei UI"),
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, heading ? 6 : 0, 0, 0)
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, heading ? "ReaderTitle" :
            part.Style is Format.Detail or Format.Quote ? "ReaderSubtle" : "ReaderInk");
        Child = text;
    }
}
