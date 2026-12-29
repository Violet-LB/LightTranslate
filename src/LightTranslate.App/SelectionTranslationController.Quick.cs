using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Translation;
using LightTranslate.Core.Text;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.App;

internal sealed partial class SelectionTranslationController
{
    private readonly LocalSpeech _speech = new();
    private readonly ExcerptTray _excerpts = new();
    private SelectionPresentation _presentation = SelectionPresentation.Toolbar;
    private nint _captureOwner;
    private string _origin = "";
    private bool _includeChinese = true;
    private bool _clean = true;
    private bool _localWords = true;
    private bool _disposed;
    private QuickSelection? _prepared;
    private int? _speaking;

    internal event Action<string>? NotifySelection;
    internal event Action<int>? ExcerptCountChanged;
    internal int ExcerptCount => _excerpts.Count;
    internal void HideAfterTransfer() => DismissTransientCards();

    internal void ConfigureSelection(ApplicationSettings settings)
    {
        _includeChinese = settings.IncludeChineseSelections;
        _presentation = settings.SelectionPresentation;
        _clean = settings.CleanPdfSelections;
        _localWords = settings.PreferLocalWords;
        if (_selectionIcon.IsVisible) ClearOffer();
        _gestureTracker.Reset();
    }

    private bool CanCapture(ForegroundWindowInfo window) =>
        window.ProcessId != Environment.ProcessId && window.ProcessName.Length > 0 &&
        !window.ProcessName.Equals("LightTranslate", StringComparison.OrdinalIgnoreCase) &&
        (_appPolicy.CanUseUiAutomation(window.ProcessName) || _appPolicy.CanUseClipboardFallback(window.ProcessName));

    internal void TranslateCurrentSelection()
    {
        if (_disposed || _isOcrCaptureActive) return;
        if (!_isEnabled)
        {
            NotifySelection?.Invoke("全局划词已暂停，可从托盘重新开启。");
            return;
        }
        var foreground = _windows.GetForegroundWindow();
        if (foreground is null || !CanCapture(foreground))
        {
            NotifySelection?.Invoke("当前软件不支持划词，或已在禁用名单内。");
            return;
        }
        CancelAndHideTransientWindows();
        var cursor = System.Windows.Forms.Cursor.Position;
        var anchor = new ScreenPoint(cursor.X, cursor.Y);
        StartSelectionCapture(anchor, anchor, false, foreground.Handle, keyboard: true);
    }

    internal void TranslateExcerpt(string text, ScreenPoint anchor, IReadOnlyList<GlossaryEntry> terms)
    {
        if (_disposed || _isOcrCaptureActive) return;
        var selection = QuickSelection.Prepare(text, allowChinese: true, _clean);
        if (selection is null || selection.TooLong)
        {
            NotifySelection?.Invoke("请选中一个词、一句或一段原文。");
            return;
        }
        CancelAndHideTransientWindows();
        _prepared = selection;
        _origin = "研读台";
        _currentSelection = SelectionReadResult.Success(selection.Text, null, SelectionCaptureMethod.None);
        _currentAnchor = anchor;
        StartTranslation(terms: terms);
    }

    internal void DismissExcerptCard()
    {
        if (_activeCard is { IsVisible: true, IsPinned: false, Origin: "研读台" })
            CancelAndHideTransientWindows();
    }

    internal void ShowLocalExtraction(string text, ScreenPoint anchor)
    {
        _prepared = null;
        _captureOwner = 0;
        _currentSelection = null;
        DiscardCurrentScreenshot();
        var card = EnsureActiveCard();
        card.ShowOcrLoadingNear(anchor, false);
        card.SetSource(text, true);
        card.SetSelection(null, "OCR");
        card.ShowExtraction(text);
    }

