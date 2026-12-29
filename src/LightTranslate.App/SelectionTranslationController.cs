using System.Security.Cryptography;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Input;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Storage;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Infrastructure.Vocabulary;

namespace LightTranslate.App;

internal sealed partial class SelectionTranslationController : IDisposable
{
    private const long MaximumQueuedInputAgeMilliseconds = 1500;

    private const int MaximumPinnedCards = 5;

    private readonly LowLevelMouseHook _mouseHook = new();
    private readonly LowLevelEscapeHook _escapeHook = new();
    private readonly ForegroundWindowWatcher _foregroundWatcher = new();
    private readonly WindowProcessService _windows = new();
    private readonly SelectionCaptureService _selectionCapture;
    private readonly IOcrService _ocrService;
    private readonly ScreenCaptureService _screenCapture = new();
    private readonly SelectionIconWindow _selectionIcon = new();
    private readonly ITranslationService _translationService;
    private readonly Func<TranslationServiceOptions> _optionsProvider;
    internal Func<TranslationServiceOptions>? ReviewOptions { get; set; }
    private readonly Func<TranslationServiceOptions> _latexOptionsProvider;

    // 读时取值，不在设置保存时推送：_snapshot 每次保存都整体替换，
    // 这样从根上不会出现「忘了推送导致开关失效」。
    private readonly Func<bool> _sendScreenshot;
    // 卡片只在这里借道：它向 _rememberedCardSize 要尺寸，把拖拽结果交给
    // _cardResized。设置的所有者始终是组合根，不是卡片也不是控制器。
    private readonly Func<RememberedCardSize> _rememberedCardSize;
    private readonly Action<ScreenSize> _cardResized;
    private readonly VocabularyBookService _vocabularyBook;
    private readonly Action _openVocabularyBook;
    private readonly Action _openSettings;
    private readonly SelectionGestureTracker _gestureTracker = new(
        System.Windows.Forms.SystemInformation.DoubleClickTime,
        System.Windows.Forms.SystemInformation.DoubleClickSize.Width,
        System.Windows.Forms.SystemInformation.DoubleClickSize.Height);

    // 卡片集合：一张可复用的活动卡 + 至多 MaximumPinnedCards 张钉住卡。
    // 不变式一：活动卡永不处于钉住态（卡片被钉住时立刻置空 _activeCard），
    // 这条同时保证钉住卡不会被 ResetAutomaticSize 清掉用户拖到的位置。
    private readonly List<TranslationCardWindow> _cards = new();

    // 不变式二：钉住先后序只认这个列表——驱逐取 [0]、Esc 取 [^1]。
    // 不能改用 _cards 的创建序：用户「钉 A → 钉 B → 取消钉住 A → 再钉 A」
    // 之后，_cards 里最后一个 IsPinned 是 B，而最近钉住的其实是 A。
    private readonly List<TranslationCardWindow> _pinnedOrder = new();

    // 不变式三：Closed 事件是卡片移出 _cards 的唯一入口（OnCardClosed），
    // 杜绝「已关闭窗口仍被 Hide/Show」。
    private TranslationCardWindow? _activeCard;
    private CancellationTokenSource? _operationCancellation;
    private SelectionReadResult? _currentSelection;
    private ScreenPoint _currentAnchor;
    private long _operationVersion;

    // 截图在交给卡片之前的短暂中转站；每次转移都置空，绝不留下第二个引用。
    private byte[]? _currentScreenshot;

    // LaTeX 转写有自己的版本号与取消源：它绝不能复用 _operationCancellation，
    // 否则一次转换就会作废正在流式的翻译请求。
    private CancellationTokenSource? _latexCancellation;
    private TranslationCardWindow? _latexCard;
    private long _latexVersion;
    private SelectionAppPolicy _appPolicy = new([]);
    private bool _isEnabled;
    private bool _isStarted;
    private bool _isOcrCaptureActive;

    internal SelectionTranslationController(
        ITranslationService translationService,
        Func<TranslationServiceOptions> optionsProvider,
        Func<TranslationServiceOptions> latexOptionsProvider,
        IOcrService ocrService,
        VocabularyBookService vocabularyBook,
        Action openVocabularyBook,
        Action openSettings,
        Func<bool> sendScreenshot,
        Func<RememberedCardSize> rememberedCardSize,
        Action<ScreenSize> cardResized)
    {
        _translationService = translationService;
        _optionsProvider = optionsProvider;
        _latexOptionsProvider = latexOptionsProvider;
        _sendScreenshot = sendScreenshot;
        _rememberedCardSize = rememberedCardSize;
        _cardResized = cardResized;
        _ocrService = ocrService;
        _vocabularyBook = vocabularyBook;
        _openVocabularyBook = openVocabularyBook;
        _openSettings = openSettings;
        // 卡片改为按需创建（见 CreateCard）：正常划词仍复用同一张活动卡，
        // 只有上一次的卡片被用户钉住时才另开一张。
        _selectionCapture = new SelectionCaptureService(
            _windows,
            new UiAutomationSelectionReader(),
            new ClipboardSelectionReader(
                processName =>
                    _appPolicy.RequiresClipboardStabilization(
                        processName),
                () => _escapeHook.PhysicalCopyCount),
            processName => _appPolicy.IsAllowed(processName),
            processName =>
                _appPolicy.CanUseUiAutomation(processName),
            processName =>
                _appPolicy.CanUseClipboardFallback(processName));

        _mouseHook.MouseEvent += OnGlobalMouseEvent;
        _escapeHook.EscapePressed += OnEscapePressed;
        _foregroundWatcher.ForegroundChanged += OnForegroundChanged;
        _selectionIcon.TranslationRequested += OnTranslationRequested;
        _selectionIcon.ActionRequested += OnQuickAction;
        _selectionIcon.Expired += ClearOffer;
        _vocabularyBook.Changed += OnVocabularyBookChanged;
    }

