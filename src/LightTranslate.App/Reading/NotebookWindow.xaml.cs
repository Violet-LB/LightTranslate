using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using Clipboard = System.Windows.Clipboard;
using MessageBox = System.Windows.MessageBox;
using DataObject = System.Windows.DataObject;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using Point = System.Windows.Point;

namespace LightTranslate.App;

public partial class NotebookWindow : Window
{
    private readonly StudyLibrary _library;
    private readonly StudySession _session;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _typeset = new(DispatcherPriority.Background);
    private readonly List<NoteItem> _items = [];

    // 独立的行模型保持虚拟化列表、插入序号和就地编辑同步，不把显示层信息写入笔记。
    private sealed class OutlineLine(NoteItem item, int index, bool underHeading) : INotifyPropertyChanged
    {
        public NoteItem Entry { get; private set; } = item;
        public string Number => (index + 1).ToString("00");
        public string Summary => Entry.Summary;
        public bool Heading => Entry.Kind is NoteElement.Section or NoteElement.Subheading;
        public Thickness Indent => new(underHeading && Entry.Kind is not NoteElement.Section ? 10 : 1, 9, 4, 9);
        public string Symbol => Entry.Kind switch
        {
            NoteElement.Section => "§", NoteElement.Subheading => "·", NoteElement.Formula => "式",
            NoteElement.Table => "表", NoteElement.Comparison => "比", NoteElement.Excerpt => "引",
            NoteElement.Figure when Entry.Panels.Count > 0 => "组",
            NoteElement.Figure when Entry.Locator.Contains("表格") => "表",
            NoteElement.Figure when Entry.Locator.Contains("公式") => "式",
            NoteElement.Figure when Entry.Locator.Contains("字符") => "字",
            NoteElement.Figure => "图", _ => "文"
        };
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Replace(NoteItem value)
        {
            if (ReferenceEquals(Entry, value)) return;
            Entry = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
    private (NoteItem Item, int Index)? _undo;
    private bool _refreshing, _dirty, _busy, _closed;
    private int _revision;
    private long _firstChange;
    private Guid? _drag;
    private Point _press;
    private readonly string _dragFormat = "LightTranslate.Note." + Guid.NewGuid().ToString("N");
    internal LibraryItem? Entry => _session.Entry;
    internal event Action<NoteItem>? FollowSource;
    private IReadOnlyDictionary<Guid,Guid> _marks = new Dictionary<Guid,Guid>();
    internal ResearchNotebook Book => new(NameBox.Text.Trim(), _items.ToArray()) { FeishuExport = _marks };
    internal ResearchNotebook SelectedBook => Book.SelectRange(ExportRange.SelectedIndex, Outline.SelectedIndex);
    internal NoteItem? Current => Outline.SelectedIndex is var index && index >= 0 && index < _items.Count ? _items[index] : null;
    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    internal NotebookWindow(StudyLibrary library, ResearchNotebook book, LibraryItem? entry = null,
        Guid? select = null, bool create = false)
    {
        _library = library;
        _session = new StudySession(library, entry);
        InitializeComponent();
        NoteTools.Attach(Body);
        NoteTools.Message += text => Message.Text = text;
        NoteTools.NoteLabel.Visibility = Visibility.Collapsed;
        NoteTools.Sketch.Visibility = Visibility.Collapsed;
        NoteTools.Photo.MaxHeight = 290;
        NoteTools.Commit = markup =>
        {
            if (_refreshing || Current is not { } item) return false;
            Replace(item with { Markup = markup });
            return true;
        };
        PictureDetail.Attach(ImagePaper, Artwork, Body,
            () => Current?.Title ?? "研究笔记", () => Current?.Image, NoteTools);
        if (SystemParameters.WorkArea is { Width: > 0, Height: > 0 } area)
        {
            Width = Math.Clamp(area.Width - 28, MinWidth, Width);
            Height = Math.Clamp(area.Height - 34, MinHeight, Height);
        }
        Cells.SetBinding(MinWidthProperty, new System.Windows.Data.Binding("ViewportWidth") { Source = TableScroll });
        _timer.Tick += async (_, _) => { _timer.Stop(); if (_dirty && !_library.Paused) await SaveAsync(false); };
        _typeset.Interval = TimeSpan.FromMilliseconds(190);
        _typeset.Tick += (_, _) => { _typeset.Stop(); PreviewMath(); };
        _refreshing = true;
        _items.AddRange(book.Items);
        _marks = book.FeishuExport;
        NameBox.Text = book.Title;
        _refreshing = false;
        var resume = select is null ? entry?.Writing : null;
        Select(Math.Max(0, _items.FindIndex(n => n.Id == (select ?? resume?.Item))));
        if (resume != null && Current?.Id == resume.Item)
        {
            var start = Math.Clamp(resume.Offset,0,Body.Text.Length);
            Body.Select(start,Math.Clamp(resume.Length,0,Body.Text.Length-start));
        }
        WindowName.Text = book.Title;
        State.Text = _library.Paused ? "自动保存已暂停" : entry is null ? "本机加密" : "已从本机恢复";
        if (create) Changed();
        Loaded += async (_, _) =>
        {
            UpdateManuscript(true);
            if (entry is null && _items.Count == 0) { NameBox.Focus(); NameBox.SelectAll(); }
            if (resume != null && Current?.Id == resume.Item)
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_closed || _dirty || Current?.Id != resume.Item || !Body.IsVisible || Picker.IsVisible) return;
                    if (IsActive) Body.Focus();
                    var line = Body.GetLineIndexFromCharacterIndex(Body.SelectionStart);
                    if (line >= 0) Body.ScrollToLine(Math.Max(0,line-2));
                }, DispatcherPriority.ContextIdle);
            await ReloadAsync();
        };
        SizeChanged += (_, _) =>
        {
            ApplyColumns();
            if (IsLoaded && !Preview.IsVisible) GoToEditor();
        };
        MainScroll.PreviewMouseWheel += (_, _) => _scrollRevision++;
        PreviewKeyDown += KeyPressed;
    }

    private bool _focus;
    private bool _sources = true;
    private void Focus_Click(object sender, RoutedEventArgs args)
    {
        _focus = !_focus;
        ApplyColumns();
        Message.Text = _focus ? "专注书写 · 按 Esc 或 F11 返回" : "已恢复大纲和取材工具。";
    }
    private void ApplyColumns()
    {
        var split = ActualWidth >= 1070;
        var showOutline = !_focus && (split || !_sources);
        Rail.Width = new GridLength(showOutline ? ActualWidth < 1200 ? 184 : 211 : 0);
        OutlinePane.Visibility = Show(showOutline);
        ToggleSource.Visibility = Show(!_focus);
        Clips.Width = new GridLength(!_focus && _sources ? ActualWidth < 1110 ? 242 : 278 : 0);
        SourcePane.Visibility = Show(!_focus && _sources);
        ToggleSource.Content = _sources ? split ? "收起取材" : "看大纲" : "取材";
    }

    private void ToggleSource_Click(object sender, RoutedEventArgs args) { _sources = !_sources; ApplyColumns(); }

    internal void GoTo(Guid id)
    {
        var index = _items.FindIndex(item => item.Id == id);
        if (index >= 0) Select(index);
    }

    private void Select(int index)
    {
        NameBox.SelectionLength = 0;
        _refreshing = true;
        Outline.ItemsSource = null;
        var nested = false;
        Outline.ItemsSource = _items.Select((entry, ordinal) =>
        {
            var line = new OutlineLine(entry, ordinal, nested);
            if (line.Heading) nested = true;
            return line;
        }).ToArray();
        Outline.SelectedIndex = _items.Count == 0 ? -1 : Math.Clamp(index, 0, _items.Count - 1);
        _refreshing = false;
        if (Outline.SelectedItem is { } selected) Outline.ScrollIntoView(selected);
        ItemCount.Text = $"{_items.Count} 项";
        Display();
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && IsLoaded) Display();
    }

    private void Display()
    {
        if (Preview.IsVisible) SetPreview(false);
        var item = Current;
        NoteTools.Display(item?.Id.ToString("N"), item?.Markup);
        Welcome.Visibility = Show(item is null);
        EditPane.Visibility = Show(item is not null);
        Up.IsEnabled = Outline.SelectedIndex > 0;
        Down.IsEnabled = item is not null && Outline.SelectedIndex < _items.Count - 1;
        Remove.IsEnabled = item is not null;
        Undo.Visibility = Show(_undo.HasValue);
        if (item is null) { UpdateManuscript(false); return; }
        _refreshing = true;
        try
        {
            ItemTitle.Text = item.Title;
            HeadingHint.Visibility = Show(item.Title.Length == 0);
            Body.Text = item.Body;
            ShowInk(item.Ink);
            Kind.Text = $"{Outline.SelectedIndex + 1:00}   /   {item.KindLabel}";
            Source.Text = item.Citation;
            Source.Visibility = Show(item.Citation.Length > 0);
            Follow.Visibility = Show(item.Paper != Guid.Empty);
            GroupButton.Visibility = Show(item.Panels.Count > 0 || (item.Image is not null && Outline.SelectedIndex > 0 && _items[Outline.SelectedIndex - 1].IsVisual));
            GroupButton.Content = item.Panels.Count > 0 ? "拆分图组" : "与上图合并";
            GroupView.Children.Clear();
            foreach (var panel in item.Panels)
            {
                var jump = new System.Windows.Controls.Button { Content = panel.Summary + "    " + panel.Citation,
                    HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                    Margin = new Thickness(0,6,0,4), Style = (Style)FindResource("Soft"), ToolTip = "查看原始出处",
                    IsEnabled = panel.Paper != Guid.Empty };
                jump.Click += (_, _) => JumpToSource(panel);
                GroupView.Children.Add(jump);
                foreach (var part in NotebookExport.ResearchContents(new("", [panel with { Title = "" }])).Skip(1)
                    .Where(p => p.Style != NotebookExport.Format.Detail))
                    GroupView.Children.Add(new NotebookPreview { Part = part, Margin = new Thickness(0,4,0,5) });
            }
            Artwork.Source = null;
            ImagePaper.Visibility = Show(item.Image is not null);
            if (item.Image is { } png)
            {
                Artwork.Source = NoteThumbnail.Read(png, 1280, 796);
            }
            Quote.Text = item.Quote;
            Translated.Text = item.Translation;
            Quote.Visibility = Show(item.Quote.Length != 0);
            Translated.Visibility = Show(item.Translation.Length != 0);
            Cited.Visibility = Show(item.Quote.Length + item.Translation.Length > 0);
            ContextText.Text = item.Context;
            ContextPanel.Header = item.Kind == NoteElement.Excerpt ? "关联的对读证据" : "正文依据";
            ContextPanel.IsExpanded = false;
            ContextPanel.Visibility = Show(item.Context.Length > 0);
            TablePanel.Visibility = Show(item.Table.Length > 0);
            CellSources.Visibility = Show(item.Citations.Count > 0);
            LinkedCells.ItemsSource = item.Citations;
            if (item.Table.Length > 0) MakeTable(item.Table);
            var formula = item.Kind == NoteElement.Formula;
            BodyLabel.Text = formula ? "LaTeX 公式" : item.Source.Length > 0 ? "我的笔记" : "正文";
            BodyHint.Visibility = Show(item.Body.Length == 0);
            WritingPrompt.Visibility = Show(!formula);
            PreviewMath();
            Body.MinHeight = item.Body.Length == 0 && item.Kind == NoteElement.Text ? 110 : 46;
            ItemTitle.FontSize = item.Kind == NoteElement.Section ? 22 : 18;
            BodyHint.Text = formula ? @"例如 \frac{TP}{TP+FN}" : "写下你的想法，行首按 / 引用图表或原句…";
            UpdateManuscript(!_jumping);
        }
        finally { _refreshing = false; }
    }

    private void PreviewMath()
    {
        var text = Body.Text;
        var formula = Current?.Kind == NoteElement.Formula && text.Trim().Length > 0;
        if (formula && !text.TrimStart().StartsWith('$') && !text.TrimStart().StartsWith(@"\[", StringComparison.Ordinal))
            text = "$$" + text + "$$";
        Formula.Visibility = Show(formula || text.Contains('$') || text.Contains(@"\[") || text.Contains(@"\("));
        Rendered.Text = Formula.Visibility == Visibility.Visible ? text : "";
    }

    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (_refreshing || WindowName is null || State is null) return;
        WindowName.Text = NameBox.Text;
        Changed();
    }
    private void ContentChanged(object sender, TextChangedEventArgs e)
    {
        if (_refreshing || Current is not { } item) return;
        HeadingHint.Visibility = Show(ItemTitle.Text.Length == 0);
        BodyHint.Visibility = Show(Body.Text.Length == 0);
        _typeset.Stop();
        _typeset.Start();
        Replace(item with { Title = ItemTitle.Text, Body = Body.Text });
    }

    private void Replace(NoteItem value)
    {
        var index = Outline.SelectedIndex;
        if (index < 0) return;
        value = value with { EditStamp = Guid.NewGuid() };
        _items[index] = value;
        if (Outline.SelectedItem is OutlineLine line) line.Replace(value);
        Changed();
    }

    internal void Insert(IEnumerable<NoteItem> list, int? at = null)
    {
        var additions = list.Select(item => item with { Id = Guid.NewGuid() }).ToArray();
        if (additions.Length == 0) return;
        var index = at is int place ? Math.Clamp(place,0,_items.Count) : Outline.SelectedIndex >= 0 ? Outline.SelectedIndex + 1 : _items.Count;
        _items.InsertRange(index, additions);
        Select(index + additions.Length - 1);
        Changed();
        if (additions.Last().Kind is NoteElement.Section or NoteElement.Subheading) ItemTitle.Focus();
        else Body.Focus();
        if (!EditPane.IsVisible) FocusEditor();
    }

    private void Insert_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<NoteElement>(tag, out var kind))
            Insert([new NoteItem { Kind = kind, Table = kind == NoteElement.Table ? "方法\t指标\t结果\n\t\t\n\t\t" : "" }]);
    }

    private void Template_Click(object sender, RoutedEventArgs args)
    {
        var text = Body.Text.Length > 0 ? "\n\n" : "";
        Body.AppendText(text + "关键发现\n\n证据与实验条件\n\n局限与疑问\n\n对我的研究的启发\n");
        Body.Focus();
        Body.CaretIndex = Body.Text.LastIndexOf("关键发现", StringComparison.Ordinal) + 5;
    }

    internal void Move(int from, int to)
    {
        if (from < 0 || to < 0 || from == to || from >= _items.Count || to >= _items.Count) return;
        var book = Book.Move(from, to);
        _items.Clear();
        _items.AddRange(book.Items);
        Select(to);
        Changed();
    }

    private void Move_Click(object sender, RoutedEventArgs e) =>
        Move(Outline.SelectedIndex, Outline.SelectedIndex + (((FrameworkElement)sender).Tag?.ToString() == "-1" ? -1 : 1));

    private void BeginDrag(object sender, MouseButtonEventArgs args)
    {
        _press = args.GetPosition(Outline);
        _drag = RowAt(args.OriginalSource)?.Id;
    }
    private NoteItem? RowAt(object source) => source is DependencyObject target &&
        ItemsControl.ContainerFromElement(Outline, target) is ListBoxItem { Content: OutlineLine line } ? line.Entry : null;

    private void TryDrag(object sender, System.Windows.Input.MouseEventArgs args)
    {
        if (_drag is not { } id || args.LeftButton != MouseButtonState.Pressed ||
            (args.GetPosition(Outline) - _press).Length < SystemParameters.MinimumVerticalDragDistance + 2) return;
        _drag = null;
        DragDrop.DoDragDrop(Outline, new DataObject(_dragFormat, id.ToString()), DragDropEffects.Move);
    }

    private void DragOverItem(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(_dragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropItem(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(_dragFormat) || !Guid.TryParse(e.Data.GetData(_dragFormat) as string, out var id)) return;
        var target = RowAt(e.OriginalSource);
        Move(_items.FindIndex(x => x.Id == id), target is null ? _items.Count - 1 : _items.FindIndex(x => x.Id == target.Id));
        e.Handled = true;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } item) return;
        var index = Outline.SelectedIndex;
        _undo = (item, index);
        _items.RemoveAt(index);
        Select(index);
        Changed();
    }
    private void Undo_Click(object sender, RoutedEventArgs args)
    {
        if (_undo is not { } saved) return;
        _undo = null;
        var index = Math.Min(saved.Index, _items.Count);
        _items.Insert(index, saved.Item);
        Select(index);
        Changed();
    }

    private void MakeTable(string source)
    {
        Cells.Children.Clear();
        Cells.RowDefinitions.Clear();
        Cells.ColumnDefinitions.Clear();
        var table = NotebookExport.TableCells(source);
        for (var col = 0; col < table[0].Length; col++)
            Cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 138 });
        for (var r = 0; r < table.Length; r++)
        {
            Cells.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < table[r].Length; c++)
            {
                var row = r;
                var column = c;
                var field = new TextBox
                {
                    Text = table[row][column], Style = (Style)FindResource("Field"), MaxLength = 8000,
                    TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = 152, FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = new Thickness(1)
                };
                System.Windows.Automation.AutomationProperties.SetName(field, $"行 {r + 1} 列 {c + 1}");
                if (Current is { } comparison && comparison.Citations.Count > 0)
                {
                    var codes = comparison.Citations.Where(c => c.Row == row && c.Column == column).Select(c => c.Mark).ToArray();
                    if (codes.Length > 0)
                    {
                        field.ToolTip = $"查看下方证据 {string.Join(" ", codes)}";
                        field.SetResourceReference(BorderBrushProperty, "ReaderAccent");
                    }
                }
                if (r == 0) field.SetResourceReference(BackgroundProperty, "ReaderMint");
                field.TextChanged += (_, _) =>
                {
                    if (Current is not { } item || _refreshing) return;
                    table[row][column] = field.Text.ReplaceLineEndings(" ").Replace('\t', ' ');
                    Replace(item with { Table = string.Join("\n", table.Select(cells => string.Join("\t", cells))) });
                };
                Grid.SetRow(field, r);
                Grid.SetColumn(field, c);
                Cells.Children.Add(field);
            }
        }
    }
    private void ExpandGrid(object sender, RoutedEventArgs e)
    {
        if (Current is not { } item) return;
        var cells = NotebookExport.TableCells(item.Table);
        var row = ((FrameworkElement)sender).Tag?.ToString() == "Row";
        if (!row && cells[0].Length >= 16 || cells.Length * cells[0].Length > 800)
        { Message.Text = "表格较大，请另建一张表。"; return; }
        var text = row ? item.Table.TrimEnd('\n') + "\n" + new string('\t', Math.Max(1, cells[0].Length - 1)) :
            string.Join("\n", cells.Select(r => string.Join("\t", r) + "\t"));
        Replace(item with { Table = text });
        MakeTable(text);
    }
    private void PasteGrid(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text) || !text.Contains('\t') || text.Length > 64000)
            { Message.Text = "请先从电子表格复制需要的单元格。"; return; }
            var matrix = NotebookExport.TableCells(text);
            if (matrix.Length * matrix[0].Length > 800)
            { Message.Text = "一次最多插入 800 个单元格，请分批复制。"; return; }
            Insert([new NoteItem { Kind = NoteElement.Table, Table = text }]);
        }
        catch (Exception error) when (error is InvalidDataException or System.Runtime.InteropServices.ExternalException)
        { Message.Text = "未能读取表格，请检查数据及列数。"; }
    }

    private void SetPreview(bool on)
    {
        MainScroll.Visibility = Show(!on);
        Welcome.Visibility = Show(!on && Current is null);
        Preview.Visibility = Show(on);
        InsertBar.Visibility = NameBox.Visibility = Show(!on);
        PreviewButton.Content = on ? "编辑" : "预览";
        if (!on) { Preview.ItemsSource = null; GoToEditor(); return; }
        try
        {
            var chosen = SelectedBook;
            Message.Text = chosen.Items.Any(i => i.HasContent) ? $"本次导出 {chosen.Items.Count(i => i.HasContent)} 项。图片与题注跟随原条目。" :
                "此范围没有需要导出的内容。";
            Preview.ItemsSource = NotebookExport.ResearchContents(chosen).ToArray();
        }
        catch (InvalidDataException error) { Message.Text = error.Message; SetPreview(false); }
    }
    private void Settings_Click(object sender, RoutedEventArgs args)
    {
        var open = ExportOptions.Visibility != Visibility.Visible;
        ExportOptions.Visibility = Show(open);
        if (open) ExportRange.Focus();
        else ExportSettings.Focus();
    }

    private void RangeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!IsLoaded || Preview is null) return;
        var scope = ExportRange.SelectedIndex switch { 1 => "本节", 2 => "当前条目", 3 => "新增改动", _ => "" };
        var format = ExportType.SelectedIndex switch { 1 => "Word", 2 => "PDF", 3 => "Markdown", _ => "飞书版" };
        ExportLabel.Text = scope.Length == 0 ? "导出" + format : $"{scope} · {format}";
        Export.ToolTip = $"导出{(scope.Length == 0 ? "整篇" : scope)}到本机 · {format}   Ctrl+E";
        if (Preview.IsVisible) SetPreview(true);
        else Message.Text = ExportRange.SelectedIndex == 3
            ? "仅导出上次生成飞书版后新增或编辑的条目，不记录删除和排序。"
            : $"本次选中 {SelectedBook.Items.Count(i => i.HasContent)} 项。点预览检查导出内容。";
    }
    private void Preview_Click(object sender, RoutedEventArgs args) => SetPreview(!Preview.IsVisible);

    private NoteItem[] _saved = [], _text = [];
    private int _sourceVersion;
    private async Task ReloadAsync()
    {
        try
        {
            var current = (Papers.SelectedItem as LibraryItem)?.Id;
            var list = await Task.Run(() => _library.List().Where(x => !x.IsNotebook && !x.Archived).ToArray());
            if (_closed) return;
            Papers.ItemsSource = list;
            Papers.SelectedItem = list.FirstOrDefault(x => x.Id == current) ?? list.FirstOrDefault(x => !x.IsCopy) ?? list.FirstOrDefault();
            if (list.Length == 0) NoClips.Text = "先打开一篇论文，在原页做笔记或摘录段落，再点刷新。";
            Filter();
        }
        catch (Exception ex) when (StudyLibrary.StorageError(ex)) { Message.Text = "未能读取文献库。"; }
    }
    private async void Reload_Click(object sender, RoutedEventArgs args) => await ReloadAsync();
    private async void SourceChanged(object sender, SelectionChangedEventArgs args)
    {
        var version = ++_sourceVersion;
        _text = _saved = [];
        Filter();
        if (Papers.SelectedItem is not LibraryItem paper) return;
        NoClips.Text = "正在加载文献…";
        try
        {
            var result = await Task.Run(() =>
            {
                var doc = _library.Load(paper.Id).Paper!;
                var text = ReadingGuide.VisibleBlocks(doc.Layout).Select((b, n) => (block: b, index: n))
                    .Where(row => row.block.Text.Length > 0)
                    .Select(row => NotebookMaterial.FromText(doc, paper.Id, row.block, row.index)).ToArray();
                return (Items: NotebookMaterial.Collect(doc, paper.Id), Text: text);
            });
            if (_closed || version != _sourceVersion) return;
            (_saved, _text) = result;
            if (_saved.Length == 0) AllText.IsChecked = true;
            Filter();
        }
        catch (Exception e) when (StudyLibrary.StorageError(e))
        { NoClips.Text = "此版本暂时无法打开，请在文献库查看历史版本。"; }
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) => Filter();
    private void Filter_Click(object sender, RoutedEventArgs args) => Filter();
    private void Filter()
    {
        if (NoClips is null) return;
        var query = Search.Text.Trim();
        var list = (AllText.IsChecked == true ? _text : _saved).Where(x => query.Length == 0 ||
            $"{x.Title} {x.Quote} {x.Translation} {x.Body} {x.Locator}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Material.ItemsSource = list;
        NoClips.Visibility = Show(list.Length == 0);
        if (Papers.Items.Count > 0) NoClips.Text = query.Length > 0 ? "未找到匹配内容。" : "暂无摘录，可切换到全文段落。";
        SearchHint.Visibility = Show(Search.Text.Length == 0);
        SelectionInfo();
    }
    private void SelectionInfo()
    {
        var count = Material.SelectedItems.Count;
        Collect.Content = count == 0 ? "插入所选素材" : $"插入所选的 {count} 项";
        Collect.IsEnabled = count > 0;
        Combine.Visibility = Show(count >= 2 && Material.SelectedItems.Cast<NoteItem>().All(x => x.Image is not null));
    }
    private void MaterialSelected(object sender, SelectionChangedEventArgs args) { if (Collect is not null) SelectionInfo(); }
    private void Group_Click(object sender, RoutedEventArgs args)
    {
        if (Current is not { } current) return;
        var i = Outline.SelectedIndex;
        var split = current.Panels.Count > 0;
        var result = split ? Book.Split(i) : Book.Merge(i);
        _items.Clear();
        _items.AddRange(result.Items);
        Select(split ? i : i-1);
        Message.Text = split ? "已保留图组的标题和总评，每张图片可以独立编辑。" : "已合并。每张原图的来源、标题和备注均保留。";
        Changed();
    }

    private void Combine_Click(object sender, RoutedEventArgs args)
    {
        var parts = Material.SelectedItems.Cast<NoteItem>()
            .Select(x => (WithEvidence.IsChecked == true ? x : x with { Context = "" }) with { Id = Guid.NewGuid() }).ToArray();
        if (parts.Length < 2 || parts.Any(p => p.Image is null)) return;
        OfferMaterials([NoteItem.Group(parts)]);
        Material.UnselectAll();
    }

    private void Collect_Click(object sender, RoutedEventArgs args)
    {
        var fromSource = Material.SelectedItems.Cast<NoteItem>()
            .Select(x => WithEvidence.IsChecked == true ? x : x with { Context = "" }).ToArray();
        OfferMaterials(fromSource);
        Material.UnselectAll();
    }
    private (Guid? Id,int Offset,int Length)? _writingPosition;
    private async void JumpToSource(NoteItem source)
    {
        if (_closed || _busy) return;
        var home = Current?.Id;
        _writingPosition = (Current?.Id, Body.SelectionStart, Body.SelectionLength);
        if (_dirty && !_library.Paused && !await SaveAsync(false))
        {
            Message.Text = "当前批注尚未保存，暂未切换。请按 Ctrl+S 重试或导出副本。";
            return;
        }
        if (!_closed && home == Current?.Id) FollowSource?.Invoke(source);
    }

    internal void ResumeWriting()
    {
        var position = _writingPosition;
        _writingPosition = null;
        if (position is not { } place || Current?.Id != place.Id || Preview.IsVisible) return;
        Body.Focus();
        var start = Math.Clamp(place.Offset,0,Body.Text.Length);
        Body.Select(start,Math.Clamp(place.Length,0,Body.Text.Length-start));
        Body.BringIntoView();
    }

    private void CellSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CellCitation citation }) JumpToSource(citation.Material);
    }

    private void Follow_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } item && item.Paper != Guid.Empty) JumpToSource(item);
    }

    private void Changed()
    {
        if (!_dirty) _firstChange = Environment.TickCount64;
        _dirty = true;
        _revision++;
        State.Text = _library.Paused ? "请按 Ctrl+S 保存" : "待保存";
        if (_library.Paused) return;
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(6000 - (Environment.TickCount64 - _firstChange), 150, 1000));
        _timer.Start();
    }

    private WritingPlace? WritingCursor() => Current is { } item
        ? new(item.Id,Outline.SelectedIndex+1,Body.SelectionStart,Body.SelectionLength,NoteSources.Kind(item))
        : null;

    private StudyData CaptureBook() => new(null,Book) { Writing = WritingCursor() };

    internal async Task<bool> SaveAsync(bool checkpoint)
    {
        while (!NoteTools.Import.IsCompleted) await NoteTools.Import;
        if (_closed) return false;
        if (_busy) return false;
        _timer.Stop();
        if (_items.Count == 0 && !_dirty && Entry is null) return true;
        var revision = _revision;
        try
        {
            State.Text = "加密保存中";
            await _session.Commit(CaptureBook(), checkpoint);
            if (revision == _revision) { State.Text = "已在本机加密保存"; _dirty = false; }
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { State.Text = "保存失败，请另行导出"; return false; }
    }

    private async void Checkpoint_Click(object sender, RoutedEventArgs args) => await SaveAsync(true);

    private async void Export_Click(object sender, RoutedEventArgs args)
    {
        while (!NoteTools.Import.IsCompleted) await NoteTools.Import;
        if (_closed) return;
        if (_busy) return;
        var chosen = SelectedBook;
        if (!chosen.Items.Any(i => i.HasContent)) { Message.Text = "此范围没有需要导出的内容。"; return; }
        var kind = ExportType.SelectedIndex;
        var ext = kind switch { 2 => ".pdf", 3 => ".md", _ => ".docx" };
        var title = string.Concat(Book.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        if (title.Length == 0) title = "研究笔记";
        title += ExportRange.SelectedIndex switch { 1 => " 本节", 2 => " 当前条目", 3 => " 新增改动", _ => "" };
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            FileName = title + (kind == 0 ? "（飞书版）" : "") + ext, DefaultExt = ext,
            Filter = $"本机笔记 (*{ext})|*{ext}", AddToRecent = false, OverwritePrompt = true,
            Title = $"保存 {chosen.Items.Count(i => i.HasContent)} 项笔记 · 明文文件，仅保存在本机"
        };
        if (picker.ShowDialog(this) != true) return;
        if (!Path.GetExtension(picker.FileName).Equals(ext, StringComparison.OrdinalIgnoreCase))
        { Message.Text = $"文件名需以 {ext} 结尾。"; return; }
        await ExportBookAsync(picker.FileName, chosen, kind == 0);
    }

    internal async Task ExportBookAsync(string path, ResearchNotebook chosen, bool feishu)
    {
        if (_busy) return;
        _busy = true;
        Export.IsEnabled = false;
        Message.Text = "正在排版…";
        try
        {
            var target = Path.GetFullPath(path);
            if (await Task.Run(() => _library.List().Any(item =>
                string.Equals(item.Location, target, StringComparison.OrdinalIgnoreCase))))
            {
                Message.Text = "这个文件是文献库中的原文，请另选保存位置。";
                return;
            }
            var hint = await NotebookExport.WriteResearchAsync(path, chosen, feishu, default,
                piece => NotebookFormula.Render(piece, Dispatcher, default));
            if (feishu)
            {
                _marks = Book.MarkExported(chosen).FeishuExport;
                Changed();
                ExportRange.SelectedIndex = 0;
            }
            Message.Text = (feishu ? "已保存。飞书选择「导入为在线文档 → Microsoft Word」。" : "已导出 ") + hint + "　" + path;
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        { Message.Text = failure is InvalidDataException ? failure.Message : "导出未完成。请检查目标目录和文件占用。"; }
        finally { _busy = false; Export.IsEnabled = true; if (_dirty && !_library.Paused) await SaveAsync(true); }
    }

    private void ShowInk(HandwrittenPage? ink)
    {
        InkPreview.Visibility = Show(ink != null);
        InkThumbnail.Source = ink == null ? null : NoteThumbnail.Read(ink.Preview, 1250, 650);
        Handwrite.Content = ink == null ? "手写" : "继续手写";
    }

    private void Ink_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        if (Current is not { } item || _busy) return;
        if (!DrawingPad.Begin(item.Summary, item.Ink, ink =>
        {
            if (Current is not { } target || target.Id != item.Id) throw new InvalidOperationException();
            Replace(target with { Ink = ink });
            ShowInk(ink);
        })) Message.Text = "笔迹暂时无法编辑，已有图片仍保留在笔记里。";
    }

    private void KeyPressed(object sender, KeyEventArgs args)
    {
        if (DrawingPad.IsOpen) { DrawingPad.HandleKey(args); return; }
        if (PictureDetail.IsOpen && !(args.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control))
        { PictureDetail.HandleKey(args); return; }
        if (args.Key == Key.F1) { args.Handled = true; ReadingGuideWindow.Open(this,1); return; }
        if (PickerKey(args)) return;
        if (args.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            _focus = false; _sources = true; ApplyColumns(); Search.Focus(); Search.SelectAll();
            args.Handled = true; return;
        }
        if (args.Key == Key.Escape && ExportOptions.IsVisible && !ExportRange.IsDropDownOpen && !ExportType.IsDropDownOpen)
        { args.Handled = true; Settings_Click(this, args); return; }
        if (args.Key == Key.F11 || (args.Key == Key.Escape && _focus)) { args.Handled = true; Focus_Click(this, args); return; }
        if (args.Key == Key.Escape && Preview.IsVisible) { args.Handled = true; SetPreview(false); return; }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (args.Key)
        {
            case Key.Enter: Insert([new NoteItem { Kind = NoteElement.Text }]); break;
            case Key.S: Checkpoint_Click(this, args); break;
            case Key.E: Export_Click(this, args); break;
            default: return;
        }
        args.Handled = true;
    }

    internal bool ConfirmClose()
    {
        if (!NoteTools.Import.IsCompleted) { Message.Text = "图片正在插入，完成后即可关闭。"; return false; }
        if (!DrawingPad.Finish()) return false;
        if (_busy) { Message.Text = "导出完成后即可关闭。"; return false; }
        try
        {
            if (_dirty && !_library.Paused)
            {
                _session.Commit(CaptureBook(), true).GetAwaiter().GetResult();
                _dirty = false;
            }
            else
            {
                _session.Drain();
                // 移动光标不占用版本槽。其他窗口已更新的笔记保持不动。
                if (!_dirty && !_library.Paused && Entry is { } saved && WritingCursor() is { } cursor && saved.Writing != cursor)
                    _library.Update(saved.Id, latest => latest.Stamp != saved.Stamp ? latest :
                        latest with { Writing = cursor, Accessed = DateTimeOffset.UtcNow });
            }
            if (!_dirty) return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { State.Text = "保存失败"; }
        return MessageBox.Show(this, "有未保存的笔记。仍要放弃本次未保存的修改并关闭吗？", "研究笔记",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    internal void CloseForExit() { _closed = true; Close(); }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closed && !ConfirmClose()) { e.Cancel = true; return; }
        PictureDetail.Close(false);
        _timer.Stop();
        _typeset.Stop();
        _hosts.Clear();
        _closed = true;
        base.OnClosing(e);
    }
}