    internal void OfferSelection(SelectionReadResult result, ScreenPoint anchor, string processName, bool direct)
    {
        if (!result.IsSuccess || result.IsProtected || _disposed || !_isEnabled ||
            !_appPolicy.IsAllowed(processName) || !_appPolicy.CanUseClipboardFallback(processName)) return;
        var prepared = QuickSelection.Prepare(result.Text, _includeChinese, _clean);
        if (prepared is null)
        {
            ClearOffer();
            if (direct) NotifySelection?.Invoke("没有适合翻译的选区。空白、纯数字和疑似凭据不会处理。");
            return;
        }
        _origin = processName;
        _prepared = prepared;
        _currentSelection = result with { Text = prepared.Text };
        _currentAnchor = anchor;
        DismissTransientCards();
        TechnicalDiagnostics.Write("selection_captured", new
        {
            length = prepared.Text.Length, method = result.Method.ToString(), hasBounds = result.Bounds is not null,
            direct, cleaned = prepared.WasCleaned
        });
        if (direct) OnQuickAction("Translate");
        else
        {
            var gloss = SelectionGloss.Lookup(prepared.Text);
            var label = SelectionGloss.IsSymbol(prepared.Text) ? "符号" :
                !prepared.IsChinese && _localWords && prepared.Text.Length <= 96 &&
                (gloss is not null || SubjectMeanings.Lookup(prepared.Text) != null || TranslationExpertise.LocalMeaning(prepared.Text, TranslationDomain.Auto) is not null)
                    ? "术语" : prepared.ActionName;
            var inspect = !prepared.TooLong && prepared.Text.Length > 2 && gloss is null &&
                SelectionGloss.Extract(prepared.Text, _optionsProvider().PreferredTerms).Length > 0;
            _selectionIcon.ShowActions(anchor, result.Bounds, label,
                _presentation == SelectionPresentation.Icon, _excerpts.Count, inspect);
        }
    }

    private void ClearOffer()
    {
        _selectionIcon.Hide();
        _currentSelection = null;
        _prepared = null;
        _captureOwner = 0;
        _origin = "";
    }

    private bool StillSelected()
    {
        if (_captureOwner == 0) return true;
        var foreground = _windows.GetForegroundWindow();
        return foreground is not null && foreground.Handle == _captureOwner && CanCapture(foreground);
    }

    private void OnQuickAction(string action)
    {
        if (_disposed || !_isEnabled || _prepared is not { } data) return;
        if (!StillSelected()) { ClearOffer(); return; }
        switch (action)
        {
            case "Interpret":
                var gloss = SelectionGloss.Extract(data.Text, _optionsProvider().PreferredTerms);
                if (gloss.Length == 0) { _selectionIcon.Report("未识别到明确术语"); return; }
                _selectionIcon.Hide();
                var (version, _) = BeginOperation();
                try
                {
                    var card = EnsureActiveCard();
                    card.ShowLoadingNear(_currentAnchor, TranslationMode.Word, _currentSelection?.Bounds);
                    card.SetSource(data.Text, false);
                    card.SetSelection(data, _origin);
                    card.ShowWord(new WordDefinition("选区释义", "", gloss.Select(g =>
                        new WordSense(g.Key, [g.Meaning, g.Detail])).ToArray()));
                    card.ShowLocalMeaning("本地释义");
                    card.UseGlossOnly();
                }
                finally { FinishOperation(version); }
                break;
            case "Translate" when !data.TooLong:
                StartTranslation();
                break;
            case "Translate":
            case "Read":
                var snapshot = ReadingSnapshot.FromText(data.Text, "选区研读", direction: data.Direction);
                ClearOffer();
                ReadingRequested?.Invoke(snapshot);
                break;
            case "Copy":
                CopySelectionAsync(data);
                break;
            case "Speak":
                _selectionIcon.Report(Speak(data.Text));
                break;
            case "Collect":
                _selectionIcon.Report(Collect(data.Text, null, _origin, data.Direction));
                break;
            case "Tray": OpenExcerpts(); break;
        }
    }

    private async void CopySelectionAsync(QuickSelection data)
    {
        bool Current() => !_disposed && _selectionIcon.IsVisible && ReferenceEquals(_prepared, data) && StillSelected();
        var result = await PlainTextCopy.WriteAsync(data.Text, Current);
        if (result == ClipboardWriteResult.Superseded || !Current()) return;
        _selectionIcon.Report(result == ClipboardWriteResult.Written
            ? data.WasCleaned ? "已复制整理后的文字" : "已复制纯文本"
            : PlainTextCopy.Message(result));
    }