    private TranslationCardWindow CreateCard()
    {
        var card = new TranslationCardWindow(_rememberedCardSize);
        card.SetExcerptCount(_excerpts.Count);
        card.CloseRequested += OnCardCloseRequested;
        card.CancelRequested += OnCardCancelRequested;
        card.RetryRequested += OnCardRetryRequested;
        card.PinChanged += OnCardPinChanged;
        card.VocabularyAddRequested += OnVocabularyAddRequested;
        card.VocabularyBookRequested += OnVocabularyBookRequested;
        card.SettingsRequested += OnCardSettingsRequested;
        card.LatexRequested += OnCardLatexRequested;
        card.LatexCancelRequested += OnCardLatexCancelRequested;
        card.FormulaImageRequested += (_, _) => FormulaImageRequested?.Invoke(this, EventArgs.Empty);
        card.ReadingRequested += snapshot => ReadingRequested?.Invoke(snapshot);
        card.QuickActionRequested += action => CardAction(card, action);
        card.ReviewButton.ToolTipOpening += (_, _) =>
        {
            var model = (ReviewOptions ?? _optionsProvider)().Model;
            card.ReviewButton.ToolTip = $"交给 {model} 核对本段原译文与命中术语，额外请求一次。确认后才替换。";
        };
        card.ReviewProvider = (source, draft, direction, token) =>
        {
            var options = (ReviewOptions ?? _optionsProvider)() with { Direction = direction };
            return new TranslationRevisionService(_translationService).ReviewAsync(
                source, draft, options, card.SelectionTerms ?? options.PreferredTerms, token);
        };
        card.CardResized += OnCardResized;
        card.Closed += OnCardClosed;

        // 新卡必须自己播种一次生词本，否则它的抽屉是空的。
        card.SetVocabularyEntries(_vocabularyBook.Entries);
        _cards.Add(card);
        return card;
    }

    private TranslationCardWindow EnsureActiveCard() =>
        _activeCard ??= _cards.LastOrDefault(card => !card.IsPinned)
            ?? CreateCard();

    private void OnCardResized(
        object? sender,
        CardResizedEventArgs e) =>
        _cardResized(e.Size);

    private void OnCardClosed(object? sender, EventArgs e)
    {
        if (sender is not TranslationCardWindow card)
        {
            return;
        }

        _cards.Remove(card);
        _pinnedOrder.Remove(card);
        if (ReferenceEquals(_activeCard, card))
        {
            if (_pendingTranslation?.Owns(card) == true) CancelInFlight();
            _activeCard = null;
        }

        // LaTeX 请求的取消挂在这里而不是 CloseCard：CloseCard 只在活动卡上作废
        // 翻译请求，钉住卡上的转换会被漏掉。卡片自己负责清零截图。
        if (ReferenceEquals(_latexCard, card))
        {
            _latexVersion++;
            _latexCancellation?.Cancel();
            _latexCancellation?.Dispose();
            _latexCancellation = null;
            _latexCard = null;
        }
    }

    internal event EventHandler? Dismissed;
    internal event EventHandler? FormulaImageRequested;
    internal event Action<Core.Reading.ReadingSnapshot>? ReadingRequested;

    internal void Start()
    {
        if (_isStarted)
        {
            return;
        }

        _mouseHook.Start();
        _escapeHook.Start();
        _foregroundWatcher.Start();
        _isStarted = true;
        TechnicalDiagnostics.Write("listener_started");
    }

    internal void SetEnabled(bool enabled)
    {
        _isEnabled = enabled;
        if (!enabled)
        {
            _gestureTracker.Reset();
            CancelAndHideTransientWindows();
        }
    }

    internal void SetDisabledApplications(
        IEnumerable<string>? applications)
    {
        _appPolicy = new SelectionAppPolicy(applications);
        var foreground = _windows.GetForegroundWindow();
        if (foreground is not null &&
            !_appPolicy.IsAllowed(foreground.ProcessName))
        {
            _gestureTracker.Reset();
            CancelAndHideTransientWindows();
        }
    }

