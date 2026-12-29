using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace LightTranslate.App;

public partial class NotebookWindow
{
    private sealed record Choice(NoteItem Item, string Left, string Summary, string Note, int Position, string Badge);
    private readonly List<NoteItem> _recentMaterial = [];
    private int _pickerEpoch;
    private bool _findHere, _typingSlash, _findingMaterial;
    private IInputElement? _pickerReturn;
    private int _materialPapers, _unreadable;

    private void Body_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text is not ("/" or "／") || Body.SelectionLength > 0 || Current?.Kind == NoteElement.Formula) return;
        var prefix = Body.Text.AsSpan(0, Body.CaretIndex);
        if (!prefix[(prefix.LastIndexOf('\n') + 1)..].Trim().IsEmpty) return;
        e.Handled = true;
        OpenPicker(false, true);
    }

    private void Quote_Click(object sender, RoutedEventArgs e) => OpenPicker(false);
    private void FindBlock_Click(object sender, RoutedEventArgs e) => OpenPicker(true);
    private void ClosePicker_Click(object sender, RoutedEventArgs e) => ClosePicker(true);
    private void Picker_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Picker)) { e.Handled = true; ClosePicker(true); }
    }

    // 仅打开引用窗时读取当前论文和最近文献。取消后不再解密下一份，也不保留跨库索引。
    private void Copies_Click(object sender, RoutedEventArgs e) => OpenPicker(false, _typingSlash, true);

    internal async void OpenPicker(bool search, bool typed = false, bool refresh = false)
    {
        if (!refresh) IncludeCopies.IsChecked = false;
        IncludeCopies.Visibility = Show(!search);
        var copies = IncludeCopies.IsChecked == true;
        var version = ++_pickerEpoch;
        if (Picker.Visibility != Visibility.Visible) _pickerReturn = Keyboard.FocusedElement;
        _findHere = search;
        _typingSlash = typed;
        _recentMaterial.Clear();
        _unreadable = _materialPapers = 0;
        _findingMaterial = !search;
        Picker.Visibility = Visibility.Visible;
        PickerTitle.Text = search ? "查找本篇笔记" : "引用文献";
        PickerHint.Text = search ? "查找标题、批注、表格内容或出处" : "按文献名、图注、摘录或关键词查找";
        PickInsert.Content = search ? "定位" : "插入";
        if (!refresh) PickerQuery.Text = "";
        PickerQuery.Focus();
        if (search) { ShowChoices(); return; }
        var selectedPaper = Papers.SelectedItem as LibraryItem;
        var initial = selectedPaper?.IsCopy == true && !copies ? null : selectedPaper?.Id;
        if (initial != null && _saved.Length > 0)
        {
            _recentMaterial.AddRange(_saved);
            _materialPapers++;
        }
        ShowChoices();
        try
        {
            var list = await Task.Run(_library.List);
            if (_closed || _pickerEpoch != version) return;
            var recent = list.Where(p => !p.IsNotebook && !p.Archived && (copies || !p.IsCopy) && p.Notes > 0)
                .OrderByDescending(p => p.Id == initial).Take(8);
            foreach (var paper in recent)
            {
                if (_recentMaterial.Any(n => n.Paper == paper.Id)) continue;
                try
                {
                    var items = await Task.Run(() => _library.Load(paper.Id).Paper is { } doc
                        ? NotebookMaterial.Collect(doc, paper.Id) : []);
                    if (_closed || _pickerEpoch != version) return;
                    _materialPapers++;
                    _recentMaterial.AddRange(items);
                    ShowChoices();
                }
                catch (Exception e) when (StudyLibrary.StorageError(e))
                {
                    if (_closed || _pickerEpoch != version) return;
                    _unreadable++;
                }
            }
        }
        catch (Exception e) when (StudyLibrary.StorageError(e))
        {
            if (_pickerEpoch == version) _unreadable++;
        }
        finally
        {
            if (!_closed && _pickerEpoch == version) { _findingMaterial = false; ShowChoices(); }
        }
    }

    private void PickerQuery_Changed(object sender, TextChangedEventArgs e)
    {
        if (Picker.Visibility != Visibility.Visible) return;
        if (_typingSlash && PickerQuery.Text is "/" or "／")
        {
            var text = PickerQuery.Text;
            ClosePicker(true);
            var index = Body.CaretIndex;
            Body.SelectedText = text;
            Body.CaretIndex = index + 1;
            return;
        }
        ShowChoices();
    }

    private void PickerFilter_Click(object sender, RoutedEventArgs e)
    {
        var filter = ((Button)sender).Content.ToString()!;
        PickerQuery.Text = PickerQuery.Text == filter ? "" : filter;
        PickerQuery.SelectAll();
        PickerQuery.Focus();
    }

    private void ShowChoices()
    {
        PickerHint.Visibility = Show(PickerQuery.Text.Length == 0);
        var query = PickerQuery.Text.Trim().TrimStart('/', '／').Trim();
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var selected = (PickList.SelectedItem as Choice)?.Item.Id;
        var items = _findHere ? _items : _recentMaterial;
        var result = new List<Choice>();
        void AddMatch(NoteItem item, int position)
        {
            var kind = NoteSources.Kind(item);
            var title = ReadingGuide.Snippet(item.Summary, length: 110);
            var note = item.Citation;
            if (_findHere && note.Length == 0) note = kind + "　" + ReadingGuide.Snippet(item.Body, length: 80);
            if (note.Trim().Length == 0) note = kind;
            var badge = "";
            if (!_findHere && (item.CropId != null || item.Block.Length > 0))
                badge = _items.Any(n => NoteSources.Match(n,item) == SourceMatch.Same) ? "已收录" : "";
            result.Add(new Choice(item, _findHere ? (position + 1).ToString("00") + "  " + kind : kind,
                title, note, position,badge));
        }
        for (var i = 0; i < items.Count; i++)
            if (NoteSources.Contains(items[i], tokens)) AddMatch(items[i], i);
        // 已摘录的段落优先。关键词命中时也能直接取当前论文尚未摘录的正文。
        if (!_findHere && (IncludeCopies.IsChecked == true || (Papers.SelectedItem as LibraryItem)?.IsCopy != true) && query.Length > 1 && result.Count < 60)
        {
            var existing = result.Select(x => (x.Item.Paper, x.Item.Block)).ToHashSet();
            foreach (var item in _text)
            {
                if (!existing.Contains((item.Paper,item.Block)) && NoteSources.Contains(item, tokens)) AddMatch(item, -1);
                if (result.Count >= 60) break;
            }
        }
        PickList.ItemsSource = result;
        PickInsert.IsEnabled = result.Count > 0;
        PickList.SelectedIndex = result.Count == 0 ? -1 : Math.Max(0, result.FindIndex(x => x.Item.Id == selected));
        if (PickList.SelectedItem is { } target) PickList.ScrollIntoView(target);
        var where = _findHere ? "本篇" : $"最近 {_materialPapers} 篇文献";
        var detail = _findingMaterial ? "正在读取本机材料…" : result.Count == 0
            ? _findHere ? "换个关键词试试" : "先在论文中摘录或标注图表，也可输入关键词查当前论文正文"
            : "↑ ↓ 选择　Enter " + (_findHere ? "定位" : "插入");
        if (_unreadable > 0) detail += $"　{_unreadable} 项未能读取";
        PickerCount.Text = $"{where}　{result.Count} 项　{detail}" + (_typingSlash ? "　再按 / 输入斜杠" : "");
    }

    private void ClosePicker(bool restore)
    {
        _pickerEpoch++;
        _typingSlash = false;
        Picker.Visibility = Visibility.Collapsed;
        PickList.ItemsSource = null;
        _recentMaterial.Clear();
        if (restore && _pickerReturn is UIElement { IsVisible: true } element) element.Focus();
        _pickerReturn = null;
    }

    private void Pick_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(PickList,source) is ListBoxItem)
            Pick_Click(sender,e);
    }

    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (PickList.SelectedItem is not Choice option) return;
        var replaceBlank = _typingSlash && Current is { HasContent: false, Kind: NoteElement.Text };
        ClosePicker(false);
        if (_findHere)
        {
            GoTo(option.Item.Id);
            FocusEditor();
            return;
        }
        var item = WithEvidence.IsChecked == true ? option.Item : option.Item with { Context = "" };
        OfferMaterials([item], replaceBlank: replaceBlank);
    }

    private bool PickerKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Picker.IsVisible)
        {
            if (key == Key.Escape) ClosePicker(true);
            else if (key == Key.Enter && (PickerQuery.IsKeyboardFocusWithin || PickList.IsKeyboardFocusWithin)) Pick_Click(this,e);
            else if (key is Key.Up or Key.Down && PickList.Items.Count > 0)
            {
                PickList.SelectedIndex = Math.Clamp(PickList.SelectedIndex + (key == Key.Down ? 1 : -1), 0, PickList.Items.Count - 1);
                PickList.ScrollIntoView(PickList.SelectedItem);
            }
            else return true;
        }
        else if (key == Key.Escape && DuplicateBar.IsVisible) DismissDuplicate();
        else if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) OpenPicker(true);
        else if ((key is Key.OemQuestion or Key.Divide) && Keyboard.Modifiers == ModifierKeys.Control) OpenPicker(false);
        else if (key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt && Current?.Paper != Guid.Empty && Current is not null)
            Follow_Click(this,e);
        else return false;
        e.Handled = true;
        return true;
    }

    private void FocusEditor()
    {
        var id = Current?.Id;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || Current?.Id != id || !EditPane.IsVisible || Picker.IsVisible || Preview.IsVisible) return;
            var target = Current?.Kind is NoteElement.Section or NoteElement.Subheading ? ItemTitle : Body;
            target.Focus();
            target.CaretIndex = target.Text.Length;
        }, DispatcherPriority.ContextIdle);
    }
}
