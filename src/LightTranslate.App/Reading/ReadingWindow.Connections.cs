using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private PaperLinks _connections = new([]);
    private Dictionary<string, ReadingParagraph> _byId = [];
    private ReadingParagraph? _pinned;
    private ReadingEvidence? _peer;
    internal event Action<string, ReadingEvidence>? PeerRequested;
    private ReadingParagraph? _lastSelection;
    private readonly LocalSpeech _speech = new();
    internal event Action<string, ScreenPoint, IReadOnlyList<GlossaryEntry>>? ExcerptRequested;

    private void BuildConnections(PaperLinks connections, string pinnedId)
    {
        _connections = connections;
        foreach (var row in _rows)
            row.ReferenceTools = Show(connections.From(row.Block.Id).Count > 0 || connections.To(row.Block.Id).Count > 0);
        _byId = _rows.ToDictionary(row => row.Block.Id, StringComparer.Ordinal);
        _pinned = _byId.GetValueOrDefault(pinnedId);
        _peer = null;
        _lastSelection = null;
        PinScroll.ScrollToHome();
    }

    private void ShowConnections(ReadingParagraph row)
    {
        Inspector.Related.Children.Clear();
        var extent = _connections.From(row.Block.Id).Concat(_connections.To(row.Block.Id))
            .DistinctBy(link => link.TargetId).Take(8).ToArray();
        Inspector.RelatedPane.Visibility = Show(extent.Length > 0);
        foreach (var link in extent)
        {
            if (!_byId.TryGetValue(link.TargetId, out var target)) continue;
            var summary = link.Definition.Length > 0 ? link.Definition :
                ReadingGuide.Snippet(target.Block.Translation ?? target.Source, length: 54);
            var info = new StackPanel();
            var label = new TextBlock
            {
                Text = link.Label + "  ·  " + target.Reference, FontSize = 12.5,
                FontWeight = FontWeights.SemiBold
            };
            label.SetResourceReference(ForegroundProperty, "ReaderAccent");
            info.Children.Add(label);
            info.Children.Add(new TextBlock
            {
                Text = summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 1),
                LineHeight = 18, MaxHeight = 37, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis
            });
            var button = new Button
            {
                Content = info, Margin = new Thickness(0, 0, 0, 6), ToolTip = "点击固定对读。按住 Alt 悬停可临时预览，R 切换引用。",
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("Bare"), Padding = new Thickness(1,5,2,5)
            };
            button.MouseEnter += (_,_) => { if (Keyboard.Modifiers == ModifierKeys.Alt) PreviewReference(target); };
            button.Click += (_, _) => { HideReference(); Pin(target); };
            Inspector.Related.Children.Add(button);
        }
    }

    private void Pin(ReadingParagraph? target)
    {
        _peer = null;
        _pinned = target;
        PlanSave(false);
        PinScroll.ScrollToHome();
        RenderPin();
        if (target is not null)
            Notify("已固定" + target.Reference + "。可继续读其他段落，用“合并摘录”同时记录两处证据。");
        else Notify("已取消固定。");
    }

    private void RenderPin()
    {
        if (_peer is { } other)
        {
            PinnedPane.Visibility = Visibility.Visible;
            PinIllustration.Block = null;
            PinTitle.Text = $"跨文对读 · {other.Location} · {other.Title}";
            PinTitle.ToolTip = PinTitle.Text;
            PinSource.Role = other.Original.StartsWith('|') ? ReadingRole.Code : ReadingRole.Original;
            PinSource.Text = other.Original;
            PinTranslation.Text = other.Translation;
            PinTranslation.Visibility = Show(other.Translation.Length > 0);
            Pair.IsEnabled = Current is not null && Current.Note?.OtherPaper != other;
            Pair.Content = Pair.IsEnabled ? "合并摘录" : "已合并";
            GoToPin.Visibility = Show(FindSource(other) is not null);
            return;
        }
        PinTitle.ToolTip = null;
        Pair.Content = "合并摘录";
        GoToPin.Visibility = Visibility.Visible;
        if (_pinned is not { } row)
        {
            PinIllustration.Block = null;
            PinnedPane.Visibility = Visibility.Collapsed;
            PinSource.Text = PinTranslation.Text = "";
            return;
        }
        PinnedPane.Visibility = Visibility.Visible;
        PinTitle.Text = "对读  ·  " + row.Reference + "  ·  " + row.Label;
        var figure = RelatedIllustration(row);
        PinIllustration.Block = figure?.Block;
        var table = figure?.Block.Kind == DocumentBlockKind.Table && figure.Block.Text.StartsWith('|');
        PinSource.Role = row.SourceRole == ReadingRole.Code || table ? ReadingRole.Code : ReadingRole.Original;
        PinSource.Text = table ? figure!.Source : row.Source;
        PinTranslation.Text = row.Block.Translation ?? "";
        PinTranslation.Visibility = Show(row.HasTranslation);
        Pair.IsEnabled = row != Current;
    }

    private ReadingParagraph? RelatedIllustration(ReadingParagraph row)
    {
        var block = row.Block;
        var kind = block.Kind switch
        {
            DocumentBlockKind.FigureCaption => DocumentBlockKind.Figure,
            DocumentBlockKind.TableCaption => DocumentBlockKind.Table,
            _ => block.Kind
        };
        if (kind is not (DocumentBlockKind.Figure or DocumentBlockKind.Table)) return null;
        if (block.Kind == kind) return row;
        if (_snapshot?.Layout.Kind == DocumentKind.Markdown)
            return _rows.FirstOrDefault(r => r.Block.Kind == kind && Math.Abs(r.Anchor.Index - row.Anchor.Index) == 1);
        return _rows.Where(r => r.Block.Kind == kind && r.Block.PageNumber == block.PageNumber &&
                Math.Min(r.Block.Rect.Right, block.Rect.Right) > Math.Max(r.Block.Rect.Left, block.Rect.Left))
            .Select(r => (Row: r, Gap: Math.Max(0, Math.Max(r.Block.Rect.Top - block.Rect.Bottom,
                block.Rect.Top - r.Block.Rect.Bottom))))
            .Where(item => item.Gap < 68).OrderBy(item => item.Gap)
            .ThenByDescending(item => item.Row.Block.Rect.Area).FirstOrDefault().Row;
    }

    internal async Task<BitmapSource?> LoadIllustrationAsync(DocumentBlock block, CancellationToken token)
    {
        if (_snapshot is not { } state || !_byId.ContainsKey(block.Id)) return null;
        var layout = state.Layout;
        if (layout.Kind == DocumentKind.Markdown)
        {
            if (block.Kind != DocumentBlockKind.Figure || layout.SourcePath.Length == 0) return null;
            var directory = Path.GetDirectoryName(layout.SourcePath) ?? "";
            return await Task.Run(() => ReadingIllustration.ReadFigure(directory, block.Text), token);
        }
        if (!_pdfAvailable || block.Rect.IsEmpty || (block.Text.Length > 0 &&
            block.Kind == DocumentBlockKind.Figure && block.Rect.Height < 20)) return null;
        var page = layout.Pages.FirstOrDefault(p => p.PageNumber == block.PageNumber);
        if (page is null || Math.Max(page.Width, page.Height) > 5500) return null;
        var scale = Math.Min(2.4, 2950 / Math.Max(1, Math.Max(page.Width, page.Height)));
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var pixels = _services.Renderer.RenderPage(layout.SourcePath, layout.Kind, block.PageNumber, scale);
            token.ThrowIfCancellationRequested();
            return ReadingIllustration.Region(pixels, block);
        }, token);
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string value }) return;
        if (_peer is { } peer)
        {
            if (value == "Clear") Pin(null);
            else if (value == "Jump" && FindSource(peer) is { } original)
            {
                original.ShowHome(false);
                original.Jump(original._byId[peer.BlockId]);
                if (original.WindowState == WindowState.Minimized) original.WindowState = WindowState.Normal;
                original.Activate();
            }
            else if (value == "Pair")
            {
                ShowInspector();
                Inspector.AddNote(otherPaper: peer);
                RenderPin();
                Notify("两篇的原文、译文和出处已加入这条摘录。可保存或导出为 Markdown。");
            }
            return;
        }
        if (_pinned is null) return;
        if (value == "Clear") Pin(null);
        if (value == "Jump") Jump(_pinned);
        if (value == "Pair" && _pinned != Current && Current is { } current)
        {
            ShowInspector();
            Inspector.AddNote(related: _pinned.Block.Id);
            Notify($"{current.Reference}和{_pinned.Reference}已合并为一条摘录。导出笔记时将附上两处出处。");
        }
    }

    private static IEnumerable<ReadingWindow> OpenPapers() =>
        System.Windows.Application.Current.Windows.OfType<ReadingWindow>()
            .Where(w => !w._closing && w.HasDocument);

    private ReadingWindow? FindSource(ReadingEvidence peer) =>
        OpenPapers().FirstOrDefault(w => w != this &&
            w._byId.TryGetValue(peer.BlockId, out var original) &&
            w.DocDisplayName == peer.Title && Path.GetFileName(w.SourcePath) == peer.FileName &&
            original.Source == peer.Original);

    private string DocDisplayName => _snapshot?.IsExample == true
        ? "教学示例 · " + _snapshot.Layout.Title : Home.IsVisible ? _snapshot?.Layout.Title ?? "" : DocTitle.Text;

    internal ReadingEvidence? SelectedEvidence()
    {
        if (_snapshot is null || Current is not { } selected || selected.Block.Text.Length == 0) return null;
        return new ReadingEvidence(DocDisplayName, Path.GetFileName(SourcePath), selected.Block.Id,
            selected.Anchor.Index + 1, _snapshot.Layout.Kind == DocumentKind.Pdf ? selected.Anchor.Page : 0,
            selected.Source, selected.Block.Translation ?? "", selected.IsRevised);
    }

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        Peers.Children.Clear();
        ChoosePeer.IsEnabled = SelectedEvidence() is not null;
        ChoosePeer.Content = ChoosePeer.IsEnabled ? "选择第二篇文档" : "请先选中一段文字或图注";
        foreach (var window in OpenPapers().Where(w => w != this))
        {
            if (window.SelectedEvidence() is not { } evidence) continue;
            var button = new Button
            {
                Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 5, 0, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock
                {
                    Text = ReadingGuide.Snippet(evidence.Title, length: 36) + "  ·  " + evidence.Location +
                        "\n" + ReadingGuide.Snippet(evidence.Original, length: 66),
                    TextWrapping = TextWrapping.Wrap, LineHeight = 20
                }
            };
            button.Click += (_, _) =>
            {
                ComparePopup.IsOpen = false;
                ShowPeer(evidence);
            };
            Peers.Children.Add(button);
        }
        PeerHint.Visibility = Show(Peers.Children.Count > 0);
        ComparePopup.IsOpen = true;
    }

    private void ChoosePeer_Click(object sender, RoutedEventArgs e)
    {
        ComparePopup.IsOpen = false;
        if (Busy || SelectedEvidence() is not { } evidence) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "跨文对读 · 在新窗口打开第二篇",
            Filter = "论文或研读文件|*.pdf;*.md;*.markdown;*.qyread",
            CheckFileExists = true, AddToRecent = false
        };
        if (dialog.ShowDialog(this) == true) PeerRequested?.Invoke(dialog.FileName, evidence);
    }

    internal async Task OpenCompanionAsync(string path, ReadingEvidence evidence)
    {
        await OpenAsync(path);
        if (HasDocument && !_closing) ShowPeer(evidence);
    }

    internal void ShowPeer(ReadingEvidence evidence)
    {
        _pinned = null;
        _peer = evidence;
        PinScroll.ScrollToHome();
        RenderPin();
        Notify("另一篇的选段仅在上方对读。翻译、提问不会发送它，合并摘录后才会保存。");
    }

    private void Selection_End(object sender, MouseButtonEventArgs e)
    {
        if (sender is MathTextView view) view.PreviewMouseLeftButtonUp -= Selection_End;
        Dispatcher.BeginInvoke(RefreshSelection, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void RefreshSelection()
    {
        if (_closing || _sync || Current is not { } row || _selection.Length == 0)
        {
            SelectionBar.Visibility = Visibility.Collapsed;
            return;
        }
        _lastSelection = row;
        SelectedQuote.Text = ReadingGuide.Snippet(_selection);
        TranslateSelection.Visibility = Show(!LocalOnly && ExcerptRequested is not null &&
            row.CanTranslate && _selection.Length <= Core.Text.SelectionTextPolicy.MaximumTranslationLength);
        var exact = row.Block.Text.Contains(_selection, StringComparison.Ordinal);
        NoteSelection.Visibility = Show(exact);
        DefineSelection.Visibility = Show(exact && _selection.Length <= 96 && !_selection.Any(char.IsControl));
        AskSelection.Visibility = Show(!LocalOnly && row.CanTranslate && _selection.Length <= 350);
        SelectionBar.Visibility = Visibility.Visible;
    }

    private void Selection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string action } || _lastSelection != Current ||
            Current is not { } row || _selection.Length == 0) return;
        var selected = _selection;
        SelectionBar.Visibility = Visibility.Collapsed;
        switch (action)
        {
            case "Translate":
                if (LocalOnly || !row.CanTranslate) return;
                var cursor = System.Windows.Forms.Cursor.Position;
                var active = _terms.ToList();
                if (!active.Any(t => t.Source.Equals(selected, StringComparison.OrdinalIgnoreCase)))
                {
                    var definition = _connections.From(row.Block.Id)
                        .FirstOrDefault(t => t.Label.Equals(selected, StringComparison.Ordinal) && t.Definition.Length > 0);
                    var gloss = Core.Translation.SelectionGloss.Lookup(selected, row.Source);
                    var meaning = definition?.Definition ?? gloss?.Meaning;
                    if (meaning is not null && GlossaryEntry.TryCreate(selected, meaning, out var term)) active.Add(term!);
                }
                ExcerptRequested?.Invoke(selected, new ScreenPoint(cursor.X, cursor.Y), active);
                break;
            case "Speak":
                Notify(_speech.Speak(selected) ? "本机朗读中 · Esc 停止。" : "此电脑没有可用的语音。");
                break;
            case "Search":
                ShowNavigation();
                FilterAll.IsChecked = true;
                Search.Text = ReadingGuide.Snippet(selected, length: 145).TrimEnd('…');
                RunSearch();
                break;
            case "Term":
                ShowInspector();
                Inspector.TermsTab.IsChecked = true;
                Inspector.SourceTerm.Text = selected;
                Inspector.TargetTerm.Text = _terms.FirstOrDefault(t =>
                    t.Source.Equals(selected,StringComparison.OrdinalIgnoreCase))?.Target ?? "";
                Inspector.TargetTerm.Focus();
                break;
            case "Ask":
                ShowInspector();
                Inspector.QuestionTab.IsChecked = true;
                Inspector.Question.Text = $"“{selected}”在这段话中是什么意思？请根据原文解释。";
                Inspector.Question.Focus();
                break;
            case "Note":
                ShowInspector();
                Inspector.AddNote(excerpt: selected);
                RefreshInspector();
                Notify("原句已摘录。导出时会单独标明原句和所在段落译文。");
                break;
        }
    }
}
