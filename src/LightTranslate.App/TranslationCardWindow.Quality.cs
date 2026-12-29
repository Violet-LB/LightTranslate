using System.Windows;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Translation;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.App;

public partial class TranslationCardWindow
{
    private CancellationTokenSource? _review;
    private RevisionCandidate? _candidate;
    private string? _priorTranslation;
    private TranslationDomain _domain;
    internal QuickSelection? Selection { get; private set; }
    internal IReadOnlyList<Core.Reading.GlossaryEntry>? SelectionTerms { get; set; }
    internal ScreenRect? SelectionBounds { get; private set; }
    internal string Origin { get; private set; } = "";
    internal string TranslationText => _copyText;
    internal bool TranslationIncomplete => _isTranslationIncomplete;
    internal bool IsExtraction { get; private set; }
    internal TranslationDirection Direction => Selection?.Direction ?? TranslationDirection.EnglishToChinese;
    internal event Action<string>? QuickActionRequested;
    internal Func<string, string, TranslationDirection, CancellationToken, Task<RevisionCandidate>>? ReviewProvider { get; set; }

    internal void SetSelection(QuickSelection? selection, string origin)
    {
        Selection = selection;
        Origin = origin;
        if (selection?.IsChinese == true) HeaderText.Text = "中文 → 英文";
        if (selection?.WasCleaned == true) SetStatus("原文已整理 · 翻译中", CardStatusKind.Loading);
    }

    // 已锁定词对和已保存生词优先。切换释义只改变本张卡片的复制、摘录与待收藏内容。
    internal void ShowSubjects(WordDefinition term)
    {
        ShowWord(term,VocabularyEntryDraft.FromWord(term.Word,term));
        ShowLocalMeaning("本机辨义");
        Subjects.Children.Clear();
        Subjects.Visibility = Visibility.Visible;
        CopyLabel.Text = "复制全部";
        CopyButton.ToolTip = "复制下面所有语境的释义";
        CollectButton.ToolTip = "摘录全部释义。也可点击一行只收录这一项。";
        var full = _copyText;
        for (var i = -1; i < term.Senses.Count; i++)
        {
            var index = i;
            var option = new System.Windows.Controls.RadioButton
            {
                Content = i < 0 ? "全部" : term.Senses[i].PartOfSpeech,
                IsChecked = i < 0, Style = (Style)FindResource("Segment"),
                GroupName = "CardSense", FontSize = 12, MinWidth = 47, Height = 28,
                Padding = new Thickness(8,2,8,2), ToolTip = "按语境筛选，复制、摘录和新建词条跟随当前选择"
            };
            option.Checked += (_,_) =>
            {
                for (var row = 0; row < SensesPanel.Children.Count; row++)
                    SensesPanel.Children[row].Visibility = index < 0 || row == index ? Visibility.Visible : Visibility.Collapsed;
                var selected = index < 0 ? term : term with { Senses = [term.Senses[index]] };
                CopyLabel.Text = index < 0 ? "复制全部" : "复制此义";
                CopyButton.ToolTip = index < 0 ? "复制全部释义" : $"复制「{term.Senses[index].PartOfSpeech}」的释义";
                CollectButton.ToolTip = index < 0 ? "收录全部释义" : $"只收录「{term.Senses[index].PartOfSpeech}」的释义";
                _copyText = index < 0 ? full : term.Word + Environment.NewLine +
                    term.Senses[index].PartOfSpeech + "　" + string.Join("；", term.Senses[index].Meanings);
                if (AddVocabularyButton.IsEnabled) _vocabularyCandidate = VocabularyEntryDraft.FromWord(term.Word,selected);
            };
            if (i >= 0 && SensesPanel.Children[i] is FrameworkElement sense)
            {
                sense.Cursor = System.Windows.Input.Cursors.Hand;
                sense.ToolTip = "点击选中该释义，再复制或摘录";
                sense.MouseLeftButtonUp += (_, e) => { option.IsChecked = true; e.Handled = true; };
            }
            Subjects.Children.Add(option);
        }
    }

    internal void ShowLocalMeaning(string source)
    {
        HeaderText.Text = "术语速查";
        SetStatus(source + " · 未联网", CardStatusKind.Success);
        ReviewButton.Visibility = Visibility.Collapsed;
        OnlineWord.Visibility = Visibility.Visible;
        LatexButton.Visibility = Visibility.Collapsed;
    }

