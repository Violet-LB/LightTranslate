using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Infrastructure.Reading;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;

namespace LightTranslate.App;

public partial class LibraryPanel
{
    private sealed record TopicEntry(string Name,int Count,string? Value)
    {
        public string Hint=>Value==null ? Name : $"拖到这里归入“{Name}”";
    }
    private sealed record FilingSelection(LibraryPanel Owner,Guid[] Ids);
    private string[] _named=[];
    private int _refreshRevision;
    private bool _filing;
    private Point? _start;
    private LibraryMatch? _drag;
    internal event Action? CatalogChanged;
    internal string? CurrentTopic=>(Topics.SelectedItem as TopicEntry)?.Value;
    internal string ImportTopic=>Notebooks || CurrentTopic is null or "未分类" ? "" : CurrentTopic;

    internal string? DropFolder(Point point)
    {
        if (Notebooks || !IsVisible || Topics.InputHitTest(point) is not DependencyObject hit) return null;
        var row=ItemsControl.ContainerFromElement(Topics,hit) as ListBoxItem;
        return row?.Content is TopicEntry { Value:{ } name } ? name=="未分类" ? "" : name : null;
    }

    private IEnumerable<LibraryItem> Scope()=>_all.Where(x=>x.Archived==(Archive.IsChecked==true) &&
        (Fav.IsChecked!=true || x.Starred) && (WithNotes.IsChecked!=true || x.Notes>0 || Notebooks));

    private void FitTopics()
    {
        TopicWidth.Width=new GridLength(Side.IsVisible && ActualWidth<990 ? 0 : ActualWidth<980 ? 158 : 198);
        TopicRail.Visibility=TopicWidth.Width.Value==0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BuildTopics(string? preferred)
    {
        var previous=_sync;
        _sync=true;
        try
        {
            var scope=Scope().ToArray();
            var counts=scope.GroupBy(i=>i.Category).ToDictionary(g=>g.Key,g=>g.Count());
            var names=_all.Select(i=>i.Category).Concat(_named).Where(t=>t!="未分类")
                .Distinct().Order().Prepend("未分类").ToArray();
            var choices=names.Select(t=>new TopicEntry(t,counts.GetValueOrDefault(t),t))
                .Prepend(new(Notebooks?"全部笔记":"全部文献",scope.Length,null)).ToArray();
            Topics.ItemsSource=choices;
            Topics.SelectedItem=choices.FirstOrDefault(c=>c.Value==preferred)??choices[0];
            Destination.ItemsSource=Notebooks ? names : names.Append("恢复智能分类").ToArray();
            Destination.SelectedIndex=-1;
            Destination.Text="";
        }
        finally { _sync=previous; }
    }

    private void NewTopic_Changed(object sender,TextChangedEventArgs args)
    {
        if (NewTopicHint!=null) NewTopicHint.Visibility=NewTopic.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
    }

    private async void NewTopic_Key(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter || Library==null || _filing) return;
        e.Handled=true;
        var name=NewTopic.Text.Trim();
        if (name.Length==0) return;
        if (name=="恢复智能分类") {Status.Text="请换一个分类名。"; return;}
        if (Results.SelectedItems.Count>0)
        {
            await FileItemsAsync(SelectedIds(),name);
            return;
        }
        var notebooks=Notebooks;
        try
        {
            await Task.Run(()=>Library.CreateTopic(notebooks,name));
            if (Notebooks!=notebooks) return;
            await RefreshAsync(notebooks,true,name);
            CatalogChanged?.Invoke();
        }
        catch(Exception error) when (StudyLibrary.StorageError(error))
        { Status.Text="无法新建分类，请更换名称或检查目录权限。"; }
    }

    private void UpdateFiling()
    {
        var count=Results.SelectedItems.Count;
        Filing.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
        SelectionCount.Text=$"已选 {count} 项，移至";
        NewTopicHint.Text=count>0?"输入新分类并回车归入":"新分类，回车创建";
        if (count==0) { Destination.SelectedIndex=-1; Destination.Text=""; }
    }

