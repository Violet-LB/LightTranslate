using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using DataObject = System.Windows.DataObject;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using Point = System.Windows.Point;

namespace LightTranslate.App;

public partial class NotebookWindow
{
    // 视口只创建附近几段的只读视图。唯一一份可编辑控件随选择迁移，
    // 切换显示不会复制或重新编排底层笔记，也不根据正文文字猜测条目身份。
    private sealed record Leaf(Guid Id, int Index);
    private Leaf[] _lines = [];
    private readonly HashSet<Border> _hosts = [];
    private bool _jumping;
    private int _scrollRevision;
    private Guid? _clipDrag;
    private Point _clipDown;
    private readonly string _clipFormat = "LightTranslate.Material." + Guid.NewGuid().ToString("N");

    private void UpdateManuscript(bool scroll)
    {
        var changed = _lines.Length != _items.Count || _lines.Any(r => r.Id != _items[r.Index].Id);
        if (changed)
        {
            Park();
            _lines = _items.Select((n,i) => new Leaf(n.Id,i)).ToArray();
            MainScroll.ItemsSource = _lines;
        }
        foreach (var host in _hosts.ToArray()) PopulateLeaf(host);
        if (Current is not null && scroll && IsLoaded) GoToEditor();
    }

    private void GoToEditor()
    {
        if (Current is not { } item || !IsLoaded) return;
        var revision = ++_scrollRevision;
        var line = _lines[Outline.SelectedIndex];
        void Reveal(int attempt)
        {
            if (_closed || revision != _scrollRevision || !MainScroll.IsVisible || Current?.Id != item.Id) return;
            if (FindIn<ScrollViewer>(MainScroll) is null) return;
            MainScroll.UpdateLayout();
            var view = _hosts.FirstOrDefault(h => h.IsLoaded && h.DataContext is Leaf r && r.Id == item.Id);
            if (view is null || !MainScroll.IsAncestorOf(view))
                MainScroll.ScrollIntoView(line);
            else
            {
                PopulateLeaf(view);
                MainScroll.UpdateLayout();
                var top = view.TranslatePoint(new Point(), MainScroll).Y;
                var end = top + Math.Min(view.ActualHeight, MainScroll.ActualHeight - 24);
                if (top < -1 || end > MainScroll.ActualHeight || attempt == 0)
                    BringLeaf(view, view.ActualHeight > MainScroll.ActualHeight - 65 ? 3 : Math.Min(82, MainScroll.ActualHeight * .14));
                if (view.Child == EditPane && top >= -1 && end <= MainScroll.ActualHeight && attempt > 0) return;
            }
            if (attempt < 4) Dispatcher.BeginInvoke(() => Reveal(attempt + 1), DispatcherPriority.ContextIdle);
        }
        MainScroll.ScrollIntoView(line);
        MainScroll.UpdateLayout();
        Dispatcher.BeginInvoke(() => Reveal(0), DispatcherPriority.ContextIdle);
    }

    private void Park()
    {
        if (EditPane.Parent is Border host && host != EditorParking)
        {
            host.Child = null;
            EditorParking.Child = EditPane;
            host.Tag = null;
        }
    }

