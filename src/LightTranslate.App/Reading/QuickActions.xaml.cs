using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

/// <summary>只搜索当前窗口可用的命令，不索引本地文件或正文。</summary>
public partial class QuickActions : UserControl
{
    private sealed record Entry(string Title, string Keys, string Keywords, Geometry Icon, Action Invoke);
    private readonly List<Entry> _items = [];
    private IInputElement? _previousFocus;

    public QuickActions() => InitializeComponent();

    internal void Add(string title, string keys, string icon, string aliases, Action action)
        => _items.Add(new Entry(title, keys, aliases, (Geometry)FindResource(icon), action));

    internal void Open()
    {
        _previousFocus = Keyboard.FocusedElement;
        Visibility = Visibility.Visible;
        Query.Clear();
        Filter();
        Query.Focus();
    }

    internal void Dismiss()
    {
        Visibility = Visibility.Collapsed;
        _items.Clear();
        Matches.ItemsSource = null;
        if (_previousFocus is UIElement { IsVisible: true } element) element.Focus();
        _previousFocus = null;
    }

    private void Filter_Changed(object sender, TextChangedEventArgs args)
    {
        if (Matches is not null) Filter();
    }

    private void Filter()
    {
        var tokens = Query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rows = _items.Where(x => tokens.All(t => $"{x.Title} {x.Keys} {x.Keywords}".Contains(t, StringComparison.OrdinalIgnoreCase))).ToArray();
        Matches.ItemsSource = rows;
        Matches.SelectedIndex = rows.Length > 0 ? 0 : -1;
        if (Matches.SelectedItem is { } entry) Matches.ScrollIntoView(entry);
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Run(Entry item)
    {
        Dismiss();
        item.Invoke();
    }

    internal void HandleKey(KeyEventArgs args)
    {
        var count = Matches.Items.Count;
        switch (args.Key)
        {
            case Key.K when Keyboard.Modifiers == ModifierKeys.Control:
            case Key.Escape: Dismiss(); break;
            case Key.Down:
            case Key.Up:
                if (count > 0)
                {
                    Matches.SelectedIndex = (Matches.SelectedIndex + (args.Key == Key.Up ? -1 : 1) + count) % count;
                    Matches.ScrollIntoView(Matches.SelectedItem);
                }
                break;
            case Key.Enter when Query.IsKeyboardFocusWithin || Matches.IsKeyboardFocusWithin:
                if (Matches.SelectedItem is Entry entry) Run(entry);
                break;
            default: return;
        }
        args.Handled = true;
    }

    private void Choose_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Matches, source) is ListBoxItem { DataContext: Entry entry })
        {
            e.Handled = true;
            Run(entry);
        }
    }

    private void Mask_Pressed(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource != sender) return;
        args.Handled = true;
        Dismiss();
    }

    private void Close_Click(object sender, RoutedEventArgs args) => Dismiss();
}
