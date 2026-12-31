using System.ComponentModel;
using System.Windows;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.App;

internal sealed class ReadingParagraph : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs All = new("");
    private readonly DocumentKind _kind;
    private DocumentViewMode _mode;
    private string _highlight = "";
    private bool _valueSearch;
    private ReadingAppearance _appearance;
    private string _streaming = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    internal ReadingParagraph(DocumentBlock block, ReadingAnchor anchor, ReadingSnapshot snapshot)
    {
        _kind = snapshot.Layout.Kind;
        _mode = snapshot.Mode;
        _appearance = snapshot.Appearance;
        Scale = snapshot.Scale;
        Anchor = anchor;
        Block = block;
        Review = Compare(block, snapshot.Glossary);
        Fidelity = FidelityCheck.Inspect(block.Text, block.Translation, block.Direction);
    }

    public ReadingAnchor Anchor { get; }
    public DocumentBlock Block { get; private set; }
    public TranslationReview Review { get; private set; }
    public IReadOnlyList<string> Fidelity { get; private set; }
    internal string DraftWarning { get; set; } = "";
    public ReadingNote? Note { get; private set; }
    public bool IsRevised { get; private set; }
    public bool Flagged { get; private set; }
    public Visibility ReferenceTools { get; internal set; } = Visibility.Collapsed;
    public string FlagText => Flagged ? "取消手动标记  M" : "手动标记  M";
    internal void Mark(bool active)
    {
        Flagged = active;
        PropertyChanged?.Invoke(this, All);
    }
    public double Scale { get; private set; }
    public double LineFactor => 1 + _appearance.Spacing * 0.14;
    public double ColumnWidth => _appearance.Parallel && _mode == DocumentViewMode.SideBySide
        ? (_appearance.Narrow ? 1040 : 1410) : (_appearance.Narrow ? 657 : 812);
    public bool UseParallel => _appearance.Parallel && ShowBoth == Visibility.Visible &&
        Block.Kind is DocumentBlockKind.Body or DocumentBlockKind.ListItem or DocumentBlockKind.Quote or
            DocumentBlockKind.Abstract or DocumentBlockKind.Keywords or DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption &&
        !Source.Contains("$$", StringComparison.Ordinal) && !DisplayTranslation.Contains("$$", StringComparison.Ordinal);
    public string Reference => Anchor.Reference(_kind);
    public string MarginNumber => Anchor.IsHeading ? "" : $"{Anchor.Index + 1:00}";
    public string Number => _kind == DocumentKind.Pdf ? $"P. {Anchor.Page}  /  {Anchor.Index + 1:00}" : $"{Anchor.Index + 1:00}";
    public string Label => SourceRole == ReadingRole.Title ? "标题" : ReadingGuide.Describe(Block.Kind);
    public string Source => string.IsNullOrWhiteSpace(Block.Text) ? Label + " · 查看 PDF 原页" : Block.Text;
    public bool HasTranslation => !string.IsNullOrWhiteSpace(Block.Translation);
    public string DisplayTranslation => _streaming.Length > 0 ? _streaming : Block.Translation ?? "";
    public bool CanTranslate => ReadingGuide.CanTranslate(Block);
    public bool HasProblem => Review.HasDifferences || Fidelity.Count > 0 || !string.IsNullOrWhiteSpace(Block.FailureMessage);
    public string TranslateLabel => Block.Status == DocumentBlockStatus.Translating ? "翻译中…" :
        HasTranslation ? "重译本段" : Block.Status == DocumentBlockStatus.Failed ? "重试本段" : "翻译本段";
    public string Status => Block.Status == DocumentBlockStatus.Translating ? "正在翻译…" :
        !string.IsNullOrEmpty(Block.FailureMessage) ? "请求失败" : Review.TermDifferences.Count > 0 ? "译名出入" : HasProblem ? "待核对" :
        IsRevised ? "已修订" : _mode == DocumentViewMode.TranslationOnly && !HasTranslation && CanTranslate ? "未译 · 原文" : "";
    public Visibility ShowStatus => Show(Status.Length > 0);
    public Visibility ShowTranslation => Show(DisplayTranslation.Length > 0 && _mode != DocumentViewMode.SourceOnly);
    public Visibility ShowSource => Show(!HasTranslation || _mode != DocumentViewMode.TranslationOnly);
    public Visibility ShowMarker => Show(Note is not null);
    public Visibility ShowTranslate => Show(CanTranslate);
    public Visibility ShowBoth => Show(ShowTranslation == Visibility.Visible && ShowSource == Visibility.Visible);
    public bool IsByline => Block.Kind == DocumentBlockKind.Author;
    public bool IsCredit => Block.Kind == DocumentBlockKind.AuthorNote;
    public Visibility ShowHeadingLabel => Show(Block.Kind is DocumentBlockKind.Abstract or DocumentBlockKind.Keywords);
    public ReadingRole SourceRole => Block.Kind switch
    {
        DocumentBlockKind.Title => ReadingRole.Title,
        DocumentBlockKind.Author or DocumentBlockKind.AuthorNote => ReadingRole.Byline,
        DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption => ReadingRole.Caption,
        DocumentBlockKind.Heading when _kind == DocumentKind.Pdf && Anchor.Index == 0 => ReadingRole.Title,
        DocumentBlockKind.Heading when Block.Style.Level == 1 => ReadingRole.Title,
        DocumentBlockKind.Heading => ReadingRole.Heading,
        DocumentBlockKind.Code or DocumentBlockKind.Table => ReadingRole.Code,
        _ => _appearance.SansSerif ? ReadingRole.SansOriginal : ReadingRole.Original
    };
    public ReadingRole TargetRole => Anchor.IsHeading && _mode == DocumentViewMode.TranslationOnly ?
        ReadingRole.Heading : ReadingRole.Translation;
    public string Highlight => _valueSearch ? TranslationReview.FindValue(Source, _highlight) ?? "" : _highlight;
    public string TranslationHighlight => _valueSearch
        ? TranslationReview.FindValue(Block.Translation ?? "", _highlight) ?? "" : _highlight;
    internal ReadingAnswer? Answer { get; set; }
    internal string Question { get; set; } = "";
    internal string? Draft { get; set; }
    internal DocumentBlock? PreviousVersion { get; set; }
    internal bool PreviousWasRevised { get; set; }

    internal void SetNote(ReadingNote? value)
    {
        Note = value;
        PropertyChanged?.Invoke(this, All);
    }

    internal void Update(DocumentBlock block, IReadOnlyList<GlossaryEntry> terms, bool revised)
    {
        if (block.Status != DocumentBlockStatus.Translating) _streaming = "";
        Block = block;
        IsRevised = revised;
        Review = Compare(block, terms);
        Fidelity = FidelityCheck.Inspect(block.Text, block.Translation, block.Direction);
        PropertyChanged?.Invoke(this, All);
    }

    private static TranslationReview Compare(DocumentBlock block, IReadOnlyList<GlossaryEntry> terms) =>
        TranslationReview.Compare(block.Text, block.Translation, block.Direction == TranslationDirection.EnglishToChinese
            ? terms : terms.Select(term => new GlossaryEntry(term.Target, term.Source)).ToArray());

    internal void Preview(string text)
    {
        if (Block.Status != DocumentBlockStatus.Translating || HasTranslation) return;
        _streaming = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTranslation)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowTranslation)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowBoth)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UseParallel)));
    }

    internal void SetDisplay(DocumentViewMode mode, double scale, string highlight, ReadingAppearance? appearance = null,
        bool valueSearch = false)
    {
        appearance ??= _appearance;
        if (mode == _mode && Scale == scale && highlight == _highlight &&
            appearance == _appearance && valueSearch == _valueSearch) return;
        _valueSearch = valueSearch;
        _appearance = appearance;
        _mode = mode;
        Scale = scale;
        _highlight = highlight;
        PropertyChanged?.Invoke(this, All);
    }

    private static Visibility Show(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
}

internal sealed record ReaderLink(ReadingParagraph Row, string Label, string Description, string Preview)
{
    public Guid? AreaId { get; init; }
    public double Top { get; init; } = Row.Block.Rect.Top;
    public MarginColor Color { get; init; }
    public bool MathPreview { get; init; }
    public Visibility ShowColor => Color == MarginColor.Auto ? Visibility.Collapsed : Visibility.Visible;
    public System.Windows.Media.Brush Tint => new System.Windows.Media.SolidColorBrush(MarginNoteTools.Tone(Color));
    public Visibility ShowDescription => Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}
