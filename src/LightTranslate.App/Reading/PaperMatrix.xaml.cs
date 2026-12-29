using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace LightTranslate.App;

public partial class PaperMatrix : Window
{
    private readonly StudyLibrary _library;
    private readonly LibraryItem[] _papers;
    private readonly List<Guid> _ids = [];
    private readonly Dictionary<Guid,PaperRecord> _records;
    private readonly HashSet<Guid> _dirty = [];
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    private readonly NoteItem? _evidence;
    internal NoteItem[] Output { get; private set; } = [];
    internal Guid? RequestedPaper { get; private set; }

    internal PaperMatrix(StudyLibrary library, LibraryItem[] papers, NoteItem? evidence)
    {
        _library = library;
        _papers = papers;
        _records = papers.ToDictionary(p => p.Id, p => p.Review ?? PaperRecord.Empty(p.Title));
        _evidence = evidence;
        InitializeComponent();
        PreviewKeyDown += Matrix_KeyDown;
        if (SystemParameters.WorkArea is { Width: > 0, Height: > 0 } area)
        {
            Width = Math.Clamp(area.Width - 32, MinWidth, Width);
            Height = Math.Clamp(area.Height - 36, MinHeight, Height);
        }
        _save.Tick += (_, _) => { _save.Stop(); if (!_library.Paused) Persist(); };
        if (evidence is not null && _records.ContainsKey(evidence.Paper)) _ids.Add(evidence.Paper);
        foreach (var item in papers.Where(p => !_ids.Contains(p.Id)).Take(2 - _ids.Count)) _ids.Add(item.Id);
        ListPapers();
        LayoutGrid();
        if (evidence is not null) Tip.Text = "点「填入选段」追加内容并保留出处，点「+ 证据」可只关联，不改结论。";
    }

    private void Find_Changed(object sender, TextChangedEventArgs args) { if (Choices is not null) ListPapers(); }

    private void ListPapers()
    {
        Choices.Children.Clear();
        var query = Find.Text.Trim();
        Placeholder.Visibility = Find.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var paper in _papers.Where(p => (p.Title + " " + p.Topic).Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            var box = new CheckBox
            {
                Content = new TextBlock { Text = paper.Title, MaxWidth = 148, TextWrapping = TextWrapping.Wrap,
                    LineHeight = 20, MaxHeight = 60, TextTrimming = TextTrimming.CharacterEllipsis },
                Margin = new Thickness(2, 8, 0, 9), ToolTip = paper.Title, IsChecked = _ids.Contains(paper.Id)
            };
            box.Click += (_, _) =>
            {
                if (box.IsChecked != true) _ids.Remove(paper.Id);
                else if (_ids.Count < 4) _ids.Add(paper.Id);
                else { box.IsChecked = false; Tip.Text = "已选 4 篇，请先取消其中一篇。"; return; }
                LayoutGrid();
            };
            Choices.Children.Add(box);
        }
    }
    private void LayoutGrid()
    {
        Sheet.Children.Clear();
        Sheet.ColumnDefinitions.Clear();
        Sheet.RowDefinitions.Clear();
        NoSelection.Visibility = _ids.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Send.IsEnabled = _ids.Count > 0;
        if (_ids.Count == 0) return;
        void Add(UIElement view, int col, int row)
        {
            Grid.SetRow(view, row);
            Grid.SetColumn(view, col);
            Sheet.Children.Add(view);
        }
        for (var n = 0; n <= PaperRecord.Fields.Length; n++)
            Sheet.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
        for (var i = 0; i < PaperRecord.Fields.Length; i++)
            Add(new TextBlock { Text = PaperRecord.Fields[i], Style = (Style)FindResource("Section"),
                FontSize = 13, Margin = new Thickness(4,14,0,0) }, 0, i + 1);
        for (var col = 0; col < _ids.Count; col++)
        {
            var id = _ids[col];
            var info = _records[id];
            Sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1,GridUnitType.Star), MinWidth = 240 });
            var header = new Button { Content = new TextBlock { Text = (char)('A' + col) + "　" + info.Title, TextWrapping = TextWrapping.Wrap,
                LineHeight = 21, MaxHeight = 63, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold },
                Style = (Style)FindResource("Soft"), Margin = new Thickness(4), ToolTip = info.Title + " · 返回论文" };
            header.Click += (_, _) => { if (Persist()) { RequestedPaper = id; Close(); } };
            Add(header,col+1,0);
            for (var row = 0; row < PaperRecord.Fields.Length; row++)
            {
                var field = row;
                var cell = new DockPanel { Margin = new Thickness(4) };
                var box = new TextBox { Text = info.Values[row], Style = (Style)FindResource("Multiline"),
                    MinHeight = 73, MaxHeight = 178, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, MaxLength = 24000 };
                TextBlock.SetLineHeight(box, 22);
                System.Windows.Automation.AutomationProperties.SetName(box, info.Title + " " + PaperRecord.Fields[field]);
                ConfigureCell(id, col, field, cell, box);
                box.TextChanged += (_, _) =>
                {
                    _records[id] = _records[id].SetValue(field, box.Text);
                    Modified(id);
                };
                cell.Children.Add(box);
                Add(cell,col+1,row+1);
            }
        }
    }

    private bool Persist()
    {
        _save.Stop();
        try
        {
            foreach (var id in _dirty.ToArray())
            {
                _records[id] = _library.SaveReview(id, _records[id]);
                _dirty.Remove(id);
            }
            Tip.Text = "已保存到各篇论文的本机记录。";
            return true;
        }
        catch (Exception ex) when (StudyLibrary.StorageError(ex)) { Tip.Text = ex is System.IO.InvalidDataException ? ex.Message : "保存失败，请检查文献库目录。"; return false; }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Persist();

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        if (!Persist() || _ids.Count < 1) return;
        NoteItem table;
        try { table = PaperRecord.TableFor(_ids.Select(id => _library.ResolveReview(id, _records[id]))); }
        catch (Exception ex) when (StudyLibrary.StorageError(ex))
        { Tip.Text = "无法读取证据快照，已停止生成。请核查本机记录。"; return; }
        Output = table.Citations.Count > 0 ? [table] : [table, .._ids.Select(id => new NoteItem { Kind = NoteElement.Excerpt, Paper = id, Source = _records[id].Title, Locator = "文献对比记录" })];
        if (_evidence is { } evidence && _ids.Contains(evidence.Paper) &&
            !table.Citations.Any(c => NoteSources.Match(c.Material, evidence) == SourceMatch.Same))
            Output = [.. Output, evidence];
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_dirty.Count > 0 && (_library.Paused || !Persist()) &&
            System.Windows.MessageBox.Show(this, "当前记录未保存，仍要关闭吗？", "文献对比", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) { e.Cancel = true; return; }
        _save.Stop();
        base.OnClosing(e);
    }
}
