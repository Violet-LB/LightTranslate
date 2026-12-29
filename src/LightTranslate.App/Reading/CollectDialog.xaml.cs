using System.Windows;
using System.Windows.Controls;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.App;

internal sealed record MaterialGroup(string Title, NoteItem[] Items) { public override string ToString() => Title; }
internal sealed record Destination(string Title, LibraryItem? Entry) { public override string ToString() => Title; }

public partial class CollectDialog : Window
{
    internal CollectDialog(List<MaterialGroup> options, LibraryItem[] pads)
    {
        InitializeComponent();
        Scope.ItemsSource = options;
        Destinations.ItemsSource = pads.Select(p => new Destination(p.Title, p)).Prepend(new("＋ 新建研究笔记", null)).ToArray();
        Scope.SelectedIndex = 0;
        BookTitle.Text = "新研究笔记";
        Destinations.SelectedIndex = pads.Length > 0 ? 1 : 0;
    }

    internal LibraryItem? Target => (Destinations.SelectedItem as Destination)?.Entry;
    internal NoteItem[] Items => ((MaterialGroup)Scope.SelectedItem).Items.Select(item => Include.IsChecked == true
        ? item : item with { Context = "" }).ToArray();

    private void ScopeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Scope.SelectedItem is not MaterialGroup option) return;
        Hint.Text = option.Items.FirstOrDefault()?.Summary ?? "";
        Include.Visibility = option.Items.Any(i => i.Context.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
    }
    private void SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (BookTitle is not null) BookTitle.Visibility = Target is null ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Confirm_Click(object sender, RoutedEventArgs args) => DialogResult = true;
}