    internal void UseGlossOnly()
    {
        HeaderText.Text = "科研释义";
        CopyLabel.Text = "复制释义";
        OnlineWord.Content = "翻译选区";
        OnlineWord.ToolTip = "将已选文字发送给当前翻译模型";
        // 本地释义不能被下游当作已确认的段落翻译。
        IsExtraction = true;
        AddVocabularyButton.Visibility = NoteCopyButton.Visibility = Visibility.Collapsed;
    }

    internal void ShowExtraction(string text)
    {
        ShowParagraph(text);
        IsExtraction = true;
        HeaderText.Text = "本机取字";
        var sensitive = QuickSelection.IsSensitive(text);
        SetStatus(sensitive ? "疑似敏感内容 · 未发送" : "仅本地 OCR · 未发送", CardStatusKind.Success);
        CopyLabel.Text = "复制文字";
        ReviewButton.Visibility = OriginalButton.Visibility = ReadTranslation.Visibility = Visibility.Collapsed;
        FormulaImageButton.Visibility = NoteCopyButton.Visibility = Visibility.Collapsed;
        OnlineWord.Content = "翻译文字";
        OnlineWord.Visibility = sensitive ? Visibility.Collapsed : Visibility.Visible;
        CollectButton.Visibility = sensitive ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void TagTranslation(TranslationDomain domain)
    {
        _domain = domain;
        var resolved = TranslationExpertise.Resolve(SourceText, domain);
        HeaderText.Text = Direction == TranslationDirection.ChineseToEnglish ? "中文 → 英文" :
            resolved == TranslationDomain.Auto ? "段落翻译" : TranslationExpertise.Name(resolved);
        var semantic = FidelityCheck.Inspect(SourceText, _copyText, Direction);
        if (semantic.Count > 0)
        {
            CheckValues.Visibility = Visibility.Visible;
            CheckValues.ToolTip = string.Join("\n", semantic) + "\n点击进入研读台核对。";
        }
        if (semantic.Count > 0 && !_mathNeedsReview && !SourceIsOcr)
            SetStatus("译文待核对", CardStatusKind.Error);
        if (CheckValues.Visibility == Visibility.Visible && Width < 400)
        {
            CheckValues.Content = "!";
            CheckValues.MinWidth = 18;
        }
    }

    private double _moreHeight;
    private void MoreActions_Click(object sender, RoutedEventArgs e)
    {
        var show = MoreBar.Visibility != Visibility.Visible;
        MoreBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MoreCaption.Text = show ? "收起" : "更多";
        if (_isVocabularyPanelExpanded || _compactReadingBounds is not null ||
            SizeToContent != SizeToContent.Manual || !double.IsFinite(Height)) return;
        if (show)
        {
            UpdateLayout();
            _moreHeight = Math.Clamp(MoreBar.DesiredSize.Height, 0, Math.Max(0, MaxHeight - Height));
            Height += _moreHeight;
            MinHeight = Math.Min(MaxHeight, CompletedCardMinimumHeight + _moreHeight);
        }
        else
        {
            MinHeight = CompletedCardMinimumHeight;
            Height = Math.Max(MinHeight, Height - _moreHeight);
            _moreHeight = 0;
        }
        RefreshPlacement();
    }

    internal void SetExcerptCount(int count)
    {
        ClipCounter.Text = count > 0 ? count.ToString() : "";
        ExcerptButton.ToolTip = count > 0 ? $"将 {count} 条摘录移入研读台" : "摘录夹是空的";
        ExcerptButton.IsEnabled = count > 0;
    }

    internal void QuickFeedback(string text) => ShowCopyFeedback(text);

    private void ResetQuickActions()
    {
        Subjects.Children.Clear();
        Subjects.Visibility = Visibility.Collapsed;
        CopyButton.ToolTip = "复制当前内容";
        CollectButton.ToolTip = "把原文和译文放入摘录夹";
        _moreHeight = 0;
        MoreBar.Visibility = Visibility.Collapsed;
        MoreCaption.Text = "更多";
        CancelReview();
        _priorTranslation = null;
        _domain = TranslationDomain.Auto;
        IsExtraction = false;
        OnlineWord.Content = "在线详查";
        OnlineWord.ToolTip = "向当前模型查询完整释义";
        OriginalButton.Visibility = ReadTranslation.Visibility = CollectButton.Visibility = Visibility.Visible;
        Selection = null;
        SelectionTerms = null;
        Origin = "";
        OriginalText.Text = "";
        OriginalPanel.Visibility = QuickStrip.Visibility = SpeakOriginal.Visibility = Visibility.Collapsed;
        DragHint.Visibility = Visibility.Visible;
        OriginalButton.Content = "原文";
        ReviewButton.Content = "精校";
        OnlineWord.Visibility = Visibility.Collapsed;
        CheckValues.ToolTip = "数字、百分号、常见单位或编号引文有差异。点击进入研读台核对。";
        CheckValues.Content = "待核对";
        CheckValues.MinWidth = 26;
    }

    private void RefreshQuickActions()
    {
        var show = SourceText.Length > 0;
        QuickStrip.Visibility = SpeakOriginal.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DragHint.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        ReviewButton.Visibility = show && ReviewProvider is not null && WordPanel.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Quick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string action }) return;
        if (action == "Original")
        {
            var show = OriginalPanel.Visibility != Visibility.Visible;
            OriginalButton.Content = show ? "收起" : "原文";
            OriginalPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            OriginalText.Text = show ? Selection?.Original ?? SourceText : "";
            SourceLabel.Text = SourceIsOcr ? "OCR 原文" : Selection?.WasCleaned == true ? "原始选区 · 已整理" : "原始选区";
            if (show) ResultScrollViewer.ScrollToTop();
            return;
        }
        if (action == "CopySource")
        {
            CopyContent(Selection?.Original ?? SourceText, "已复制原文");
            return;
        }
        QuickActionRequested?.Invoke(action);
    }

    internal void CancelReview()
    {
        _review?.Cancel();
        _review = null;
        _candidate = null;
        RevisionBox.Visibility = Visibility.Collapsed;
        RevisedText.Text = "";
    }

    private async void Review_Click(object sender, RoutedEventArgs e)
    {
        if (_priorTranslation is { } prior)
        {
            _priorTranslation = null;
            ApplyRevision(prior);
            ReviewButton.Content = "精校";
            return;
        }
        if (_review is not null) { CancelReview(); return; }
        if (RevisionBox.IsVisible)
        {
            ResultScrollViewer.ScrollToTop();
            return;
        }
        if (_isTranslationIncomplete || SourceText.Length == 0 || ReviewProvider is null)
        {
            QuickFeedback("请先完成翻译");
            return;
        }
        using var pending = _review = new CancellationTokenSource();
        var draft = _copyText;
        _candidate = null;
        RevisedText.Text = "";
        RevisionBox.Visibility = Visibility.Visible;
        KeepOriginal.Content = "停止";
        ReviewInfo.Text = "正在核对术语、限定条件和数值…";
        AcceptReview.Visibility = Visibility.Collapsed;
        ResultScrollViewer.ScrollToTop();
        try
        {
            var candidate = await ReviewProvider(SourceText, draft, Direction, pending.Token);
            if (IsClosed || pending != _review || draft != _copyText) return;
            _candidate = candidate;
            var same = candidate.Text == draft;
            RevisedText.Text = same ? "" : candidate.Text;
            ReviewInfo.Text = candidate.Warning.Length > 0 ? candidate.Warning + " 原译文保留。" :
                same ? "模型未提出改动。请自行核实事实和语境。" : "以下为精校建议。下方原译文保留至你确认。";
            AcceptReview.Visibility = candidate.CanApply && !same ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_review == pending) ReviewInfo.Text = ex is TranslationException issue ? issue.UserMessage : "精校未完成，已保留原译文。";
        }
        finally
        {
            if (_review == pending) { KeepOriginal.Content = "保留原译"; _review = null; }
        }
    }

    private void KeepOriginal_Click(object sender, RoutedEventArgs e) => CancelReview();

    private void AcceptReview_Click(object sender, RoutedEventArgs e)
    {
        if (_candidate is not { CanApply: true } candidate) return;
        _priorTranslation = _copyText;
        CancelReview();
        ApplyRevision(candidate.Text);
        ReviewButton.Content = "撤销精校";
    }

    private void ApplyRevision(string value)
    {
        _copyText = value;
        SetTextContent(value);
        if (_vocabularyCandidate is { } candidate) _vocabularyCandidate = candidate with { Meaning = value };
        CheckValues.Visibility = Core.Reading.TranslationReview.Compare(SourceText, value, []).HasDifferences
            ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(_priorTranslation is null ? "已恢复原译" : "已采用精校", CardStatusKind.Success);
        TagTranslation(_domain);
        UpdateReadingTools();
        ResultScrollViewer.ScrollToTop();
    }
}