    internal void BeginOcrSelection()
    {
        CancelAndHideTransientWindows();
        _isOcrCaptureActive = true;
    }

    internal void EndOcrSelection() =>
        _isOcrCaptureActive = false;

    internal void ShowOcrLoading(
        ScreenPoint anchor,
        bool screenshotWillBeSent)
    {
        _currentAnchor = anchor;
        EnsureActiveCard().ShowOcrLoadingNear(
            anchor,
            screenshotWillBeSent);
    }

    internal void ShowOcrError(ScreenPoint anchor, string message)
    {
        _currentAnchor = anchor;
        var card = EnsureActiveCard();
        card.ShowOcrLoadingNear(
            anchor,
            screenshotWillBeSent: false);
        card.ShowError(message, canRetry: false);
    }

    // 视觉模式下 OCR 一个英文字母都没认出来，等于「这块区域大概率是公式」，
    // 那不是失败：开一张只有「转 LaTeX」的卡片。png 的所有权在此移交。
    internal void ShowOcrLatexOnly(
        ScreenPoint anchor,
        byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (!_sendScreenshot())
        {
            CryptographicOperations.ZeroMemory(png);
            ShowOcrError(anchor,"截图发送已关闭，本次未识别到文字。可重新框选取字。");
            return;
        }
        _currentAnchor = anchor;
        var card = EnsureActiveCard();
        // 顺序不能反：ShowOcrLoadingNear 内部的 ResetAutomaticSize 会清空
        // LaTeX 源，所以源必须在它之后再设，且在 ShowLatexReady 之前
        // （那一句要按 HasLatexSource 决定按钮可见性）。
        card.ShowOcrLoadingNear(
            anchor,
            screenshotWillBeSent: true);
        card.SetLatexSource(string.Empty, png);
        card.ShowLatexReady("未识别到可翻译的文字。图片还在本机，可交给公式模型识别。");
        TechnicalDiagnostics.Write(
            "ocr_latex_only",
            new { byteLength = png.Length });
    }

    internal void TranslateOcrText(
        string text,
        ScreenPoint anchor,
        byte[]? screenshot)
    {
        _prepared = null;
        _captureOwner = 0;
        _currentSelection = SelectionReadResult.Success(
            text,
            bounds: null,
            SelectionCaptureMethod.Ocr);
        _currentAnchor = anchor;
        DiscardCurrentScreenshot();
        if (screenshot!=null && !_sendScreenshot())
        {
            CryptographicOperations.ZeroMemory(screenshot);
            screenshot=null;
        }
        _currentScreenshot = screenshot;
        StartTranslation();
    }

    public void Dispose()
    {
        _disposed = true;
        _excerpts.Clear();
        _vocabularyBook.Changed -= OnVocabularyBookChanged;
        CancelAndHideTransientWindows();
        DiscardCurrentScreenshot();
        _selectionIcon.Close();
        _speech.Dispose();

        // 钉住卡不在 Dismiss 的范围内（那正是「钉住」的含义），退出时单独收干净。
        // Closed 事件会把卡片移出 _cards，所以先快照再遍历。
        foreach (var card in _cards.ToArray())
        {
            card.Close();
        }

        _cards.Clear();
        _pinnedOrder.Clear();
        _activeCard = null;
        _foregroundWatcher.Dispose();
        _escapeHook.Dispose();
        _mouseHook.Dispose();
    }

    private void OnGlobalMouseEvent(
        object? sender,
        GlobalMouseEvent mouseEvent)
    {
        if (!_isEnabled || _disposed || _isOcrCaptureActive)
        {
            return;
        }

        if (Environment.TickCount64 -
            mouseEvent.TimestampMilliseconds >
            MaximumQueuedInputAgeMilliseconds)
        {
            TechnicalDiagnostics.Write(
                "mouse_event_ignored",
                new { reason = "stale" });
            return;
        }

        if (mouseEvent.IsCurrentProcessInteraction)
        {
            TechnicalDiagnostics.Write(
                "mouse_event_ignored",
                new
                {
                    reason = "current_process",
                    kind = mouseEvent.Kind.ToString()
                });
            return;
        }

        if (mouseEvent.Kind == GlobalMouseEventKind.LeftButtonDown)
        {
            CancelAndHideTransientWindows();
            return;
        }

        if (_presentation == SelectionPresentation.ShortcutOnly) return;
        var foreground = _windows.GetForegroundWindow();
        if (foreground is null)
        {
            TechnicalDiagnostics.Write(
                "selection_gesture_ignored",
                new { reason = "foreground_unavailable" });
            return;
        }

        if (!CanCapture(foreground))
        {
            TechnicalDiagnostics.Write(
                "selection_gesture_ignored",
                new
                {
                    reason = "application_disabled",
                    process = foreground.ProcessName
                });
            return;
        }

        if (!_gestureTracker.ShouldCapture(
                mouseEvent.WasDragGesture,
                mouseEvent.Position,
                mouseEvent.TimestampMilliseconds,
                foreground.Handle.ToInt64()))
        {
            TechnicalDiagnostics.Write(
                "selection_gesture_ignored",
                new
                {
                    reason = "single_click",
                    process = foreground.ProcessName
                });
            return;
        }

        TechnicalDiagnostics.Write(
            "selection_gesture_accepted",
            new
            {
                process = foreground.ProcessName,
                gesture = mouseEvent.WasDragGesture
                    ? "drag"
                    : "double_click"
            });
        StartSelectionCapture(
            mouseEvent.PressPosition,
            mouseEvent.Position,
            mouseEvent.WasDragGesture,
            foreground.Handle);
    }

