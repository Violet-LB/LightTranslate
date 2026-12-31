using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LightTranslate.Core.Reading;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class PageNotebook : UserControl
{
    private readonly ObservableCollection<PageAnnotation> _items = [];
    private readonly ListCollectionView _visibleNotes;
    private string[] _keywords = [];
    private AnnotationKind? _filterKind;
    private bool _indexOnly;
    private PageAnnotation? _beforeCrop;
    internal Guid? Recropping { get; private set; }
    internal bool HasFilter => _keywords.Length > 0 || _filterKind is not null;
    internal PageAnnotation[] Filtered => _visibleNotes.Cast<PageAnnotation>().ToArray();
    internal event Action? FeishuRequested;
    internal event Action? MaterialRequested;
    internal event Action? ActiveChanged;
    internal event Action? MatrixRequested;
    private void Matrix_Click(object sender, RoutedEventArgs e) => MatrixRequested?.Invoke();
    private void Capture_Click(object sender, RoutedEventArgs args) => MaterialRequested?.Invoke();

    internal void ShowEvidence(AnnotationEvidence evidence, Action<string> locate)
    {
        Citations.Children.Clear();
        var count = evidence.References.Count;
        EvidenceHost.Visibility = evidence.Translation.Length > 0 || count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CaptionTranslation.Visibility = evidence.Translation.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CaptionTranslation.Text = evidence.Translation;
        EvidenceExpander.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EvidenceExpander.Header = $"正文引用   {count} 处　·　展开查看原句和数值";
        EvidenceExpander.IsExpanded = false;
        foreach (var link in evidence.References)
        {
            var content = new StackPanel();
            var label = new TextBlock { Text = link.Locator + (link.Values.Count > 0 ? "     原文数值   " + string.Join("、", link.Values) : ""),
                FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            label.SetResourceReference(ForegroundProperty, "ReaderAccent");
            content.Children.Add(label);
            content.Children.Add(new TextBlock { Text = ReadingGuide.Snippet(link.Original, length: 200),
                FontFamily = new System.Windows.Media.FontFamily("Georgia, Microsoft YaHei UI"), FontSize = 14,
                TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 5, 0, 0) });
            if (link.Target.Length > 0)
            {
                var pair = new TextBlock { Text = ReadingGuide.Snippet(link.Target, length: 180), Margin = new Thickness(0, 6, 0, 0),
                    TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
                pair.SetResourceReference(ForegroundProperty, "ReaderProse");
                content.Children.Add(pair);
            }
            var button = new System.Windows.Controls.Button { Content = content,
                Style = (Style)FindResource("Outline"), HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                ToolTip = "点击定位到这段正文", Margin = new Thickness(0, 0, 0, 5) };
            button.Click += (_, _) => locate(link.Id);
            Citations.Children.Add(button);
        }
    }
    internal event Action? FilteredRequested;
    internal event Action<PageAnnotation?>? CropRequested;
    private bool _updating;
    private PageAnnotation? _removed;
    internal IReadOnlyList<PageAnnotation> Annotations => _items;
    internal PageAnnotation? Active { get; private set; }
    internal event Action? Changed;
    internal event Action? Completed;
    internal event Action? ExportRequested;
    internal event Action<PageAnnotation>? Selected;

    public PageNotebook()
    {
        InitializeComponent();
        _visibleNotes = new ListCollectionView(_items) { Filter = MatchNote };
        Entries.ItemsSource = _visibleNotes;
        Kind.ItemsSource = Enum.GetValues<AnnotationKind>().Select(PageAnnotation.Description).ToArray();
        NoteTools.Attach(Comment);
        NoteTools.Commit = markup =>
        {
            if (_updating || Active is not { } current) return false;
            var i = _items.IndexOf(current);
            if (i < 0) return false;
            Active = current with { Markup = markup };
            _items[i] = Active;
            Refresh();
            Changed?.Invoke();
            return true;
        };
    }

    internal void LoadNotes(IEnumerable<PageAnnotation> items)
    {
        _indexOnly = false;
        _beforeCrop = null;
        EndCrop();
        ResetScope();
        _items.Clear();
        foreach (var item in items.OrderBy(a => a.Page).ThenBy(a => a.Bounds.Top)) _items.Add(item);
        _removed = null;
        Active = null;
        Crop.Source = null;
        _updating = true;
        Label.Clear();
        Quote.Text = "";
        Comment.Clear();
        FormulaPreview.Text = "";
        _updating = false;
        Refresh();
    }

    internal void SaveMargin(PageAnnotation item)
    {
        if (!item.IsMargin) throw new ArgumentException("只接受页边译注。",nameof(item));
        var index = _items.ToList().FindIndex(n=>n.Id == item.Id);
        if (index >= 0) _items[index] = item;
        else _items.Insert(_items.TakeWhile(n=>n.Page < item.Page ||
            n.Page == item.Page && n.Bounds.Top <= item.Bounds.Top).Count(),item);
        if (Active?.Id == item.Id) Open(item);
        else Refresh();
        Changed?.Invoke();
    }

    internal void Add(PageAnnotation item)
    {
        ResetScope();
        var position = _items.TakeWhile(other => other.Page < item.Page ||
            other.Page == item.Page && other.Bounds.Top <= item.Bounds.Top).Count();
        _items.Insert(position, item);
        Open(item);
        Changed?.Invoke();
    }

    internal void Open(PageAnnotation item)
    {
        EndCrop();
        _indexOnly = false;
        Active = item;
        _updating = true;
        try
        {
            Kind.SelectedIndex = (int)item.Kind;
            Label.Text = item.DisplayLabel;
            Comment.Text = item.Comment;
            Quote.Text = ReadingGuide.Snippet(item.Quote, length: 140);
            Quote.ToolTip = item.Quote;
            Quote.Visibility = item.Quote.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Crop.Source = NoteThumbnail.Read(item.Image, 960, 528);
            ActiveChanged?.Invoke();
            Crop.MaxHeight = item.Kind == AnnotationKind.Character ? 92 : 176;
            Refresh();
            Scroll.ScrollToHome();
            Comment.Focus();
            Comment.CaretIndex = Comment.Text.Length;
        }
        finally { _updating = false; }
    }

    private void Refresh()
    {
        Entries.Tag = Active?.Id;
        Editor.Visibility = Active is not null && !_indexOnly ? Visibility.Visible : Visibility.Collapsed;
        ToggleIndex.Content = _indexOnly ? "编辑" : "索引";
        ToggleIndex.IsEnabled = _items.Count > 0;
        FilterBar.Visibility = _indexOnly ? Visibility.Visible : Visibility.Collapsed;
        UndoCrop.Visibility = _beforeCrop is not null && Active?.Id == _beforeCrop.Id && Recropping is null
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateResults();
        Undo.Visibility = _removed is null ? Visibility.Collapsed : Visibility.Visible;
        Instructions.Visibility = Active is null && !_indexOnly ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = $"原页笔记  {_items.Count}";
        NoteTools.Display(Active?.Id.ToString("N"), Active?.Markup);
        if (Active is null) return;
        Location.Text = Active.Locator + "   ·   " + Active.KindName;
        NoteLength.Text = $"{Comment.Text.Length:N0} 字符";
        Placeholder.Visibility = Comment.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var math = Comment.Text.IndexOfAny(['$', '\\']) >= 0 &&
            Core.Text.MathTextParser.ParseForDisplay(Comment.Text).Any(p => p.Kind != Core.Text.MathTextKind.Text);
        FormulaPreview.Visibility = math ? Visibility.Visible : Visibility.Collapsed;
        if (math) FormulaPreview.Text = Comment.Text;
    }

    private bool MatchNote(object item)
    {
        if (item is not PageAnnotation note || _filterKind is not null && note.Kind != _filterKind) return false;
        if (_keywords.Length == 0) return true;
        var value = $"{note.Locator} {note.KindName} {note.Label} {note.Comment} {note.Quote} {note.MarginTranslation} {note.Markup?.SearchText}";
        return _keywords.All(key => value.Contains(key, StringComparison.OrdinalIgnoreCase));
    }

    private void Filter_Changed(object sender, TextChangedEventArgs args)
    {
        if (_visibleNotes is null) return;
        _keywords = NoteFilter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _visibleNotes.Refresh();
        UpdateResults();
    }

    private void UpdateResults()
    {
        FilterHint.Visibility = NoteFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResetFilter.Visibility = NoteFilter.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        FindNote.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var filtered = HasFilter;
        Feishu.ToolTip = filtered ? "预览当前筛选结果后导出飞书版" : "导出本篇图文笔记为单个 DOCX 文件  Ctrl+Shift+E";
        ListHeading.Text = filtered ? $"筛选结果  {_visibleNotes.Count}" : "全部原页笔记";
        ExportFiltered.Visibility = filtered && _visibleNotes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExportFiltered.Content = $"预览并导出筛选的 {_visibleNotes.Count} 条笔记";
        Empty.Visibility = _visibleNotes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = _items.Count > 0 ? "没有匹配的笔记。可按类型、页码或原文查找。" : "笔记按页码排列。点击笔记能回到原页。";
    }

    private void Reset_Click(object sender, RoutedEventArgs args)
    {
        ResetScope();
        NoteFilter.Focus();
    }

    internal void ShowIndex()
    {
        EndCrop();
        _indexOnly = _items.Count > 0;
        Refresh();
        Scroll.ScrollToTop();
        if (FindNote.IsVisible) { NoteFilter.Focus(); NoteFilter.SelectAll(); }
    }

    private void Index_Click(object sender, RoutedEventArgs e)
    {
        if (!_indexOnly) { ShowIndex(); return; }
        ResetScope();
        if (Active is { } note) Open(note);
        else { _indexOnly = false; Refresh(); }
    }

    private void KindFilter_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        _filterKind = Enum.TryParse<AnnotationKind>(tag, out var kind) ? kind : null;
        _visibleNotes.Refresh();
        UpdateResults();
    }

    private void ResetScope()
    {
        _filterKind = null;
        ((System.Windows.Controls.RadioButton)FilterBar.Children[0]).IsChecked = true;
        NoteFilter.Clear();
        _visibleNotes.Refresh();
        UpdateResults();
    }

    private void Feishu_Click(object sender, RoutedEventArgs args) => FeishuRequested?.Invoke();
    private void ExportFiltered_Click(object sender, RoutedEventArgs args) => FilteredRequested?.Invoke();

    private void Recrop_Click(object sender, RoutedEventArgs args)
    {
        if (EndCrop() || Active is null) return;
        Recropping = Active.Id;
        CropHint.Visibility = Visibility.Visible;
        UndoCrop.Visibility = Visibility.Collapsed;
        Recrop.Content = "取消重裁";
        CropRequested?.Invoke(Active);
    }

    internal bool EndCrop()
    {
        if (Recropping is null) return false;
        Recropping = null;
        Recrop.Content = "重裁原图";
        CropHint.Visibility = Visibility.Collapsed;
        UndoCrop.Visibility = _beforeCrop?.Id == Active?.Id && Active is not null ? Visibility.Visible : Visibility.Collapsed;
        CropRequested?.Invoke(null);
        return true;
    }

    internal bool UpdateCrop(PageAnnotation area)
    {
        if (Active is not { } note || Recropping != note.Id || area.Page != note.Page) return false;
        _beforeCrop = note;
        ReplaceCrop(note, area);
        return true;
    }

    private void ReplaceCrop(PageAnnotation note, PageAnnotation region)
    {
        // 重裁及撤销只替换像素和坐标，绝不回退之后写入的标题或评论。
        _items.Remove(note);
        var revised = note with { Bounds = region.Bounds, Image = region.Image, TextLines = region.TextLines };
        Add(revised);
        Selected?.Invoke(revised);
    }

    private void UndoCrop_Click(object sender, RoutedEventArgs args)
    {
        if (_beforeCrop is not { } prior || Active is not { } note || note.Id != prior.Id) return;
        _beforeCrop = null;
        ReplaceCrop(note, prior);
    }

    private void SaveChanges()
    {
        if (_updating || Active is not { } current || Kind.SelectedIndex < 0) return;
        var index = _items.IndexOf(current);
        if (index < 0) return;
        Active = current with
        {
            Kind = (AnnotationKind)Kind.SelectedIndex, Label = Label.Text.Trim(), Comment = Comment.Text
        };
        _items[index] = Active;
        Refresh();
        Changed?.Invoke();
    }

    private void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && Active is not null && Label.Text == Active.KindName && Kind.SelectedIndex >= 0)
            Label.Text = PageAnnotation.Description((AnnotationKind)Kind.SelectedIndex);
        SaveChanges();
        if (!_updating) ActiveChanged?.Invoke();
    }

    private void Text_Changed(object sender, TextChangedEventArgs e) => SaveChanges();

    private void Entry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PageAnnotation item }) return;
        ResetScope();
        Open(item);
        Selected?.Invoke(item);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Active is null) return;
        EndCrop();
        _removed = Active;
        _items.Remove(Active);
        Active = null;
        Crop.Source = null;
        Refresh();
        Changed?.Invoke();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_removed is not { } prior) return;
        _removed = null;
        Add(prior);
        Selected?.Invoke(prior);
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Completed?.Invoke();
    private void Export_Click(object sender, RoutedEventArgs e) => ExportRequested?.Invoke();
}

public sealed class ActiveAnnotation : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        => values is [Guid id, Guid active] && id == active ? Visibility.Visible : Visibility.Collapsed;
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
        => throw new NotSupportedException();
}