    private string Speak(string text)
    {
        if (_speaking == text.GetHashCode() && _speech.IsSpeaking)
        {
            _speaking = null;
            _speech.Stop();
            return "已停止朗读";
        }
        var ok = _speech.Speak(text);
        _speaking = ok ? text.GetHashCode() : null;
        return ok ? "本机朗读中 · Esc 停止" : "当前 Windows 语音不可用";
    }

    internal void OpenExcerpts()
    {
        if (_excerpts.Snapshot() is not { } snapshot) return;
        if (ReadingRequested is null) return;
        ClearOffer();
        ReadingRequested.Invoke(snapshot);
        _excerpts.Clear();
        UpdateCount();
    }

    private string Collect(string source, string? translation, string origin, TranslationDirection direction)
    {
        var message = _excerpts.Add(source, translation, origin, direction);
        UpdateCount();
        return message;
    }

    private void UpdateCount()
    {
        _selectionIcon.SetCount(_excerpts.Count);
        ExcerptCountChanged?.Invoke(_excerpts.Count);
        foreach (var item in _cards) item.SetExcerptCount(_excerpts.Count);
    }

    private void CardAction(TranslationCardWindow card, string action)
    {
        if (_disposed || card.IsClosed) return;
        switch (action)
        {
            case "Speak":
                card.QuickFeedback(Speak(card.SourceText));
                break;
            case "SpeakTranslation":
                card.QuickFeedback(Speak(card.TranslationText));
                break;
            case "Collect":
                if (card.TranslationIncomplete)
                {
                    card.QuickFeedback("译文未完成，请重试后收集");
                    return;
                }
                card.QuickFeedback(Collect(card.SourceText, card.IsExtraction ? null : card.TranslationText, card.Origin, card.Direction));
                break;
            case "Tray": OpenExcerpts(); break;
            case "Online":
                if (string.IsNullOrWhiteSpace(_optionsProvider().ApiKey)) _openSettings();
                else if (!card.IsPinned && ReferenceEquals(_activeCard, card)) StartTranslation(card, forceModel: true);
                else card.QuickFeedback("请先取消钉住并重新划选");
                break;
        }
    }

    private bool TryLocalWord(TranslationCardWindow card, string text, TranslationServiceOptions options)
    {
        if (text.Length > 160) return false;
        var locked = options.PreferredTerms.FirstOrDefault(entry =>
            entry.Source.Equals(text, StringComparison.OrdinalIgnoreCase));
        var saved = _localWords ? _vocabularyBook.Entries.FirstOrDefault(entry =>
            entry.Term.Equals(text, StringComparison.OrdinalIgnoreCase)) : null;
        var local = _localWords || SelectionGloss.IsSymbol(text) ? SelectionGloss.Lookup(text) : null;
        if (_localWords && locked == null && saved == null && local == null &&
            SubjectMeanings.Lookup(text) is { } senses)
        {
            card.ShowSubjects(senses);
            return true;
        }
        WordDefinition? word = locked is not null
            ? new(text, "", [new WordSense("指定译名", [locked.Target])])
            : saved is not null ? new(text, saved.Pronunciation, [new WordSense(
                string.IsNullOrEmpty(saved.PartOfSpeech) ? "生词本" : saved.PartOfSpeech, [saved.Meaning])])
            : local is not null ? new(text, "", [new WordSense(local.Kind, [local.Meaning, local.Detail])])
            : _localWords ? TranslationExpertise.LocalMeaning(text, options.Domain) : null;
        if (word is null) return false;
        card.ShowWord(word, VocabularyEntryDraft.FromWord(text, word), saved is not null);
        card.ShowLocalMeaning(locked is not null ? "本次术语表" : saved is not null ? "我的生词本" : local?.Kind ?? "本地术语");
        return true;
    }
}