    private async void StartSelectionCapture(
        ScreenPoint pressPoint,
        ScreenPoint releasePoint,
        bool wasDragGesture,
        nint expectedForegroundWindow,
        bool keyboard = false)
    {
        var (version, cancellationToken) = BeginOperation();
        _captureOwner = expectedForegroundWindow;

        try
        {
            if (keyboard)
            {
                for (var attempt = 0; attempt < 70 && SelectionCaptureService.ModifiersHeld; attempt++)
                    await Task.Delay(20, cancellationToken);
                if (SelectionCaptureService.ModifiersHeld) { NotifySelection?.Invoke("请松开组合键后重试。"); return; }
            }
            else
            {
                var browser = _appPolicy.CanUseUiAutomation(_windows.GetForegroundWindow()?.ProcessName);
                await Task.Delay(browser ? 120 : 200, cancellationToken);
            }
            var foregroundBeforeCapture =
                _windows.GetForegroundWindow();
            if (foregroundBeforeCapture is null ||
                foregroundBeforeCapture.Handle !=
                expectedForegroundWindow ||
                !CanCapture(foregroundBeforeCapture))
            {
                return;
            }

            var result = await _selectionCapture.CaptureAsync(
                releasePoint,
                cancellationToken, keyboard, expectedForegroundWindow);

            if (version != _operationVersion || !_isEnabled)
            {
                return;
            }

            if (!result.IsSuccess &&
                !result.IsProtected &&
                wasDragGesture &&
                _appPolicy.CanUseOcrFallback(
                    foregroundBeforeCapture.ProcessName))
            {
                result = await TryCaptureSelectionByOcrAsync(
                    pressPoint,
                    releasePoint,
                    cancellationToken);

                // Screenshot plus local OCR can take hundreds of milliseconds,
                // so the staleness check the first await already performs has
                // to run again here. Without it a capture the user cancelled
                // still overwrites the current selection and pops the icon
                // back up at the old anchor.
                if (version != _operationVersion || !_isEnabled)
                {
                    return;
                }
            }

            if (!result.IsSuccess)
            {
                if (keyboard) NotifySelection?.Invoke(result.IsProtected ? "受保护的输入区域不会读取。" :
                    "没有取得选中文字。请重新选择，或使用截图翻译。");
                TechnicalDiagnostics.Write(
                    "capture_failed",
                    new { reason = result.FailureReason });
                return;
            }

            var foregroundAfterCapture =
                _windows.GetForegroundWindow();
            if (foregroundAfterCapture is null ||
                foregroundAfterCapture.Handle !=
                expectedForegroundWindow)
            {
                return;
            }

            if (!CanCapture(foregroundAfterCapture)) return;
            var anchor = keyboard && result.Bounds is { IsEmpty: false } bounds
                ? new ScreenPoint(bounds.Right, bounds.Bottom) : releasePoint;
            OfferSelection(result, anchor, foregroundAfterCapture.ProcessName, keyboard);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            TechnicalDiagnostics.Write(
                "capture_failed",
                new
                {
                    reason = "unexpected_error",
                    error = exception.GetType().Name
                });
            if (keyboard && version == _operationVersion) NotifySelection?.Invoke("取词未完成，请重试。");
        }
    }

    private async Task<SelectionReadResult>
        TryCaptureSelectionByOcrAsync(
            ScreenPoint pressPoint,
            ScreenPoint releasePoint,
            CancellationToken cancellationToken)
    {
        if (!_ocrService.Status.IsAvailable)
        {
            return SelectionReadResult.Failure(
                "本地 OCR 引擎不可用。");
        }

        var virtualScreen =
            System.Windows.Forms.SystemInformation.VirtualScreen;
        var virtualBounds = new ScreenRect(
            virtualScreen.Left,
            virtualScreen.Top,
            virtualScreen.Width,
            virtualScreen.Height);
        var proposedRegion = SelectionOcrRegionCalculator.Create(
            pressPoint,
            releasePoint);
        var region = SelectionOcrRegionCalculator.Intersect(
            proposedRegion,
            virtualBounds);
        if (region is null)
        {
            return SelectionReadResult.Failure(
                "划词区域太小，无法进行本地识别。");
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var image = _screenCapture.Capture(region.Value);
            var recognition = await _ocrService.RecognizeAsync(
                image,
                cancellationToken);
            TechnicalDiagnostics.Write(
                "selection_ocr_fallback_completed",
                new
                {
                    engine = recognition.Engine.ToString(),
                    length = recognition.Text.Length,
                    width = region.Value.Width,
                    height = region.Value.Height
                });
            return SelectionReadResult.Success(
                recognition.Text,
                region,
                SelectionCaptureMethod.Ocr);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OcrException exception)
        {
            TechnicalDiagnostics.Write(
                "selection_ocr_fallback_failed",
                new { kind = exception.Kind.ToString() });
            return SelectionReadResult.Failure(
                exception.UserMessage);
        }
        catch (Exception)
        {
            TechnicalDiagnostics.Write(
                "selection_ocr_fallback_failed",
                new { kind = "unexpected_error" });
            return SelectionReadResult.Failure(
                "划词区域本地识别失败。");
        }
    }

