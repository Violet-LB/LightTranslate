using System.Windows;
using System.Windows.Controls;
using LightTranslate.Core.Reading;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;

namespace LightTranslate.App;

public partial class NotebookWindow
{
    internal bool ShowMaterial(Guid id)
    {
        if (_closed || _busy || _pendingMaterial!=null || Picker.IsVisible || !_items.Any(entry=>entry.Id==id)) return false;
        if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        if (Preview.IsVisible) SetPreview(false);
        Activate();
        GoTo(id);
        return true;
    }

    internal async Task<(bool Added,string Message,Guid? Material)> AppendFromReaderAsync(NoteItem item)
    {
        if (_closed || _busy || _library.Paused || _pendingMaterial != null || Picker.IsVisible || !IsLoaded)
            return (false,"当前笔记本暂时无法追加，请使用 Ctrl+J 选择。",null);
        var prior = _items.FindIndex(n => NoteSources.Match(n,item) != SourceMatch.None);
        if (prior >= 0)
            return (false,$"「{NameBox.Text}」第 {prior+1} 项已收过相同或重叠材料。按 Ctrl+J 可单独保留。",_items[prior].Id);
        if (!item.HasContent) return (false,"请选中原文或一处图表再收录。",null);
        var cursor = Body.SelectionStart;
        var length = Body.SelectionLength;
        var selected = Outline.SelectedIndex;
        var preview = Preview.IsVisible;
        var added=item with { Id=Guid.NewGuid() };
        _items.Add(added);
        var number=_items.Count;
        Select(Math.Max(0,selected));
        if (preview) SetPreview(true);
        else if (selected >= 0) Body.Select(cursor, length);
        Changed();
        Message.Text = $"已从论文追加第 {_items.Count} 项　{item.Locator}";
        if (!await SaveAsync(false))
            return (false,"已追加到笔记窗口，但尚未保存到磁盘。请按 Ctrl+S 重试。",null);
        return (true, $"已追加到「{NameBox.Text}」第 {number} 项　{item.Locator}",added.Id);
    }

    private sealed record MaterialOffer(NoteItem[] All, NoteItem[] Fresh, Guid Already, Guid? Anchor, int Position, Guid? Blank);
    private MaterialOffer? _pendingMaterial;

    // 不在后台静默去重。相同原图也可能用于不同问题，写作者有权保留两份。
    internal bool OfferMaterials(NoteItem[] entries, int? at = null, bool replaceBlank = false)
    {
        if (entries.Length == 0) return false;
        if (_pendingMaterial != null)
        {
            Message.Text = "请先处理上次的重复提示，再插入新的材料。";
            return false;
        }
        var position = at ?? (Outline.SelectedIndex < 0 ? _items.Count : Outline.SelectedIndex + 1);
        var anchor = position > 0 && position <= _items.Count ? _items[position-1].Id : (Guid?)null;
        var blank = replaceBlank && Current is { HasContent: false, Kind: NoteElement.Text } ? Current.Id : (Guid?)null;
        var fresh = new List<NoteItem>();
        var existing = -1;
        var similar = false;
        var sources = _items.Select((n,i) => (n,i)).Where(x => x.n.Paper != Guid.Empty || x.n.Panels.Count > 0).ToArray();
        foreach (var entry in entries)
        {
            var matched = false;
            foreach (var (source, index) in sources)
            {
                var match = NoteSources.Match(source, entry);
                if (match == SourceMatch.None) continue;
                if (existing < 0) existing = index;
                similar |= match == SourceMatch.Similar;
                matched = true;
                break;
            }
            if (!matched) fresh.Add(entry);
        }
        if (existing < 0) { AddMaterial(entries, position, blank); return true; }
        var section = _items.Take(existing+1).LastOrDefault(n => n.Kind == NoteElement.Section)?.Title;
        var name = string.IsNullOrWhiteSpace(section) ? "" : $"「{ReadingGuide.Snippet(section, length: 18)}」";
        var hint = similar ? "与已有取材位置重叠" : "在本篇已有记录";
        DuplicateHint.Text = $"{entries.Length - fresh.Count} 项{hint}　{name} 第 {existing+1:00} 项　{ReadingGuide.Snippet(_items[existing].Summary, length: 34)}";
        _pendingMaterial = new(entries,fresh.ToArray(),_items[existing].Id,anchor,position,blank);
        KeepFresh.Visibility = Show(fresh.Count > 0);
        DuplicateBar.Visibility = Visibility.Visible;
        Message.Text = "待确认。已有笔记和批注会保留。";
        ReuseMaterial.Focus();
        return false;
    }

    private void AddMaterial(NoteItem[] items, int position, Guid? blank)
    {
        if (blank is { } id && _items.FindIndex(x => x.Id == id && !x.HasContent) is var index && index >= 0)
        {
            _items.RemoveAt(index);
            position = index;
        }
        Insert(items, position);
        FocusEditor();
        Message.Text = $"已插入 {items.Length} 项，原图、文字与来源已保留。";
    }

    private void DismissDuplicate()
    {
        _pendingMaterial = null;
        DuplicateBar.Visibility = Visibility.Collapsed;
        Message.Text = "未插入重复材料。";
    }

    private void Reuse_Click(object sender, RoutedEventArgs args)
    {
        if (_pendingMaterial is not { } offer) return;
        DismissDuplicate();
        if (sender is not FrameworkElement { Tag: string choice }) return;
        if (choice == "Jump")
        {
            if (!_items.Any(x => x.Id == offer.Already)) { Message.Text = "原条目已移除，请重新插入。"; return; }
            GoTo(offer.Already);
            FocusEditor();
            Message.Text = "已回到已有条目，可继续补充批注。";
            return;
        }
        var after = _items.FindIndex(n => n.Id == offer.Anchor);
        AddMaterial(choice == "Both" ? offer.All : offer.Fresh, after >= 0 ? after + 1 : offer.Position, offer.Blank);
    }

    private void Welcome_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = e.Data.GetDataPresent(_clipFormat) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void Welcome_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(_clipFormat) || !Guid.TryParse(e.Data.GetData(_clipFormat) as string, out var id)) return;
        var item = Material.Items.OfType<NoteItem>().FirstOrDefault(n => n.Id == id);
        if (item != null) OfferMaterials([WithEvidence.IsChecked == true ? item : item with { Context = "" }], 0);
    }
}
