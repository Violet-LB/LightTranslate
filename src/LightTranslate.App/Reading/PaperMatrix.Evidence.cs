using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace LightTranslate.App;

public partial class PaperMatrix
{
    private sealed record Candidate(NoteItem Item, string Code, Guid? Linked = null);
    internal NoteItem? RequestedEvidence { get; private set; }
    private readonly List<Candidate> _candidates = [];
    private Guid _origin;
    private int _field, _epoch;
    private bool _loading;
    private sealed record UndoStep(Guid Id,int Field,PaperRecord Original,string After);
    private UndoStep? _undo;

    private void SetUndo(Guid id,int field,PaperRecord before,PaperRecord next,string label)
    {
        _undo = new(id,field,before,next.Values[field]);
        UndoBinding.Content = label;
        UndoBinding.Visibility = Visibility.Visible;
    }

    private void UndoBinding_Click(object sender, RoutedEventArgs e)
    {
        if (_undo is not { } undo || !_records.TryGetValue(undo.Id,out var latest)) return;
        // 可跨一次或多次自动保存撤销关联，绝不把此后的单元格编辑还原成旧快照。
        var restoreText = latest.Values[undo.Field] == undo.After;
        var record = latest with { Evidence = undo.Original.Evidence };
        _records[undo.Id] = restoreText ? record.SetValue(undo.Field,undo.Original.Values[undo.Field]) : record;
        _undo = null;
        UndoBinding.Visibility = Visibility.Collapsed;
        LayoutGrid();
        Modified(undo.Id);
        Tip.Text = restoreText ? "已撤销上一次证据操作。" : "已撤销证据操作，并保留之后手动改写的文字。";
    }

    private void Modified(Guid id)
    {
        _dirty.Add(id);
        Tip.Text = _library.Paused ? "自动保存已暂停，点击保存记录。" : "待保存";
        _save.Stop();
        _save.Start();
    }

    private void ConfigureCell(Guid id, int column, int field, DockPanel cell, TextBox box)
    {
        var bar = new DockPanel { Height = 27, LastChildFill = false };
        DockPanel.SetDock(bar, Dock.Bottom);
        cell.Children.Add(bar);
        Button Link(string label, string help, Dock where, Action click)
        {
            var button = new Button { Content = label, Style = (Style)FindResource("Small"),
                Margin = new Thickness(0,1,0,0), MinHeight = 24, Padding = new Thickness(6,1,6,1), FontSize = 12, ToolTip = help };
            button.Click += (_,_) => click();
            System.Windows.Automation.AutomationProperties.SetName(button, PaperRecord.Fields[field] + " " + help);
            DockPanel.SetDock(button,where);
            bar.Children.Add(button);
            return button;
        }

        Link("+ 证据","关联这篇文献的图、表、公式或原句",Dock.Right,() => ShowEvidence(id,field));
        if (_evidence is { } current && current.Paper == id)
            Link("填入选段","追加当前选段与出处，同时保留快照", Dock.Right, () => Bind(id,field,current,true));
        var pins = _records[id].Evidence.Select((p,i) => (pin:p, code:PaperRecord.Code(column,i)))
            .Where(pair => pair.pin.Field == field).ToArray();
        foreach (var (pin, code) in pins.Take(pins.Length > 3 ? 2 : 3))
        {
            var link = Link(code, pin.Material.Locator + "　" + pin.Material.Summary, Dock.Left,
                () => ShowEvidence(id,field,pin.Key));
            link.FontWeight = FontWeights.Bold;
            link.SetResourceReference(ForegroundProperty,"ReaderAccent");
        }
        if (pins.Length > 3)
            Link("+" + (pins.Length - 2), "其余证据", Dock.Left, () => ShowEvidence(id,field,pins[2].pin.Key));
        box.PreviewTextInput += (_, e) =>
        {
            if (box.Text.Length != 0 || e.Text is not ("/" or "／")) return;
            e.Handled = true;
            ShowEvidence(id,field);
        };
    }