    private void OnTranslationRequested(object? sender, EventArgs e) => OnQuickAction("Translate");

    private void OnCardRetryRequested(object? sender, EventArgs e)
    {
        if (sender is not TranslationCardWindow card ||
            card.IsPinned)
        {
            return;
        }

        // 重试的那张卡就是本次请求的输出目标。
        _activeCard = card;
        StartTranslation(card);
    }

    private async void StartTranslation(TranslationCardWindow? retryCard = null, bool forceModel = false,
        IReadOnlyList<Core.Reading.GlossaryEntry>? terms = null)
    {
        var source = retryCard?.SourceText ?? _currentSelection?.Text;
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        _selectionIcon.Hide();
        var evaluation = SelectionTextPolicy.Evaluate(
            source);
        var sourceIsOcr = retryCard?.SourceIsOcr ??
            _currentSelection?.Method == SelectionCaptureMethod.Ocr;
        var selection = retryCard?.Selection ?? _prepared;
        var direction = selection?.Direction ?? TranslationDirection.EnglishToChinese;
        var mode = selection?.Mode ?? TranslationModeDetector.Detect(evaluation.Text);
        var origin = retryCard?.Origin ?? (sourceIsOcr ? "OCR" : _origin);
        var avoid = retryCard?.SelectionBounds ?? _currentSelection?.Bounds;
        terms ??= retryCard?.SelectionTerms;
        var anchor = retryCard?.Anchor ?? _currentAnchor;

        // 请求的归属必须钉死在一张卡上：后续所有回写都用这个局部变量，
        // 不再读 _activeCard（它会在钉住、切卡之后改变）。
        var card = retryCard ?? EnsureActiveCard();
        var screenshot = retryCard is null
            ? TakeCurrentScreenshot() : retryCard.TakeLatexScreenshot();
        if (ReferenceEquals(_latexCard, card))
        {
            CancelLatexInFlight();
        }

        // 先作废上一个请求，再重置卡片。反过来的话，旧请求的流式回调要等到
        // 新卡已被重置成「正在翻译」之后才失效，会把上一段文字写进新卡。
        var prior = retryCard is { TranslationIncomplete: true } ? retryCard.TranslationText : null;
        var (version, cancellationToken) = BeginOperation();
        card.ShowLoadingNear(anchor, mode, avoid);
        card.SetSource(source, sourceIsOcr);
        card.SetSelection(selection, origin);
        card.SelectionTerms = terms;

        // 必须排在 ShowLoadingNear 之后：它内部的 ResetAutomaticSize 会清空
        // LaTeX 源。源是本次捕获的原文，不是卡片上的译文。
        // 单词模式下没有公式可言，只把文字留空。
        card.SetLatexSource(
            mode == TranslationMode.Paragraph && direction == TranslationDirection.EnglishToChinese
                ? evaluation.Text
                : string.Empty,
            screenshot);

        if (evaluation.ExceedsTranslationLimit)
        {
            card.ShowError(
                "选取内容过长，请缩小范围",
                canRetry: false);
            FinishOperation(version);
            return;
        }

        var options = _optionsProvider() with { Direction = direction };
        if (terms is not null) options = options with { PreferredTerms = terms };
        if (!forceModel && retryCard is null && selection is not null && !sourceIsOcr &&
            !selection.IsChinese && TryLocalWord(card, evaluation.Text, options))
        {
            FinishOperation(version);
            return;
        }

        var progress = new CardProgress(card, prior);
        _pendingTranslation = progress;

        try
        {
            TechnicalDiagnostics.Write(
                "translation_requested",
                new { mode = mode.ToString() });
            var operation = _translationService.TranslateAsync(
                evaluation.Text,
                mode,
                options,
                progress,
                cancellationToken);
            // 即使某个兼容适配器没有及时响应取消，卡片仍按本次设定的总时限退出等待。
            var result = await operation.WaitAsync(options.RequestTimeout, cancellationToken);
            if (version != _operationVersion || card.IsClosed)
            {
                return;
            }

            if (result.Word is not null)
            {
                var draft = VocabularyEntryDraft.FromWord(
                    evaluation.Text,
                    result.Word);
                card.ShowWord(
                    result.Word,
                    draft,
                    _vocabularyBook.ContainsTerm(draft.Term));
            }
            else
            {
                var draft = direction == TranslationDirection.ChineseToEnglish ? null : VocabularyEntryDraft.TryFromPhrase(
                    evaluation.Text,
                    result.Text);
                card.ShowParagraph(
                    result.Text,
                    draft,
                    draft is not null &&
                    _vocabularyBook.ContainsTerm(draft.Term),
                    result.MathNeedsReview);
                card.TagTranslation(options.Domain);
            }

            TechnicalDiagnostics.Write(
                "translation_completed",
                new { mode = mode.ToString() });
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            if (version == _operationVersion && !card.IsClosed && !cancellationToken.IsCancellationRequested)
            {
                card.ShowError("等待翻译服务超时，请重试。", canRetry: true, partialText: progress.Retained);
                TechnicalDiagnostics.Write("translation_failed", new { kind = "timeout" });
            }
        }
        catch (TranslationException exception)
        {
            if (version == _operationVersion && !card.IsClosed)
            {
                card.ShowError(
                    exception.UserMessage,
                    canRetry: CanRetry(exception.Kind),
                    canOpenSettings: !CanRetry(exception.Kind),
                    partialText: string.IsNullOrWhiteSpace(exception.PartialText) ? progress.Retained : exception.PartialText);
            }

            TechnicalDiagnostics.Write(
                "translation_failed",
                new { kind = exception.Kind.ToString() });
        }
        catch (Exception)
        {
            if (version == _operationVersion && !card.IsClosed)
            {
                card.ShowError(
                    "翻译失败，请重试。",
                    canRetry: true, partialText: progress.Retained);
            }

            TechnicalDiagnostics.Write(
                "translation_failed",
                new { kind = "unexpected_error" });
        }
        finally
        {
            FinishOperation(version);
        }
    }

