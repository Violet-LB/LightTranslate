using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Selection;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using ListBox = System.Windows.Controls.ListBox;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private ScrollViewer? _viewport;
    private DispatcherTimer? _scrollTimer;
    private int _jumpRevision;
    private long _lastWheel;
    private void RefreshCounts()
    {
        PageNotes.Feishu.IsEnabled = !Busy && HasNotes;
        Ruler.UpdateMarks();
        var notes = _rows.Count(r => r.Note is not null);
        var noteTotal = notes + PageNotes.Annotations.Count;
        FilterNotes.Content = noteTotal > 0 ? $"笔记 {noteTotal}" : "笔记";
        FilterNotes.ToolTip = "查看摘录、选文和原页笔记，可按记号、颜色或图注查找";
        Margins.SetNoteCount(noteTotal);
        CountData.Text = _rows.Count(r => r.Anchor.HasData).ToString();
        CountFigures.Text = _rows.Count(r => r.Anchor.IsFigure).ToString();
        CountLimitations.Text = _rows.Count(r => r.Anchor.IsLimitation).ToString();
        CountReview.Text = _rows.Count(r => r.HasProblem).ToString();
        var marked = _rows.Count(r => r.Flagged);
        CountManual.Text = marked.ToString();
        FilterManual.Visibility = Show(marked > 0);
        if (marked == 0 && _filter == ReadingFilter.Flagged) FilterAll.IsChecked = true;
        ExportNotes.IsEnabled = PageNotes.Export.IsEnabled = !Busy && HasNotes;
        var count = notes + PageNotes.Annotations.Count;
        ExportNotes.Content = FilteringNotes ? $"导出筛选  ·  {_matches.Length}" :
            count > 0 ? $"导出笔记  ·  {count}" : "导出笔记";
        PageNotesButton.Content = $"原页笔记  ·  {PageNotes.Annotations.Count}";
    }

    private void RefreshLinks()
    {
        if (_snapshot is null) return;
        var old = _sync;
        _sync = true;
        var query = _searchText;
        var links = new List<ReaderLink>();
        foreach (var row in _rows)
        {
            var block = row.Block;
            var a = row.Anchor;
            if (_filter == ReadingFilter.Notes && !MatchesNoteFilter(row.Note?.Markup)) continue;
            if (!ReadingGuide.Matches(_filter, block, a, row.Review, row.Note, row.Flagged) &&
                !(_filter == ReadingFilter.Review && row.HasProblem)) continue;
            var text = _filter == ReadingFilter.Notes && !string.IsNullOrWhiteSpace(row.Note?.Comment)
                ? row.Note.Comment : row.HasTranslation ? block.Translation! : row.Source;
            var highlight = query;
            if (_valueSearch && query.Length > 0)
            {
                var sourceHit = row.Review.SourceNumbers.Contains(query) ? row.Highlight : "";
                highlight = sourceHit.Length > 0 ? sourceHit : row.TranslationHighlight;
                if (highlight.Length == 0) continue;
                text = sourceHit.Length > 0 ? block.Text : block.Translation ?? "";
            }
            else if (query.Length > 0)
            {
                var found = ReadingGuide.FindText(block, row.Note, query);
                if (found is null) continue;
                text = found;
            }
            var type = _filter switch
            {
                ReadingFilter.Notes => row.Note?.Category ?? "",
                ReadingFilter.Review => row.Status,
                ReadingFilter.Outline => "",
                _ => row.Label
            };
            if (_filter == ReadingFilter.Outline && query.Length == 0)
            {
                if (row.Block.Kind == DocumentBlockKind.Abstract) text = "摘要　Abstract";
                else if (row.Block.Kind == DocumentBlockKind.Keywords) text = "关键词　Index terms";
                else if (row.Block.Kind == DocumentBlockKind.Title) type = "标题";
            }
            if (row.Flagged) type = type.Length == 0 ? "已标记" : "已标记 · " + type;
            if (_filter == ReadingFilter.Notes && row.Note?.Markup is { } mark)
                type = MarginNoteTools.Symbol(mark.Symbol) + type + (mark.Pictures.Count > 0 ? $" · {mark.Pictures.Count} 图" : "");
            var (snippet, math) = LinkPreview(text, highlight);
            links.Add(new ReaderLink(row, row.Reference, type, snippet)
            {
                Color = row.Note?.Markup?.Color ?? MarginColor.Auto,
                MathPreview = math
            });
        }
        NoteFilter.Visibility = Show(_filter == ReadingFilter.Notes);
        SearchHint.Text = _filter == ReadingFilter.Notes ? "笔记、图注或记号" : "检索全文    Ctrl+F";
        if (_filter == ReadingFilter.Notes)
        {
            AddPageLinks(links, query);
            _matches = links.OrderBy(n => n.Row.Anchor.Page).ThenBy(n => n.Top).ToArray();
        }
        else _matches = links.ToArray();
        Links.ItemsSource = _matches;
        var totalNotes = _rows.Count(r => r.Note != null) + PageNotes.Annotations.Count;
        ExportNotes.Content = FilteringNotes ? $"导出筛选  ·  {_matches.Length}" :
            totalNotes > 0 ? $"导出笔记  ·  {totalNotes}" : "导出笔记";
        var label = _filter switch
        {
            ReadingFilter.Outline => "章节",
            ReadingFilter.Data or ReadingFilter.Limitations => "本地规则匹配",
            ReadingFilter.Figures => "图表与图注",
            ReadingFilter.Flagged => "手动标记",
            ReadingFilter.Review => "数值、术语或请求异常",
            ReadingFilter.Notes => "本文笔记",
            _ => _valueSearch ? "数值或引文匹配" : query.Length > 0 ? "匹配段落" : "全部段落"
        };
        ResultsLabel.Text = $"{label} · {_matches.Length}";
        EmptyLinks.Text = _matches.Length > 0 ? "" :
            query.Length > 0 ? "没有匹配的内容，请换个关键词或选择“全文”。" :
            _filter switch
            {
                ReadingFilter.Outline => "未识别出章节。可在“全文”按段落定位。",
                ReadingFilter.Notes => NoteFilter.SelectedIndex > 0 ? "没有这类笔记，可切换为全部笔记。" :
                    "在页边粘图、给选文着色，或按 Ctrl+D 摘录一段。",
                ReadingFilter.Review => "暂无差异。此处只列出已译段落的局部差异及请求失败。",
                _ => "没有识别到相关段落。可尝试全文搜索。"
            };
        _sync = old;
        SelectLink(false);
    }

    private void SelectLink(bool scroll)
    {
        if (_sync || Current is not { } current) return;
        _sync = true;
        var area = SelectedRegion?.Id;
        var link = _matches.FirstOrDefault(m => m.AreaId == null && m.Row == current);
        if (_filter == ReadingFilter.Notes && area != null)
            link = _matches.FirstOrDefault(m => m.AreaId == area);
        if (link is null && _filter == ReadingFilter.Outline && _searchText.Length == 0)
            link = _matches.FirstOrDefault(m => m.Row.Block.Id == current.Anchor.SectionId);
        Links.SelectedItem = link;
        if (scroll && link is not null) Links.ScrollIntoView(link);
        _sync = false;
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (_sync || _snapshot is null || sender is not RadioButton { Tag: string filter }) return;
        if (!Enum.TryParse<ReadingFilter>(filter, out _filter)) return;
        if (Navigation.ActualHeight < 610) LocationGroup.IsExpanded = false;
        RefreshLinks();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        _valueSearch = false;
        SearchHint.Visibility = Show(Search.Text.Length == 0);
        ClearSearch.Visibility = Show(Search.Text.Length > 0);
        if (_sync || _snapshot is null) return;
        if (_searchText.Length == 0 && Search.Text.Length > 0 && _filter != ReadingFilter.Notes) FilterAll.IsChecked = true;
        _findTimer.Stop();
        _findTimer.Start();
    }

    private void RunSearch()
    {
        _findTimer.Stop();
        _searchText = Search.Text.Trim();
        RefreshDisplay();
        RefreshLinks();
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Search.Clear();
            RunSearch();
            Paragraphs.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (_findTimer.IsEnabled) RunSearch();
            FindNext(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
        }
    }

    private void FindNext(int step)
    {
        if (_matches.Length == 0) return;
        var i = Links.SelectedIndex;
        if (i < 0) i = step > 0 ? -1 : 0;
        JumpLink(_matches[(i + step + _matches.Length) % _matches.Length]);
        SelectLink(true);
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        RunSearch();
    }

    private void Links_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_sync && Links.SelectedItem is ReaderLink link) JumpLink(link);
    }

    private void Link_Pressed(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Links, source) is ListBoxItem { IsSelected: true, DataContext: ReaderLink link })
            JumpLink(link);
    }

    private void Paragraph_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_sync || e.OriginalSource != Paragraphs || _closing) return;
        HideReference();
        if (_marginMode && !_marginSelecting) ClearRegion();
        _selection = "";
        SelectionBar.Visibility = Visibility.Collapsed;
        RefreshSelected();
        SelectLink(true);
    }

    private void Paragraph_Pressed(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReadingParagraph row })
        {
            Paragraphs.SelectedItem = row;
            if (Keyboard.Modifiers == ModifierKeys.Alt && e.ChangedButton == MouseButton.Left)
            {
                e.Handled = true;
                PreviewReference();
            }
        }
    }

    private void ReadingText_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not MathTextView view) return;
        view.FormulaCopyRequested -= CopyFormula;
        view.FormulaCopyRequested += CopyFormula;
        view.SelectionCopyRequested -= CopyMathSelection;
        view.SelectionCopyRequested += CopyMathSelection;
        view.SelectionChanged -= TextSelection_Changed;
        view.SelectionChanged += TextSelection_Changed;
    }

    private void TextSelection_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not MathTextView view || view.DataContext != Current) return;
        _selection = view.SelectedSource.Trim();
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            view.PreviewMouseLeftButtonUp -= Selection_End;
            view.PreviewMouseLeftButtonUp += Selection_End;
        }
        else RefreshSelection();
    }

    private void Jump(ReadingParagraph? row, bool remember = true)
    {
        if (row is null) return;
        if (remember && Current is { } previous && row != previous)
        {
            _back.Push(CapturePlace(previous));
            _forward.Clear();
        }
        if (_searchText.Length > 0 && row.HasTranslation && _mode != DocumentViewMode.SideBySide)
        {
            var sourceHit = row.Highlight.Length > 0 && row.Source.Contains(row.Highlight, StringComparison.OrdinalIgnoreCase);
            var targetHit = row.TranslationHighlight.Length > 0 &&
                row.Block.Translation!.Contains(row.TranslationHighlight, StringComparison.OrdinalIgnoreCase);
            if ((_mode == DocumentViewMode.SourceOnly && !sourceHit && targetHit) ||
                (_mode == DocumentViewMode.TranslationOnly && sourceHit && !targetHit)) BothModes.IsChecked = true;
        }
        Paragraphs.SelectedItem = row;
        if(_marginMode) DrawMarginPage(true); else Reveal(row);
        UpdateHistory();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        MoveHistory(_back,_forward);
    }

    private void Step_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value })
        {
            var change=int.Parse(value,CultureInfo.InvariantCulture);
            if(_marginMode) MarginPage(Margins.CurrentPage+change);
            else Step(change);
        }
    }

    private void Step(int direction)
    {
        var index = Paragraphs.SelectedIndex + direction;
        if (index >= 0 && index < _rows.Count) { _forward.Clear(); Jump(_rows[index], false); }
    }

    private void RefreshSelected()
    {
        if (Current is not { } row || _snapshot is null) return;
        PlanSave(false);
        if (_writing) return;
        if (_marginMode) { DrawMarginPage(false); UpdateHistory(); return; }
        Prev.Visibility = Next.Visibility = Visibility.Visible;
        UpdateHistory();
        Prev.IsEnabled = row.Anchor.Index > 0;
        Next.IsEnabled = row.Anchor.Index + 1 < _rows.Count;
        Ruler.SelectParagraph(row.Anchor.Index);
        ReadPosition.Text = $"{row.Reference} / {_rows.Count}";
        if (_peek && _pdfAvailable && !_writing) PagePreview.Select(_services.Renderer, _snapshot.Layout, row.Block);
        RefreshInspector();
    }

    private void RefreshInspector()
    {
        if (_sync || Current is not { } row) return;
        Inspector.Display(row, _terms, _services.Options().Model, Busy, _asking == row);
        Inspector.Proofread.ToolTip = $"交给 {_services.Assistant.Reviewer.Model} 核对本段原译文及命中术语，额外请求一次。";
        ShowConnections(row);
        RenderPin();
    }

    private void Row_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string action, DataContext: ReadingParagraph row }) return;
        Paragraphs.SelectedItem = row;
        if (action == "Flag") { MarkCurrent(); return; }
        if (action == "Related") { PreviewReference(); return; }
        InspectorAction(action);
    }

    private static T? VisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T wanted) return wanted;
            if (VisualChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private void Reveal(ReadingParagraph row, double? fraction = null)
    {
        var revision = ++_jumpRevision;
        Paragraphs.ScrollIntoView(row);
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing || revision != _jumpRevision || !_byId.TryGetValue(row.Block.Id, out var indexed) || indexed != row) return;
            Paragraphs.UpdateLayout();
            _viewport ??= VisualChild<ScrollViewer>(Paragraphs);
            if (_viewport is not { } viewport ||
                Paragraphs.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem container) return;
            var top = container.TranslatePoint(new System.Windows.Point(), viewport).Y;
            var anchor = fraction is { } relative
                ? -relative * container.ActualHeight : Math.Min(72, viewport.ViewportHeight * 0.12);
            viewport.ScrollToVerticalOffset(Math.Max(0, viewport.VerticalOffset + top - anchor));
        }, DispatcherPriority.Loaded);
    }

    internal void IllustrationReady(ReadingIllustration image, DocumentBlock block)
    {
        if (image == PinIllustration || image == ReferenceImage || Current is not { } current || current.Block.Id != block.Id ||
            Environment.TickCount64 - _lastWheel < 220 ||
            image.TranslatePoint(new System.Windows.Point(), Paragraphs).Y < Paragraphs.ActualHeight * 0.55) return;
        Reveal(current);
    }

    private (ReadingParagraph? Row, double Fraction) ViewAnchor()
    {
        if (!Paragraphs.IsVisible || _rows.Count == 0) return (Current, 0);
        _viewport ??= VisualChild<ScrollViewer>(Paragraphs);
        if (_viewport is not { } viewport || VisualChild<VirtualizingStackPanel>(Paragraphs) is not { } panel)
            return (Current, 0);
        foreach (var item in panel.Children.OfType<ListBoxItem>())
        {
            if (item.DataContext is not ReadingParagraph entry || item.ActualHeight < 1) continue;
            var y = item.TranslatePoint(new System.Windows.Point(), viewport).Y;
            if (y + item.ActualHeight <= 1) continue;
            return (entry, Math.Clamp(-y / item.ActualHeight, 0, 1));
        }
        return (Current, 0);
    }

    private void Reading_Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 || _sync || _closing || _rows.Count == 0 ||
            e.OriginalSource is not ScrollViewer { TemplatedParent: ListBox }) return;
        PlanSave(false);
        if (_scrollTimer is null)
        {
            _scrollTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(155) };
            _scrollTimer.Tick += (_, _) =>
            {
                _scrollTimer.Stop();
                if (Current is not { } current || !Paragraphs.IsVisible ||
                    Inspector.IsKeyboardFocusWithin || SelectionBar.IsVisible || _loading) return;
                if (Paragraphs.ItemContainerGenerator.ContainerFromItem(current) is ListBoxItem item)
                {
                    var top = item.TranslatePoint(new System.Windows.Point(), Paragraphs).Y;
                    if (top < Paragraphs.ActualHeight - 12 && top + item.ActualHeight > 10) return;
                }
                if (ViewAnchor().Row is { } first) Paragraphs.SelectedItem = first;
            };
        }
        _scrollTimer.Stop();
        _scrollTimer.Start();
    }

    private void Paragraphs_Wheel(object sender, MouseWheelEventArgs e)
    {
        _lastWheel = Environment.TickCount64;
        _jumpRevision++;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Scale(Math.Sign(e.Delta));
        else
        {
            _viewport ??= VisualChild<ScrollViewer>(Paragraphs);
            if (_viewport is null) return;
            _viewport.ScrollToVerticalOffset(_viewport.VerticalOffset - e.Delta * 0.78);
        }
        e.Handled = true;
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (Methods.IsOpen) { Methods.HandleKey(e); return; }
        if (e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None && !Home.IsVisible && !Actions.IsVisible)
        {
            e.Handled = true;
            await OpenMethodAsync();
            return;
        }
        if (PictureDetail.IsOpen && !(e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control))
        { PictureDetail.HandleKey(e); return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        var alt = Keyboard.Modifiers == ModifierKeys.Alt;
        if (Actions.Visibility == Visibility.Visible)
        {
            Actions.HandleKey(e);
            return;
        }
        if (key == Key.F1) { e.Handled = true; ReadingGuideWindow.Open(this, _writing ? 1 : 0); return; }
        if (control && key == Key.K && !Busy)
        {
            e.Handled = true;
            ShowActions();
            return;
        }
        if (key == Key.Escape && _speech.IsSpeaking)
        {
            _speech.Stop();
            e.Handled = true;
            return;
        }
        if (key == Key.Escape && (ScopePopup.IsOpen || ExportPopup.IsOpen || ComparePopup.IsOpen || AppearancePopup.IsOpen))
        {
            ScopePopup.IsOpen = ExportPopup.IsOpen = ComparePopup.IsOpen = AppearancePopup.IsOpen = false;
            e.Handled = true;
            return;
        }
        if (_loading)
        {
            if (key == Key.Escape) _task?.Cancel();
            e.Handled = true;
            return;
        }
        if (PaperTextKey(key,Keyboard.Modifiers)) { e.Handled=true;return; }
        if (key==Key.Escape && Keyboard.Modifiers==ModifierKeys.None &&
            (_translating || _asking!=null || _proofreading) &&
            Keyboard.FocusedElement is not TextBoxBase { IsReadOnly:false })
        {
            e.Handled=true;
            _task?.Cancel();
            return;
        }
        if (MarginKey(key,Keyboard.Modifiers)) { e.Handled=true;return; }
        if (!Home.IsVisible && !Busy && DeskKey(key, Keyboard.Modifiers))
        { e.Handled = true; return; }
        if (Library is not null && control && key == Key.L && !Busy)
        {
            e.Handled = true;
            await ShowShelfAsync(false);
            return;
        }
        if (_snapshot is not null && Home.Visibility != Visibility.Visible && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S)
        {
            e.Handled = true;
            await SaveAsync(true);
            return;
        }
        if (control && key == Key.O && !Busy)
        {
            e.Handled = true;
            await PickFileAsync();
            return;
        }
        if (Home.Visibility == Visibility.Visible)
        {
            if (Home.Shelf.IsVisible)
            {
                if (control && key == Key.F) { e.Handled = true; Home.Shelf.Query.Focus(); Home.Shelf.Query.SelectAll(); }
                if (key == Key.Escape && Home.Shelf.Query.Text.Length == 0)
                {
                    e.Handled = true;
                    Home.SetPage("Home");
                }
                return;
            }
            if (control && key == Key.Enter && Home.TranslateButton.IsEnabled)
            {
                e.Handled = true;
                HomeAction(LocalOnly ? "Read" : "Translate");
            }
            return;
        }
        if (key == Key.J && Library is not null && !Busy &&
            (control || Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        { e.Handled = true; await ChoosePadAsync(!control); return; }
        if (_originalOnly && key is Key.PageDown or Key.PageUp or Key.Escape)
        {
            e.Handled = true;
            if (key == Key.Escape) ReturnReader();
            else PagePreview.StepBy(key == Key.PageDown ? 1 : -1);
            return;
        }
        if (key == Key.P && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && _pdfAvailable)
        {
            e.Handled = true;
            if (_originalOnly) ReturnReader(); else ShowOriginal();
            return;
        }
        if (key == Key.Escape && _writing && PageNotes.EndCrop())
        {
            e.Handled = true;
            Notify("已取消重裁。");
            return;
        }
        if (key == Key.E && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            await ChooseOutputAsync("Feishu");
            return;
        }
        if (_writing && control && key == Key.F)
        {
            e.Handled = true;
            PageNotes.ShowIndex();
            return;
        }
        if (_writing && key != Key.Escape && !(control && key is Key.S or Key.M)) return;
        if (control && key == Key.M && _snapshot?.Layout.Kind == DocumentKind.Pdf)
            SetWriting(!_writing);
        else if (key == Key.Escape && _writing) SetWriting(false);
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.O)
            ChoosePeer_Click(this, e);
        else if (control && key == Key.F)
        {
            ShowNavigation();
            Search.Focus();
            Search.SelectAll();
        }
        else if (control && key == Key.S) { e.Handled = true; await SaveAsync(); }
        else if (control && key == Key.D) InspectorAction("Note");
        else if (control && key == Key.P) Peek_Click(this, e);
        else if (key == Key.F11 || (key == Key.Escape && _focus)) Focus_Click(this, e);
        else if (key == Key.F3) FindNext(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        else if (alt && key == Key.Left) Back_Click(this, e);
        else if (alt && key == Key.Right) Forward_Click(this, e);
        else if (alt && key is Key.Up or Key.Down) Step(key == Key.Up ? -1 : 1);
        else if (control && key == Key.Enter && Inspector.Question.IsKeyboardFocusWithin) InspectorAction("Ask");
        else if (control && key == Key.Enter && Inspector.Draft.IsKeyboardFocusWithin) InspectorAction("Apply");
        else if (Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false }) return;
        else if (control && key == Key.Enter) InspectorAction("Translate");
        else if (control && key is Key.Add or Key.OemPlus) Scale(1);
        else if (control && key is Key.Subtract or Key.OemMinus) Scale(-1);
        else if (control && key == Key.D0) Scale(0);
        else return;
        e.Handled = true;
    }

    private void CopyFormula(string text) => Copy(text, "已复制 LaTeX 源码。");
    private void CopyMathSelection(string text) => Copy(text, "已复制选文，公式保留 LaTeX 源码。");

    private async void Copy(string text, string message)
    {
        var document = _snapshot;
        var range = Margins.TextSelection;
        bool Current() => !_closing && IsVisible && ReferenceEquals(_snapshot, document) &&
            (range == null || ReferenceEquals(Margins.TextSelection, range));
        var result = await PlainTextCopy.WriteAsync(text, Current, _services.CopyText);
        if (result == ClipboardWriteResult.Superseded || !Current()) return;
        if (result == ClipboardWriteResult.Written) Notify(message);
        else Notify(PlainTextCopy.Message(result), true);
    }
}