    private void Leaf_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border host) return;
        _hosts.Add(host);
        PopulateLeaf(host);
    }

    private void Leaf_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border host) return;
        _hosts.Remove(host);
        if (host.Child == EditPane) Park();
        host.Child = null;
        host.Tag = null;
    }

    private void Leaf_Content(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Border host && _hosts.Contains(host)) PopulateLeaf(host);
    }

    private void PopulateLeaf(Border host)
    {
        if (host.DataContext is not Leaf line || line.Index >= _items.Count ||
            _items[line.Index].Id != line.Id)
        {
            if (host.Child == EditPane) Park();
            host.Child = null;
            host.Tag = null;
            return;
        }
        var item = _items[line.Index];
        var selected = Current?.Id == line.Id;
        if (selected && host.Child == EditPane) return;
        if (host.Child == EditPane) Park();
        if (selected)
        {
            Park();
            EditorParking.Child = null;
            host.Child = EditPane;
            host.Tag = line.Id;
            host.SetResourceReference(Border.BorderBrushProperty, "ReaderSun");
            return;
        }
        if (host.Tag is Guid id && id == line.Id && host.Child is not null) return;
        host.Tag = line.Id;
        host.BorderBrush = System.Windows.Media.Brushes.Transparent;
        var page = new StackPanel { IsHitTestVisible = false };
        if (!item.HasContent)
        {
            page.Children.Add(new TextBlock { Style = (Style)FindResource("Quiet"), Text = "空白" + item.KindLabel });
        }
        else
        {
            var parts = NotebookExport.ResearchContents(new ResearchNotebook("", [item])).Skip(1);
            if (item.Citations.Count > 0)
                parts = parts.TakeWhile(p => p.Style != NotebookExport.Format.Section);
            foreach (var part in parts)
            {
                var fragment = part;
                if (part.Style == NotebookExport.Format.Text && part.Text.StartsWith("我的笔记　", StringComparison.Ordinal))
                    fragment = part with { Text = part.Text[5..] };
                if (part.Style == NotebookExport.Format.Grid && part.Text.Count(c => c == '\n') > 12)
                    fragment = part with { Text = string.Join("\n", part.Text.Split('\n').Take(12)) };
                page.Children.Add(new NotebookPreview { Part = fragment, Margin = new Thickness(1,2,1,2) });
                if (fragment != part && part.Style == NotebookExport.Format.Grid)
                    page.Children.Add(new TextBlock { Text = "点此编辑完整表格", Style = (Style)FindResource("Quiet") });
            }
        }
        host.Child = page;
    }

    private void BringLeaf(Border host, double y)
    {
        if (!host.IsLoaded || !MainScroll.IsAncestorOf(host) ||
            FindIn<ScrollViewer>(MainScroll) is not { } scroll) return;
        var top = host.TranslatePoint(new Point(), MainScroll).Y;
        scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset + top - y));
    }

    private static T? FindIn<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var next = VisualTreeHelper.GetChild(parent, i);
            if (next is T found) return found;
            if (FindIn<T>(next) is { } nested) return nested;
        }
        return null;
    }

    private void Leaf_Click(object sender, MouseButtonEventArgs args)
    {
        if (sender is not Border { DataContext: Leaf line } host || line.Id == Current?.Id ||
            args.ChangedButton != MouseButton.Left) return;
        args.Handled = true;
        var top = host.TranslatePoint(new Point(), MainScroll).Y;
        var offset = args.GetPosition(host);
        _scrollRevision++;
        _jumping = true;
        try
        {
            Outline.SelectedIndex = line.Index;
            Outline.ScrollIntoView(Outline.SelectedItem);
            MainScroll.UpdateLayout();
            BringLeaf(host, Math.Clamp(top, -Math.Max(0, host.ActualHeight - 60), MainScroll.ActualHeight * .68));
            var target = Current?.Kind is NoteElement.Section or NoteElement.Subheading ? ItemTitle : Body;
            target.Focus();
            var point = host.TranslatePoint(offset, target);
            var index = target.GetCharacterIndexFromPoint(point, true);
            target.CaretIndex = index >= 0 ? index : target.Text.Length;
        }
        finally { _jumping = false; }
    }

    private void DragClipStart(object sender, MouseButtonEventArgs args)
    {
        _clipDown = args.GetPosition(Material);
        _clipDrag = args.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Material, source) is ListBoxItem { Content: NoteItem item }
            ? item.Id : null;
    }

    private void DragClipMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_clipDrag is not { } id || e.LeftButton != MouseButtonState.Pressed ||
            (e.GetPosition(Material) - _clipDown).Length < 6) return;
        _clipDrag = null;
        if (Mouse.Captured is not null && Material.IsMouseCaptureWithin) Mouse.Capture(null);
        DragDrop.DoDragDrop(Material, new DataObject(_clipFormat, id.ToString()), DragDropEffects.Copy);
    }

    private void Leaf_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not Border host) return;
        e.Handled = true;
        e.Effects = e.Data.GetDataPresent(_clipFormat) ? DragDropEffects.Copy :
            e.Data.GetDataPresent(_dragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        if (e.Effects == DragDropEffects.None) return;
        host.SetResourceReference(Border.BorderBrushProperty, "ReaderAccent");
        var before = e.GetPosition(host).Y < host.ActualHeight * .5;
        host.BorderThickness = before ? new Thickness(2,2,0,0) : new Thickness(2,0,0,2);
    }

    private void Leaf_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is not Border host) return;
        host.BorderThickness = new Thickness(2,0,0,0);
        if (host.Child == EditPane) host.SetResourceReference(Border.BorderBrushProperty, "ReaderSun");
        else host.BorderBrush = System.Windows.Media.Brushes.Transparent;
    }

    private void Leaf_Drop(object sender, DragEventArgs e)
    {
        if (sender is not Border { DataContext: Leaf row } host) return;
        e.Handled = true;
        Leaf_DragLeave(host, e);
        var position = row.Index + (e.GetPosition(host).Y < host.ActualHeight * .5 ? 0 : 1);
        if (e.Data.GetDataPresent(_clipFormat) && Guid.TryParse(e.Data.GetData(_clipFormat) as string, out var clipId))
        {
            var item = Material.Items.OfType<NoteItem>().FirstOrDefault(n => n.Id == clipId);
            if (item is not null)
            {
                OfferMaterials([WithEvidence.IsChecked == true ? item : item with { Context = "" }], position);
            }
        }
        else if (e.Data.GetDataPresent(_dragFormat) && Guid.TryParse(e.Data.GetData(_dragFormat) as string, out var noteId))
        {
            var index = _items.FindIndex(n => n.Id == noteId);
            Move(index, index < position ? position - 1 : position);
        }
    }
}
