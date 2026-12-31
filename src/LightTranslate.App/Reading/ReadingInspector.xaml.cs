using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class ReadingInspector : UserControl
{
    private ReadingParagraph? _row;
    private ReadingNote? _removedNote;
    private bool _setting;
    private bool _busy;
    internal event Action<string>? Requested;
    internal event Action<GlossaryEntry, string>? TermRequested;
    internal event Action? NoteChanged;
    internal event Action? DraftChanged;
    internal event Action<string>? ValueRequested;

    public ReadingInspector()
    {
        InitializeComponent();
        Category.ItemsSource = ReadingNote.Categories;
        NoteTools.Attach(Comment);
        NoteTools.AttachPreview(Comment, FormulaPreview);
        NoteTools.Commit = markup =>
        {
            if (_setting || _row is not { } row) return false;
            _removedNote = null;
            var note = row.Note ?? new ReadingNote(row.Block.Id, ReadingNote.Categories[0], Comment.Text);
            ChangeNote(note with { Markup = markup });
            return true;
        };
        Answer.FormulaCopyRequested += text => CopyFormula?.Invoke(text);
    }

    internal event Action<string>? CopyFormula;

    internal void Display(ReadingParagraph row, IReadOnlyList<GlossaryEntry> glossary,
        string model, bool busy, bool pendingQuestion)
    {
        var changed = _row != row;
        _row = row;
        _busy = busy;
        _setting = true;
        try
        {
            Location.Text = row.Reference + "  ·  " + row.Label;
            ReviewButtons.Visibility = Show(row.CanTranslate);
            Translate.Content = row.TranslateLabel;
            Translate.IsEnabled = !busy && row.Draft is null;
            Proofread.IsEnabled = row.HasTranslation && !busy && row.CanTranslate && row.Draft is null;
            EditorialNote.Text = row.DraftWarning;
            EditorialNote.Visibility = Show(row.DraftWarning.Length > 0);
            ShareTerms.Content = glossary.Count == 0 ? "清空临时划词术语" : "用于本次划词与中译英";
            Edit.IsEnabled = !busy;
            SaveTerm.IsEnabled = !busy;
            UndoEdit.Visibility = Show(row.PreviousVersion is not null && row.Draft is null);
            UndoEdit.IsEnabled = !busy;
            ApplyRevision.IsEnabled = !busy;
            Revision.Visibility = Show(row.Draft is not null);
            if (changed || Draft.Text != (row.Draft ?? "")) Draft.Text = row.Draft ?? "";
            NotePreview.Text = ReadingGuide.Snippet(row.Note?.Excerpt is { Length: > 0 } quote
                ? quote : row.Source, length: 141);
            if (changed || Comment.Text != (row.Note?.Comment ?? "")) Comment.Text = row.Note?.Comment ?? "";
            Category.SelectedItem = row.Note?.Category ?? ReadingNote.Categories[0];
            if (changed) { _removedNote = null; NoteTools.Display(null, null); }
            RefreshNoteLabels();
            RenderReview(row, glossary);

            if (changed) Question.Text = row.Question;
            Scope.Text = row.CanTranslate
                ? $"仅发送本段原文和问题给 {model}。切换段落时，回答留在原处。"
                : "请选择正文或图注提问。表格、插图、代码和独立公式保留在本机。";
            Ask.Content = pendingQuestion ? "停止回答" : "发送问题";
            Ask.IsEnabled = pendingQuestion || (!busy && row.CanTranslate && row.Draft is null);
            AskStatus.Text = pendingQuestion ? "正在查找原文依据…" : "";
            AnswerPane.Visibility = Show(row.Answer is not null);
            if (row.Answer is { } answer)
            {
                Answer.Text = answer.Answer;
                AskedQuestion.Text = answer.Question;
                EvidenceLabel.Text = answer.Quote.Length == 0
                    ? "未匹配到原句，请自行核实。" : "原文中已找到该引句，点击定位";
                EvidenceText.Text = answer.Quote;
                Evidence.Visibility = Show(answer.Quote.Length > 0);
                SaveAnswer.IsEnabled = true;
            }
            if (changed) InspectorScroll.ScrollToHome();
        }
        finally { _setting = false; }
    }

    private void RenderReview(ReadingParagraph row, IReadOnlyList<GlossaryEntry> glossary)
    {
        var review = row.Review;
        var title = !row.CanTranslate ? "保留原文" : !row.HasTranslation ? "尚无译文" :
            row.HasProblem ? "有差异，请复核" : "未见明显差异";
        ReviewTitle.Text = title;
        ReviewTitle.SetResourceReference(ForegroundProperty, row.HasProblem
            ? "WarningBrush" : row.HasTranslation ? "ReaderTitle" : "ReaderInk");
        ReviewSummary.Text = !row.CanTranslate ? (row.Block.SkipReason.Length > 0
                ? row.Block.SkipReason : "此类内容保留原样，不发送给模型。") :
            row.HasTranslation
                ? "已对照数值、单位、引文和术语。指标归属和语义仍需核实。"
                : "翻译后可核对数字、单位与术语。";
        Failure.Text = row.Block.FailureMessage;
        Failure.Visibility = Show(Failure.Text.Length > 0);
        Numbers.Children.Clear();
        ValueLabel.Visibility = Show(review.SourceNumbers.Count > 0);
        foreach (var value in review.SourceNumbers.Distinct().Take(18))
        {
            var differs = review.OnlyInSource.Contains(value);
            var chip = new TextBlock
            {
                Text = ReadingGuide.Snippet(value, length: 24),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 14, FontWeight = FontWeights.Normal
            };
            chip.SetResourceReference(ForegroundProperty, differs ? "WarningBrush" : "ReaderAccent");
            var panel = new Button
            {
                Style = (Style)FindResource("Small"), Margin = new Thickness(0, 4, 6, 1),
                Padding = new Thickness(7, 3, 7, 3), Content = chip,
                ToolTip = "查找本文其他出现相同数值或引文编号的段落"
            };
            panel.SetResourceReference(BackgroundProperty, differs ? "WarningSoftBrush" : "ReaderActive");
            panel.Click += (_, _) => ValueRequested?.Invoke(value);
            Numbers.Children.Add(panel);
        }
        var messages = new List<string>(row.Fidelity);
        if (review.OnlyInSource.Count > 0)
            messages.Add("原文多出　" + string.Join("、", review.OnlyInSource.Take(16)));
        if (review.OnlyInTranslation.Count > 0)
            messages.Add("译文多出　" + string.Join("、", review.OnlyInTranslation.Take(16)));
        foreach (var term in review.TermDifferences)
            messages.Add("未见指定译名　" + term.Source + " → " + term.Target);
        Differences.Text = string.Join("\n", messages);
        Differences.Visibility = Show(messages.Count > 0);

        MatchedTerms.Children.Clear();
        Terms.Children.Clear();
        TermCount.Text = $"已指定 {glossary.Count} 个译名";
        foreach (var entry in glossary)
        {
            if (entry.AppearsIn(row.Block.Text))
                MatchedTerms.Children.Add(TermButton(entry));
            var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            Tool(dock, entry, "移除", "Remove");
            Tool(dock, entry, "编辑", "Edit");
            dock.Children.Add(TermButton(entry));
            Terms.Children.Add(dock);
        }
        NoMatchedTerms.Visibility = Show(MatchedTerms.Children.Count == 0);
    }

    private Button TermButton(GlossaryEntry entry)
    {
        var button = new Button
        {
            Style = (Style)FindResource("Tool"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new TextBlock { Text = entry.Source + "  →  " + entry.Target, TextWrapping = TextWrapping.Wrap },
            ToolTip = "定位包含此术语的段落"
        };
        button.Click += (_, _) => TermRequested?.Invoke(entry, "Find");
        return button;
    }

    private void Tool(DockPanel dock, GlossaryEntry entry, string title, string action)
    {
        var button = new Button
        {
            Content = title, Style = (Style)FindResource("Small"), VerticalAlignment = VerticalAlignment.Center
        };
        button.Click += (_, _) =>
        {
            if (action == "Edit")
            {
                SourceTerm.Text = entry.Source;
                TargetTerm.Text = entry.Target;
                TargetTerm.Focus();
            }
            else if (!_busy) TermRequested?.Invoke(entry, action);
        };
        DockPanel.SetDock(button, Dock.Right);
        dock.Children.Add(button);
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (QuestionPane is null) return;
        InspectorScroll.ScrollToHome();
        ReviewPane.Visibility = Show(ReviewTab.IsChecked == true);
        NotesPane.Visibility = Show(NotesTab.IsChecked == true);
        TermsPane.Visibility = Show(TermsTab.IsChecked == true);
        QuestionPane.Visibility = Show(QuestionTab.IsChecked == true);
        LocalLabel.Text = QuestionTab.IsChecked == true ? "当前模型" :
            ReviewTab.IsChecked == true ? "本机核对" : "仅本篇";
        if (TermsTab.IsChecked == true) Requested?.Invoke("FromSelection");
    }

    internal void AddNote(bool appendAnswer = false, string excerpt = "", string related = "",
        ReadingEvidence? otherPaper = null)
    {
        if (_row is not { } row) return;
        var note = row.Note ?? new ReadingNote(row.Block.Id, ReadingNote.Categories[0], "");
        if (excerpt.Length > 0 && row.Block.Text.Contains(excerpt, StringComparison.Ordinal))
            note = note with { Excerpt = excerpt };
        if (related.Length > 0 && related != row.Block.Id)
            note = note with { RelatedBlockId = related, Category = row.Note?.Category ?? "证据" };
        if (otherPaper is not null)
            note = note with { OtherPaper = otherPaper, Category = row.Note?.Category ?? "证据" };
        if (appendAnswer && row.Answer is { } answer && !note.Analysis.Contains(answer.ForNote, StringComparison.Ordinal))
            note = note with { Analysis = (note.Analysis + "\n\n" + answer.ForNote).Trim() };
        if (row.Note != note) ChangeNote(note);
        _setting = true;
        Category.SelectedItem = note.Category;
        _setting = false;
        NotesTab.IsChecked = true;
        Comment.Focus();
    }

    private void RefreshNoteLabels()
    {
        if (_row is null) return;
        var marked = _row.Note is not null;
        NoteTools.Display(_row.Block.Id, _row.Note?.Markup);
        NotePreview.Text = ReadingGuide.Snippet(_row.Note?.Excerpt is { Length: > 0 } selected ? selected : _row.Source, length: 141);
        ShowEvidence.Visibility = Show(_row.Note?.RelatedBlockId.Length > 0);
        ShowPeer.Visibility = Show(_row.Note?.OtherPaper is not null);
        AddNoteLabel.Text = marked ? "查看本段笔记" : "摘录并写笔记";
        MarkNote.Visibility = Show(!marked);
        MarkNote.Content = _removedNote is null ? "摘录本段" : "撤销移出";
        RemoveNote.Visibility = Show(marked);
        NoteState.Text = marked ? "已加入本篇摘录。Ctrl+S 保存到研读文件。" : "输入内容或选择分类即可加入摘录。";
        NoteAnswer.Text = string.IsNullOrWhiteSpace(_row.Note?.Analysis) ? "" : "AI 解读 · 未经核实\n\n" + _row.Note.Analysis;
        NoteAnswer.Visibility = Show(NoteAnswer.Text.Length > 0);
    }

    private void ChangeNote(ReadingNote? note)
    {
        if (_row is null) return;
        _row.SetNote(note);
        RefreshNoteLabels();
        NoteChanged?.Invoke();
    }

    private void Category_Changed(object sender, SelectionChangedEventArgs e) => WriteNote();

    private void Comment_Changed(object sender, TextChangedEventArgs e) => WriteNote();

    private void WriteNote()
    {
        if (_setting || _row is null || Category.SelectedItem is not string category) return;
        _removedNote = null;
        var note = _row.Note ?? new ReadingNote(_row.Block.Id, category, "");
        ChangeNote(note with { Category = category, Comment = Comment.Text });
    }

    private void Mark_Click(object sender, RoutedEventArgs e)
    {
        if (_removedNote is not { } old) { AddNote(); return; }
        _removedNote = null;
        SetNoteFields(old);
        ChangeNote(old);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        _removedNote = _row?.Note;
        SetNoteFields(null);
        ChangeNote(null);
    }

    private void SetNoteFields(ReadingNote? value)
    {
        _setting = true;
        Category.SelectedItem = value?.Category ?? ReadingNote.Categories[0];
        Comment.Text = value?.Comment ?? "";
        _setting = false;
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_row is not { } row || _busy) return;
        row.Draft ??= row.Block.Translation ?? "";
        Draft.Text = row.Draft;
        Revision.Visibility = Visibility.Visible;
        Translate.IsEnabled = false;
        Draft.Focus();
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (_row is null) return;
        _row.Draft = null;
        DraftChanged?.Invoke();
        _row.DraftWarning = "";
        Revision.Visibility = Visibility.Collapsed;
        Translate.IsEnabled = !_busy;
        Requested?.Invoke("Refresh");
    }

    private void Draft_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_setting && _row is not null) { _row.Draft = Draft.Text; DraftChanged?.Invoke(); }
    }

    private void Question_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_setting && _row is not null) _row.Question = Question.Text;
    }

    private void Prompt_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string prompt }) Question.Text = prompt;
        Question.Focus();
    }

    private void Target_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !SaveTerm.IsEnabled) return;
        e.Handled = true;
        Requested?.Invoke("SaveTerm");
    }

    private void Request_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string request }) Requested?.Invoke(request);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}