    internal bool Bind(Guid paper, int field, NoteItem material, bool append)
    {
        if (material.Paper != paper || !_records.TryGetValue(paper,out var old) || !_ids.Contains(paper)) return false;
        var proposed = old.Attach(field,material,append);
        if (ReferenceEquals(old,proposed)) { Tip.Text = "该来源已关联，当前记录没有重复写入。"; return false; }
        if (proposed.Values[field].Length > 24000)
        { EvidenceHint.Text = Tip.Text = "内容太长，请选择只关联证据。"; return false; }
        SetUndo(paper,field,old,proposed,append ? "撤销填入" : "撤销关联");
        _records[paper] = proposed;
        Modified(paper);
        LayoutGrid();
        var code = PaperRecord.Code(_ids.IndexOf(paper),proposed.Evidence.Count-1);
        Tip.Text = $"已关联 {code}　{material.Locator}。修改文字不影响证据快照。" +
            (_library.Paused ? "自动保存已暂停，请手动保存。" : "");
        return true;
    }

    internal async void ShowEvidence(Guid id, int field, Guid? selected = null)
    {
        if (!_ids.Contains(id) || field < 0 || field >= PaperRecord.Fields.Length) return;
        var epoch = ++_epoch;
        (_origin,_field) = (id,field);
        var review = _records[id];
        EvidenceTitle.Text = PaperRecord.Fields[field] + "　/　" + review.Title;
        Workspace.IsEnabled = Send.IsEnabled = false;
        ExistingConclusion.Text = review.Values[field];
        ConclusionBox.Visibility = ExistingConclusion.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _candidates.Clear();
        _loading = true;
        EvidencePane.Visibility = Visibility.Visible;
        EvidenceSearch.Text = "";
        EvidenceSearch.Focus();
        FilterEvidence();
        try
        {
            var found = await Task.Run(() =>
            {
                var record = _library.ResolveReview(id,review);
                var doc = _library.Load(id).Paper;
                if (doc == null) return (record, Array.Empty<NoteItem>(), Array.Empty<NoteItem>());
                var saved = NotebookMaterial.Collect(doc,id,false);
                var text = ReadingGuide.VisibleBlocks(doc.Layout).Select((b,i) => (b,i)).Where(p => p.b.Text.Length > 0)
                    .Select(p => NotebookMaterial.FromText(doc,id,p.b,p.i)).ToArray();
                return (record, saved, text);
            });
            if (epoch != _epoch || !IsVisible) return;
            var col = _ids.IndexOf(id);
            foreach (var (pin, index) in found.Item1.Evidence.Select((p,i) => (p,i)).Where(x => x.p.Field == field))
                _candidates.Add(new(pin.Material, $"已关联 {PaperRecord.Code(col,index)}　{pin.Material.Locator}",pin.Key));
            if (_evidence is { } selectedItem && selectedItem.Paper == id &&
                !_candidates.Any(c => NoteSources.Match(c.Item, selectedItem) == SourceMatch.Same))
                _candidates.Add(new(selectedItem, "当前选段　"+selectedItem.Locator));
            var reserved = _candidates.Select(c => c.Item).ToList();
            foreach (var note in found.Item2)
                if (!reserved.Any(c => NoteSources.Match(c,note) == SourceMatch.Same))
                    _candidates.Add(new(note, note.Locator));
            var paragraphs = _candidates.Where(c => c.Item.CropId == null).Select(c => (c.Item.Block, c.Item.Quote)).ToHashSet();
            foreach (var note in found.Item3)
                if (!paragraphs.Contains((note.Block,note.Quote))) _candidates.Add(new(note,"原文　"+note.Locator));
            _loading = false;
            FilterEvidence();
            if (selected != null && _candidates.FirstOrDefault(c => c.Linked == selected) is { } target)
            { EvidenceList.SelectedItem = target; EvidenceList.ScrollIntoView(target); }
        }
        catch (Exception error) when (StudyLibrary.StorageError(error))
        {
            if (epoch != _epoch || !IsVisible) return;
            _loading = false;
            FilterEvidence();
            EvidenceHint.Text = "原文或快照暂时不可用，请检查文献库。";
        }
    }

    private void EvidenceSearch_Changed(object sender, TextChangedEventArgs args)
    {
        if (EvidenceList != null) FilterEvidence();
    }

