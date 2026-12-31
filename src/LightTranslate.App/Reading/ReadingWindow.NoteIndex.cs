using System.Windows;
using System.Windows.Controls;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private sealed record NoteChoice(string Title, MarginSymbol Symbol = MarginSymbol.None,
        MarginColor Color = MarginColor.Auto, bool Images = false)
    {
        public Visibility ShowColor => Show(Color != MarginColor.Auto);
        public System.Windows.Media.Brush Tint => new System.Windows.Media.SolidColorBrush(MarginNoteTools.Tone(Color));
    }

    private void PrepareNoteFilter()
    {
        var choices = new List<NoteChoice>
        {
            new("全部笔记"), new("含配图或手写", Images: true)
        };
        choices.AddRange(Enum.GetValues<MarginSymbol>().Skip(1).Select(s =>
            new NoteChoice(MarginNoteTools.Symbol(s) + " " + MarginMarkup.Label(s), Symbol: s)));
        choices.AddRange(Enum.GetValues<MarginColor>().Skip(1).Select(c =>
            new NoteChoice(MarginMarkup.Label(c), Color: c)));
        NoteFilter.ItemsSource = choices;
        NoteFilter.SelectedIndex = 0;
    }

    private void Navigation_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (LocationGroup == null || args.NewSize.Height <= 0) return;
        if (args.NewSize.Height < 610 && (args.PreviousSize.Height >= 610 || args.PreviousSize.Height == 0))
            LocationGroup.IsExpanded = false;
        if (args.NewSize.Height >= 630 && args.PreviousSize.Height < 630) LocationGroup.IsExpanded = true;
    }

    private void ShowNoteIndex()
    {
        if (Busy || _snapshot == null || Home.IsVisible) return;
        ShowNavigation();
        if (Navigation.ActualHeight < 610) LocationGroup.IsExpanded = false;
        Search.Clear();
        _valueSearch = false;
        NoteFilter.SelectedIndex = 0;
        FilterNotes.IsChecked = true;
        RunSearch();
        SelectLink(true);
    }

    private void NoteFilter_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (!_sync && _snapshot != null && _filter == ReadingFilter.Notes) RefreshLinks();
    }

    private bool FilteringNotes => _filter == ReadingFilter.Notes && (NoteFilter.SelectedIndex > 0 || _searchText.Length > 0);

    internal NotebookExportWindow NoteExportPreview(ReadingSnapshot snapshot, bool pageFilter)
    {
        if (FilteringNotes && !pageFilter && Navigation.IsVisible)
        {
            var ids = _matches.Where(m => m.AreaId != null).Select(m => m.AreaId!.Value).ToHashSet();
            var rows = _matches.Where(m => m.AreaId == null).Select(m => m.Row.Block.Id).ToHashSet();
            return new(snapshot, SelectedRegion, snapshot.Annotations.Where(n => ids.Contains(n.Id)).ToArray(),
                true, snapshot.Notes.Where(n => rows.Contains(n.BlockId)).ToArray());
        }
        return new(snapshot, SelectedRegion ?? PageNotes.Active, PageNotes.Filtered, pageFilter);
    }

    private bool MatchesNoteFilter(MarginMarkup? markup, bool hasImage = false)
    {
        if (NoteFilter.SelectedItem is not NoteChoice selected) return true;
        if (selected.Images) return hasImage || markup?.Pictures.Count > 0;
        if (selected.Symbol != MarginSymbol.None) return markup?.Symbol == selected.Symbol;
        return selected.Color == MarginColor.Auto || selected.Color == markup?.Color;
    }

    private void AddPageLinks(List<ReaderLink> links, string query)
    {
        if (PageNotes.Annotations.Count == 0 || _valueSearch) return;
        var pages = _rows.ToLookup(r => r.Anchor.Page);
        foreach (var note in PageNotes.Annotations)
        {
            var mark = note.Markup;
            var visual = note.Kind is AnnotationKind.Equation or AnnotationKind.Figure or AnnotationKind.Table ||
                string.IsNullOrEmpty(note.Quote) || note.Label == "截图笔记";
            if (!MatchesNoteFilter(mark, visual)) continue;
            var fields = new[] { note.Comment, note.MarginTranslation, note.Quote, mark?.SearchText, note.DisplayLabel };
            var summary = fields.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text) &&
                text.Contains(query, StringComparison.OrdinalIgnoreCase));
            if (summary == null) continue;
            var owner = pages[note.Page].MinBy(r => Math.Abs(r.Block.Rect.CenterY - note.Bounds.CenterY));
            if (owner == null) continue;
            var type = MarginNoteTools.Symbol(mark?.Symbol ?? MarginSymbol.None) + note.KindName;
            if (mark?.Pictures.Count > 0) type += $" · {mark.Pictures.Count} 图";
            var (snippet, math) = LinkPreview(summary, query);
            links.Add(new(owner, note.Locator, type, snippet)
            {
                AreaId = note.Id,
                Top = note.Bounds.Top,
                Color = mark?.Color ?? MarginColor.Auto,
                MathPreview = math
            });
        }
    }

    private (string Preview, bool Math) LinkPreview(string text, string query)
    {
        if (_filter != ReadingFilter.Notes || !MathTextParser.MayContainMath(text))
            return (ReadingGuide.Snippet(text, query), false);
        var parts = MathTextParser.ParseForDisplay(text);
        if (parts.All(p => p.Kind == MathTextKind.Text)) return (ReadingGuide.Snippet(text, query), false);
        if (text.Length <= 120 && parts.Count <= 7)
            return (text.Trim(), true);
        var summary = string.Concat(parts.Select(p => p.Kind == MathTextKind.Text ? p.Content : "〔公式〕"));
        return (ReadingGuide.Snippet(summary, query), false);
    }

    private void JumpLink(ReaderLink link)
    {
        if (link.AreaId == null)
        {
            if (_marginMode && !Busy && (_regionKey != null || _dismissed)) ClearRegion();
            Jump(link.Row);
            return;
        }
        if (Busy || PageNotes.Annotations.FirstOrDefault(n => n.Id == link.AreaId) is not { } note) return;
        if (_pdfAvailable && note.IsMargin)
        {
            if (!_marginMode) { SetMargins(true); _marginNav = true; ApplyPanels(); }
            MarginChosen(AreaKey(note.Id));
            SelectLink(true);
        }
        else
        {
            SetWriting(true);
            PageNotes.Open(note);
            if (_pdfAvailable) PagePreview.LocateAnnotation(note);
        }
    }
}