    private Guid[] SelectedIds()=>Results.SelectedItems.OfType<LibraryMatch>().Select(x=>x.Item.Id).ToArray();

    private async void Destination_Key(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter || Destination.IsDropDownOpen) return;
        e.Handled=true;
        if (Destination.Text.Trim().Length>0) await FileItemsAsync(SelectedIds(),Destination.Text);
    }

    private async void Destination_Closed(object? sender,EventArgs e)
    {
        if (!_sync && Destination.SelectedItem is string name) await FileItemsAsync(SelectedIds(),name);
    }

    internal async Task FileItemsAsync(Guid[] ids,string name)
    {
        if (Library==null || _filing || ids.Length==0) return;
        var topic=name.Trim();
        var automatic=!Notebooks && topic=="恢复智能分类";
        if (topic=="未分类" || automatic) topic="";
        if (topic.Length>64 || topic.Any(char.IsControl) || topic is "全部文献" or "全部笔记")
        { Status.Text="请换一个不超过 64 字的分类名。"; return; }
        var existing=_all.Select(i=>i.Topic).Concat(_named).FirstOrDefault(t=>t.Equals(topic,StringComparison.OrdinalIgnoreCase));
        topic=existing??topic;
        var notebooks=Notebooks;
        var targets=ids.Distinct().Intersect(_all.Select(i=>i.Id)).ToArray();
        if (targets.Length==0) return;
        _filing=true;
        try
        {
            var done=await Task.Run(()=>
            {
                var count=0;
                foreach (var id in targets)
                {
                    try { Library.Update(id,item=>item with { Topic=topic, TopicPinned=topic.Length==0 && !automatic }); count++; }
                    catch (Exception error) when (StudyLibrary.StorageError(error)) { }
                }
                return count;
            });
            if (notebooks==Notebooks)
            {
                NewTopic.Clear();
                await RefreshAsync(notebooks);
                Status.Text=(automatic ? $"已为 {done} 项恢复智能分类。" : $"已将 {done} 项移至“{(topic.Length==0?"未分类":topic)}”。")+
                    (done==targets.Length?"":$"另有 {targets.Length-done} 项未能更新。");
            }
            CatalogChanged?.Invoke();
        }
        finally { _filing=false; }
    }

    private void StartFiling(object sender,MouseButtonEventArgs e)
    {
        _start=e.GetPosition(Results);
        _drag=(ItemsControl.ContainerFromElement(Results,e.OriginalSource as DependencyObject) as ListBoxItem)?.Content as LibraryMatch;
    }

    private void DragPapers(object sender,MouseEventArgs e)
    {
        if (_start is not { } start || _drag is not { } item || e.LeftButton!=MouseButtonState.Pressed || _filing) return;
        var delta=e.GetPosition(Results)-start;
        if (Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
        _start=null;
        _drag=null;
        var ids=Results.SelectedItems.Contains(item)?SelectedIds():[item.Item.Id];
        Mouse.Capture(null);
        DragDrop.DoDragDrop(Results,new FilingSelection(this,ids),DragDropEffects.Move);
    }

    private bool CanFile(Border target,DragEventArgs e)=>target.DataContext is TopicEntry { Value:not null } &&
        e.Data.GetData(typeof(FilingSelection)) is FilingSelection selection && selection.Owner==this;

    private void Topic_Over(object sender,DragEventArgs e)
    {
        if (sender is not Border target || !CanFile(target,e)) return;
        target.SetResourceReference(Border.BackgroundProperty,"ReaderActive");
        e.Effects=DragDropEffects.Move;
        e.Handled=true;
    }
    private void Topic_Leave(object sender,DragEventArgs e)=>((Border)sender).Background=System.Windows.Media.Brushes.Transparent;
    private async void Topic_Drop(object sender,DragEventArgs e)
    {
        if (sender is not Border target || !CanFile(target,e)) return;
        Topic_Leave(sender,e);
        e.Handled=true;
        var selection=(FilingSelection)e.Data.GetData(typeof(FilingSelection));
        await FileItemsAsync(selection.Ids,((TopicEntry)target.DataContext).Value!);
    }
}