    private void FinishOperation(long version)
    {
        if (version == _operationVersion)
        {
            // 作废排队的进度和慢响应提示，释放成功请求的取消源。
            CancelInFlight();
        }
    }

    // Configuration faults fail identically on every retry, so offering the
    // retry action would only trap the user on a path that cannot succeed.
    private static bool CanRetry(TranslationFailureKind kind) =>
        kind is not (TranslationFailureKind.NotConfigured
            or TranslationFailureKind.InvalidConfiguration
            or TranslationFailureKind.Unauthorized);

    private void OnEscapePressed(object? sender, EventArgs e) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(
            DismissOnEscape);

    private void OnForegroundChanged(object? sender, nint window) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_isOcrCaptureActive)
            {
                return;
            }

            _gestureTracker.Reset();
            var foreground = _windows.GetWindowInfo(window);
            if (foreground is null || (_captureOwner != 0 && _captureOwner != window &&
                foreground.ProcessId != Environment.ProcessId) ||
                !_appPolicy.IsAllowed(foreground.ProcessName))
            {
                CancelAndHideTransientWindows();
            }
        });

    private void OnCardCloseRequested(object? sender, EventArgs e)
    {
        if (sender is TranslationCardWindow card)
        {
            CloseCard(card);
        }
    }

    // 「取消」只出现在进行中的卡片上，语义是「这次不要了」，行为与旧版一致。
    // 「关闭」（× 按钮）才是「这张卡片不要了」，见 CloseCard。
    private void OnCardCancelRequested(object? sender, EventArgs e)
    {
        if (sender is TranslationCardWindow card && _pendingTranslation is { } active && active.Owns(card))
        {
            var retained = active.Retained;
            CancelInFlight();
            if (!card.IsClosed && card.IsVisible) card.ShowStopped(retained);
            return;
        }
        CancelAndHideTransientWindows();
    }

    private async void OnVocabularyAddRequested(
        object? sender,
        VocabularyAddRequestedEventArgs e)
    {
        // 用 sender 定位卡片：钉住的那张卡也要能保存生词。
        if (sender is not TranslationCardWindow card)
        {
            return;
        }

        card.ShowVocabularySaving(e.Draft);
        try
        {
            await _vocabularyBook.AddOrUpdateAsync(e.Draft);
            if (!card.IsClosed)
            {
                card.ShowVocabularySaved(e.Draft);
            }
        }
        catch (StorageWriteRefusedException refused)
        {
            // 拒绝写入是终态，提示「请重试」只会让用户反复点一个必然失败的按钮。
            ShowVocabularySaveError(card, e.Draft, refused.Message);
        }
        catch (Exception)
        {
            ShowVocabularySaveError(
                card,
                e.Draft,
                "生词保存失败，请重试");
        }
    }

    private static void ShowVocabularySaveError(
        TranslationCardWindow card,
        VocabularyEntryDraft draft,
        string message)
    {
        if (!card.IsClosed)
        {
            card.ShowVocabularySaveError(draft, message);
        }
    }

    private void OnVocabularyBookRequested(
        object? sender,
        EventArgs e) =>
        _openVocabularyBook();

    internal void RefreshProfile(TranslationServiceOptions previous)
    {
        if (_disposed) return;
        if (!_sendScreenshot())
        {
            DiscardCurrentScreenshot();
            foreach (var card in _cards) card.RevokeScreenshot();
        }
        var current=_optionsProvider();
        if (string.IsNullOrWhiteSpace(current.ApiKey)) return;
        if (current.ApiKey!=previous.ApiKey || current.BaseUrl!=previous.BaseUrl || current.Model!=previous.Model)
            _activeCard?.ProfileReady(current.Model);
    }

    private void OnCardSettingsRequested(
        object? sender,
        EventArgs e) =>
        _openSettings();

    private void OnVocabularyBookChanged(
        object? sender,
        EventArgs e) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(
            RefreshVocabularyCard);

    // 必须广播给每一张卡片：漏掉的话，另一张卡上的同词条按钮会一直停在
    // 「加入生词本」，用户重复点击才发现已经存过了。
    private void RefreshVocabularyCard()
    {
        foreach (var card in _cards.ToArray())
        {
            card.SetVocabularyEntries(_vocabularyBook.Entries);
        }
    }

    private void OnCardPinChanged(object? sender, EventArgs e)
    {
        if (sender is not TranslationCardWindow card)
        {
            return;
        }

        if (!card.IsPinned)
        {
            // 取消钉住只解除保护：卡片留在屏幕上，下一次收起时机再关掉它。
            _pinnedOrder.Remove(card);
            TechnicalDiagnostics.Write(
                "card_unpinned",
                new { pinnedCount = _pinnedOrder.Count });
            return;
        }

        if (ReferenceEquals(_activeCard, card))
        {
            _activeCard = null;
        }

        _pinnedOrder.Remove(card);
        _pinnedOrder.Add(card);

        while (CardPinPolicy.SelectEvictionIndex(
                   _pinnedOrder.Count,
                   MaximumPinnedCards) is { } evictionIndex)
        {
            var evicted = _pinnedOrder[evictionIndex];
            _pinnedOrder.RemoveAt(evictionIndex);
            TechnicalDiagnostics.Write(
                "card_evicted",
                new { pinnedCount = _pinnedOrder.Count });
            CloseCard(evicted);
        }

        TechnicalDiagnostics.Write(
            "card_pinned",
            new { pinnedCount = _pinnedOrder.Count });
    }

    private void CloseCard(TranslationCardWindow card)
    {
        if (card.IsClosed)
        {
            return;
        }

        // 关掉正在接收输出的卡片之前必须先作废请求，否则迟到的流式回写会打到
        // 已关闭的窗口上——WPF 对已关闭窗口的 Show() 会抛 InvalidOperationException。
        if (ReferenceEquals(_activeCard, card))
        {
            CancelInFlight();
            _activeCard = null;
        }

        TechnicalDiagnostics.Write(
            "card_dismissed",
            new { pinned = card.IsPinned });
        card.Close();
    }

    private void CancelInFlight()
    {
        _operationVersion++;
        _pendingTranslation?.Dispose();
        _pendingTranslation = null;
        var previous = _operationCancellation;
        _operationCancellation = null;
        previous?.Cancel();
        previous?.Dispose();
    }

    private void CancelLatexInFlight()
    {
        _latexVersion++;
        _latexCancellation?.Cancel();
        _latexCancellation?.Dispose();
        _latexCancellation = null;
        if (_latexCard is { IsClosed: false } card)
        {
            card.ShowLatexFailure("转换已取消，可重新尝试。");
        }
        _latexCard = null;
    }

    // 取出即置空：截图的引用同一时刻只允许存在一个。
    private byte[]? TakeCurrentScreenshot()
    {
        var screenshot = _currentScreenshot;
        _currentScreenshot = null;
        return screenshot;
    }

    private void DiscardCurrentScreenshot()
    {
        if (_currentScreenshot is null)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(_currentScreenshot);
        _currentScreenshot = null;
    }

    private async void OnCardLatexRequested(
        object? sender,
        LatexRequestedEventArgs e)
    {
        if (sender is not TranslationCardWindow card || card.IsClosed)
        {
            return;
        }

        var decision = LatexSourcePolicy.Evaluate(
            e.Text,
            e.Png?.Length ?? 0,
            _sendScreenshot());
        if (!decision.CanConvert)
        {
            card.ShowLatexFailure("选区太大，请缩小范围后重试。");
            return;
        }
        if (e.ReplaceTranslation && !decision.UseImage)
        {
            card.ShowLatexFailure(decision.ImageSkippedAsTooLarge
                ? "原图过大，请缩小框选范围后校对。"
                : "原图校对需要在设置中开启「发送截图给视觉模型」。");
            return;
        }

        CancelLatexInFlight();
        _latexCancellation = new CancellationTokenSource();
        _latexCard = card;
        var version = _latexVersion;
        var cancellationToken = _latexCancellation.Token;

        try
        {
            var options = _latexOptionsProvider();
            card.ShowLatexLoading(options.Model);
            if (decision.ImageSkippedAsTooLarge)
            {
                card.ShowLatexNotice("选区较大，已改用文字识别结果。");
            }
            TechnicalDiagnostics.Write(
                "latex_requested",
                new
                {
                    useImage = decision.UseImage,
                    // 只记「丢没丢」，不记内容：这条诊断被真实服务不可达挡住
                    // 时，是判断公式卡片有没有走对分支的唯一外部证据。
                    textDropped = decision.UseImage &&
                        (e.ReplaceTranslation || !LatexTextTrustPolicy.ContainsProseWord(e.Text))
                });
            var request = new LatexConversionRequest
            {
                // 原图校对不附带错误的 OCR 草稿，避免模型沿用 base/ft、x_i 等误识别。
                Text = e.ReplaceTranslation ? string.Empty : e.Text,
                // e.Png 是借用：请求体（含 base64）在 ConvertToLatexAsync 的第一
                // 个 await 之前就已同步构造成形，所以卡片随后清零它也不会损坏
                // 在途请求。这个前提一旦被打破（例如改成惰性编码），这里就会
                // 静默发出一个全零的 PNG。
                Png = decision.UseImage && e.Png is not null
                    ? e.Png
                    : default
            };
            var latex = await _translationService.ConvertToLatexAsync(
                request,
                options,
                cancellationToken);
            if (version == _latexVersion && !card.IsClosed)
            {
                if (e.ReplaceTranslation) card.ShowImageCorrection(latex);
                else card.ShowLatex(latex);
                TechnicalDiagnostics.Write("latex_completed");
            }
        }
        catch (OperationCanceledException)
        {
            // 卡片已关闭或已被新的转换作废。
        }
        catch (TranslationException exception)
        {
            if (version == _latexVersion && !card.IsClosed)
            {
                card.ShowLatexFailure(exception.UserMessage,configure:!CanRetry(exception.Kind));
            }

            TechnicalDiagnostics.Write(
                "latex_failed",
                new { kind = exception.Kind.ToString() });
        }
        catch (Exception)
        {
            if (version == _latexVersion && !card.IsClosed)
            {
                card.ShowLatexFailure("转换失败，请重试。");
            }

            TechnicalDiagnostics.Write(
                "latex_failed",
                new { kind = "unexpected_error" });
        }
        finally
        {
            if (version == _latexVersion)
            {
                _latexCancellation?.Dispose();
                _latexCancellation = null;
                _latexCard = null;
            }
        }
    }

    private void OnCardLatexCancelRequested(object? sender, EventArgs e)
    {
        if (sender is TranslationCardWindow card && ReferenceEquals(_latexCard, card))
        {
            CancelLatexInFlight();
            card.ShowLatexFailure("已取消转换，可重新尝试。");
        }
    }

    // 收起所有未钉住的卡片：活动卡只是藏起来留着复用，其余的直接关掉。
    private void DismissTransientCards()
    {
        foreach (var card in _cards.ToArray())
        {
            if (!card.IsPinned &&
                !ReferenceEquals(card, _activeCard))
            {
                CloseCard(card);
            }
        }

        if (_activeCard is { IsPinned: false, IsClosed: false } active)
        {
            active.DismissForReuse();
        }
    }

    private (long Version, CancellationToken Token) BeginOperation()
    {
        CancelInFlight();
        _operationCancellation = new CancellationTokenSource();
        return (_operationVersion, _operationCancellation.Token);
    }

    private void CancelAndHideTransientWindows()
    {
        CancelInFlight();
        CancelLatexInFlight();
        ClearOffer();
        DismissTransientCards();
        _currentSelection = null;
        DiscardCurrentScreenshot();

        // 与卡片的处理解耦：OCR 框选遮罩靠它取消，绝不能因为「没有未钉住的
        // 卡片可收」就跳过。
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    private void DismissOnEscape()
    {
        if (_disposed) return;
        _speech.Stop();
        if (_selectionIcon.IsVisible)
        {
            CancelInFlight();
            ClearOffer();
            return;
        }
        // 框选进行中时 Esc 的本意是取消框选，不要顺手收掉钉住的卡片。
        if (_isOcrCaptureActive)
        {
            CancelAndHideTransientWindows();
            return;
        }

        var target = CardPinPolicy.SelectEscapeTarget(
            hasVisibleActiveCard:
                _activeCard is { IsClosed: false, IsVisible: true },
            pinnedCount: _pinnedOrder.Count);

        CancelInFlight();
        CancelLatexInFlight();
        ClearOffer();
        _currentSelection = null;
        DiscardCurrentScreenshot();
        DismissTransientCards();

        if (target == CardDismissTarget.LatestPinnedCard)
        {
            CloseCard(_pinnedOrder[^1]);
        }

        Dismissed?.Invoke(this, EventArgs.Empty);
    }
}
