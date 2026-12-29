using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Infrastructure.Reading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class LibraryPanel : UserControl
{
    internal StudyLibrary? Library { get; set; }
    internal event Action<LibraryMatch, Revision?>? Requested;
    internal event Action<string>? Command;
    internal event Action? PrivacyChanged;
    private LibraryItem[] _all = [];
    private CancellationTokenSource? _query;
    private LibraryItem? _selected;
    private bool _sync;
    internal bool Notebooks { get; private set; }
    public LibraryPanel()
    {
        InitializeComponent();
        SizeChanged+=(_,_)=>FitTopics();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            _query?.Cancel();
            Library?.ClearSearchText();
        };
    }

    internal async Task RefreshAsync(bool notebooks, bool reset = false,string? requestedTopic=null)
    {
        if (Library is null) return;
        Notebooks = notebooks;
        Batch.Visibility = notebooks ? Visibility.Collapsed : Visibility.Visible;
        Batch.IsEnabled = !Library.Paused;
        Title.Text = notebooks ? "研究笔记" : "文献库";
        Create.Content = notebooks ? "新建笔记" : "打开文献";
        WithNotes.Visibility = notebooks ? Visibility.Collapsed : Visibility.Visible;
        Compare.Content = notebooks ? "从模板新建" : "文献对比";
        Hint.Text = notebooks ? "检索标题、笔记、出处和表格" : "检索题名、全文、译文和笔记";
        Private.Content = Library.Paused ? "已暂停自动保存" : "本机加密保存中";
        var revision=++_refreshRevision;
        _query?.Cancel();
        _sync = true;
        if (reset) { All.IsChecked = true; Query.Clear(); NewTopic.Clear(); }
        var old = requestedTopic ?? (reset ? null : CurrentTopic);
        try
        {
            var list = await Task.Run(()=>notebooks ? Library.List() : Library.Catalog());
            if (revision!=_refreshRevision) return;
            _all = list.Where(i => i.IsNotebook == notebooks).ToArray();
            try { _named=await Task.Run(()=>Library.TopicNames(notebooks)); }
            catch (Exception error) when (StudyLibrary.StorageError(error)) { _named=[]; }
            if (revision!=_refreshRevision) return;
            BuildTopics(old);
            HideDetails();
        }
        catch (Exception e) when (StudyLibrary.StorageError(e)) { Status.Text = "本机索引读取失败，文稿仍保留在原位置。"; return; }
        finally { if (revision==_refreshRevision) _sync = false; }
        await FilterAsync(false);
    }

    internal async Task FilterAsync(bool delay)
    {
        if (_sync || Library is null) return;
        _query?.Cancel();
        using var cts = _query = new();
        var token = cts.Token;
        var search = Query.Text.Trim();
        Clear.Visibility = search.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            if (delay) await Task.Delay(180, token);
            HideDetails();
            var topic=CurrentTopic;
            var entries = Scope().Where(x=>topic==null || topic==x.Category).ToArray();
            if (search.Length > 0) Status.Text = "正在本机全文检索…";
            var hits = await Task.Run(() => Library.Search(entries, search, token).ToArray(), token);
            token.ThrowIfCancellationRequested();
            var view=new System.Windows.Data.ListCollectionView(hits);
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("Item.ShelfGroup"));
            Results.ItemsSource = view;
            Count.Text = hits.Length + (Notebooks ? " 本" : " 篇");
            Blank.Visibility = hits.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var newFolder=topic!=null && entries.Length==0 && search.Length==0 && All.IsChecked==true;
            EmptyTitle.Text = newFolder ? $"“{topic}”里还没有{(Notebooks?"笔记":"文献")}" : _all.Length > 0 ? "没有匹配结果" : Notebooks ? "围绕一个研究问题开始记录" : "把读过的论文留在这里";
            EmptyDetail.Text = newFolder ? Notebooks ? "从全部笔记拖入这个分类。" : "可直接批量导入，或从全部文献拖入这个分类。" : _all.Length > 0 ? "可以缩短关键词，或切换筛选范围。" : Notebooks ?
                "新建研究笔记，或从 PDF 原页把插图、表格和段落收进同一本笔记。" :
                "打开 PDF 或 Markdown 后自动记录阅读进度。只保存在本机，随时可暂停。";
            Status.Text = Library.Skipped > 0 ? $"有 {Library.Skipped} 份索引无法读取，未覆盖原文件。" :
                Library.Paused ? "自动收录已暂停。显式保存的笔记和已有文献仍可访问。" :
                "拖入左侧分类，或勾选多项后统一归类。"+(hits.Any(x=>x.Item.SmartTopic.Length>0)
                    ? "智能分类在本机完成，悬停查看依据。手动归类优先。" : hits.Any(x=>x.Item.Category=="未分类" && x.Item.SourceGroup.Length>0)
                    ? "未分类文献可按文件名中的会议和年份自动分组。" : "仅更新本机索引，原文件保留在原处。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (StudyLibrary.StorageError(ex)) { Status.Text = "检索中断，请刷新文献库。"; }
        finally { if (_query == cts) _query = null; }
    }

    private async void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_sync) return;
        if (sender!=Topics) BuildTopics(CurrentTopic);
        await FilterAsync(false);
    }
    private async void Query_Changed(object sender, TextChangedEventArgs e) => await FilterAsync(true);
    private void Clear_Click(object sender, RoutedEventArgs args) { Query.Clear(); Query.Focus(); }
    private void Query_Key(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Query.Clear();
        if (e.Key == Key.Enter && _query is null && Results.Items.Count > 0)
        { e.Handled = true; Requested?.Invoke((LibraryMatch)Results.Items[0], null); }
    }
    private void Results_Key(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && args.OriginalSource is ListBoxItem && Results.SelectedItem is LibraryMatch match)
        { args.Handled = true; Requested?.Invoke(match, null); }
    }
    private void Selected(object sender, SelectionChangedEventArgs args)
    {
        UpdateFiling();
        if (Side.Visibility == Visibility.Visible && Results.SelectedItem is LibraryMatch hit) Inspect(hit.Item);
    }
    internal void Inspect(LibraryItem item)
    {
        _selected = item;
        MetaWidth.Width = new GridLength(223);
        Side.Visibility = Visibility.Visible;
        FitTopics();
        SelectedTitle.Text = item.Title;
        Topic.Text = item.Topic;
        Topic.ToolTip = item.CategoryHint;
        TopicReason.Text=item.SmartTopic.Length>0 ? item.CategoryLine+"　"+item.SmartReason : "";
        TopicReason.Visibility=item.SmartTopic.Length>0 ? Visibility.Visible : Visibility.Collapsed;
        History.ItemsSource = item.Versions;
        Move.Content = item.Archived ? "移回最近" : "归档";
    }
    private void HideDetails() { MetaWidth.Width = new GridLength(0); Side.Visibility = Visibility.Collapsed; _selected = null; FitTopics(); }
    private void CloseDetails(object sender, RoutedEventArgs args) => HideDetails();
    private void Detail_Click(object sender, RoutedEventArgs e) => Inspect(((LibraryMatch)((FrameworkElement)sender).DataContext).Item);
    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not null && sender is FrameworkElement { DataContext: Revision version })
            Requested?.Invoke(new LibraryMatch(_selected, ""), version);
    }
    private void Open_Click(object sender, RoutedEventArgs args) => Requested?.Invoke((LibraryMatch)((FrameworkElement)sender).DataContext, null);
    private void Batch_Click(object sender, RoutedEventArgs args) => Command?.Invoke("Import");
    private void Create_Click(object sender, RoutedEventArgs args) => Command?.Invoke(Notebooks ? "NewNotebook" : "Open");
    private void Compare_Click(object sender, RoutedEventArgs args) => Command?.Invoke(Notebooks ? "ReviewTemplate" : "Matrix");

    private async Task Update(LibraryItem? item, Func<LibraryItem, LibraryItem> action)
    {
        if (item is null || Library is null) return;
        try { await Task.Run(() => Library.Update(item.Id, action)); await RefreshAsync(Notebooks); CatalogChanged?.Invoke(); }
        catch (Exception e) when (StudyLibrary.StorageError(e)) { Status.Text = "更新失败，请确认本机目录可写。"; }
    }
    private async void Star_Click(object sender, RoutedEventArgs args) =>
        await Update(((LibraryMatch)((FrameworkElement)sender).DataContext).Item, item => item with { Starred = !item.Starred });
    private async void Topic_Click(object sender, RoutedEventArgs args)
    {
        var topic = Topic.Text.Trim();
        if (_selected!=null) await FileItemsAsync([_selected.Id],topic);
    }
    private async void Archive_Click(object sender, RoutedEventArgs args) =>
        await Update(_selected, item => item with { Archived = !item.Archived });
    private async void Privacy_Click(object sender, RoutedEventArgs args)
    {
        if (Library is null) return;
        try { Library.SetPaused(!Library.Paused); PrivacyChanged?.Invoke(); await RefreshAsync(Notebooks); }
        catch (Exception e) when (StudyLibrary.StorageError(e)) { Status.Text = "无法更新自动保存偏好。"; }
    }
}