    private void FilterEvidence()
    {
        var query = EvidenceSearch.Text.Trim();
        EvidencePrompt.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        EvidenceList.ItemsSource = _candidates.Where(c => NoteSources.Contains(c.Item,words) ||
            c.Code.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        EvidenceList.SelectedIndex = EvidenceList.Items.Count == 0 ? -1 : 0;
        RenderEvidence();
    }

    private void EvidenceSelected(object sender, SelectionChangedEventArgs args) => RenderEvidence();

    private void RenderEvidence()
    {
        Proof.Children.Clear();
        var choice = EvidenceList.SelectedItem as Candidate;
        LinkEvidence.IsEnabled = GoEvidence.IsEnabled = choice != null;
        FillEvidence.Visibility = choice is { Linked: null } ? Visibility.Visible : Visibility.Collapsed;
        if (choice == null)
        {
            EvidenceHint.Text = _loading ? "正在读取本机文献…" : "没有匹配内容。试试原文中的词或图注。";
            return;
        }
        var linked = choice.Linked != null;
        LinkEvidence.Content = linked ? "解除关联" : "关联证据";
        LinkEvidence.Style = (Style)FindResource(linked ? "Outline" : "Action");
        EvidenceHint.Text = linked ? "解除关联只移除这个单元格的引用，保留原笔记和结论。" :
            ExistingConclusion.Text.Length > 0 ? "填入会在原有内容后追加。只关联时不改文字。" :
            "关联时保留快照，导出后可按编号回查。";
        try
        {
            foreach (var part in NotebookExport.ResearchContents(new("",[choice.Item])).Skip(1))
                Proof.Children.Add(new NotebookPreview { Part = part, Margin = new Thickness(0,0,0,10) });
        }
        catch (InvalidDataException) { EvidenceHint.Text = "原图无法预览，可返回原文核对。"; }
        EvidenceScroll.ScrollToTop();
    }

    private void LinkEvidence_Click(object sender, RoutedEventArgs e)
    {
        if (EvidenceList.SelectedItem is not Candidate picked) return;
        if (picked.Linked is { } key)
        {
            // 解除关联时把当前快照留作一次撤销，即使定时保存已清理原图也可恢复。
            var before = _records[_origin];
            before = before with { Evidence = before.Evidence.Select(p => p.Key == key ? p with { Material = picked.Item } : p).ToArray() };
            _records[_origin] = before.Detach(key);
            SetUndo(_origin,_field,before,_records[_origin],"撤销解除");
            Modified(_origin);
            LayoutGrid();
            HideEvidence();
        }
        else if (Bind(_origin,_field,picked.Item,false)) HideEvidence();
    }

    private void FillEvidence_Click(object sender, RoutedEventArgs e)
    {
        if (EvidenceList.SelectedItem is Candidate picked && Bind(_origin,_field,picked.Item,true)) HideEvidence();
    }

    private void GoEvidence_Click(object sender, RoutedEventArgs e)
    {
        if (EvidenceList.SelectedItem is not Candidate picked || !Persist()) return;
        RequestedEvidence = picked.Item;
        Close();
    }

    private void Matrix_KeyDown(object sender, KeyEventArgs e)
    {
        if (!EvidencePane.IsVisible) return;
        if (e.Key == Key.Escape) HideEvidence();
        else if (e.Key is Key.Up or Key.Down && EvidenceSearch.IsKeyboardFocusWithin && EvidenceList.Items.Count > 0)
        {
            EvidenceList.SelectedIndex = Math.Clamp(EvidenceList.SelectedIndex + (e.Key == Key.Down ? 1 : -1),0,EvidenceList.Items.Count-1);
            EvidenceList.ScrollIntoView(EvidenceList.SelectedItem);
        }
        else if (e.Key == Key.Enter && EvidenceSearch.IsKeyboardFocusWithin && EvidenceList.SelectedItem is Candidate { Linked: null })
            LinkEvidence_Click(sender,e);
        else return;
        e.Handled = true;
    }

    private void EvidenceBackground(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == EvidencePane) { HideEvidence(); e.Handled = true; }
    }
    private void HideEvidence_Click(object sender, RoutedEventArgs e) => HideEvidence();
    private void HideEvidence()
    {
        _epoch++;
        EvidencePane.Visibility = Visibility.Collapsed;
        Workspace.IsEnabled = true;
        Send.IsEnabled = _ids.Count > 0;
        EvidenceList.ItemsSource = null;
        _candidates.Clear();
        Proof.Children.Clear();
        Sheet.Children.OfType<DockPanel>().FirstOrDefault(c => Grid.GetColumn(c) == _ids.IndexOf(_origin)+1 &&
            Grid.GetRow(c) == _field+1)?.Children.OfType<TextBox>().FirstOrDefault()?.Focus();
    }
}
