using System.Net.Http;
using System.IO;
using System.Windows;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Input;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Ocr;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Storage;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Infrastructure.Vocabulary;
using LightTranslate.DocumentTranslation;

namespace LightTranslate.App;

public partial class App : System.Windows.Application
{
    private readonly UserSettingsRepository _settingsRepository =
        UserSettingsRepository.CreateDefault();
    private readonly StartupRegistrationService _startupRegistration = new();
    private readonly InstalledApplicationCatalogService
        _installedApplicationCatalog = new();
    private readonly VocabularyBookService _vocabularyBook =
        VocabularyBookService.CreateDefault();
    private readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    {
        // 由服务层统一覆盖请求头和响应体；思考模型可在首字前等待更久。
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly StudyLibrary _library = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightTranslate", "Studies"));
    private SingleInstanceCoordinator? _singleInstance;
    private ITranslationService? _translationService;
    private bool _localOnly;
    private SelectionTranslationController? _selectionController;
    private OcrCaptureController? _ocrController;
    private GlobalHotkeyService? _globalHotkey;
    private GlobalHotkeyService? _englishHotkey;
    private GlobalHotkeyService? _documentHotkey;
    private GlobalHotkeyService? _selectionHotkey;
    private IReadOnlyList<GlossaryEntry> _sessionTerms = [];
    private TrayIconService? _trayIcon;
    private SettingsSnapshot _snapshot =
        SettingsSnapshot.CreateDefault();
    private MainWindow? _settingsWindow;
    private VocabularyBookWindow? _vocabularyWindow;
    private ChineseToEnglishWindow? _englishWindow;
    private DocumentTranslationWindow? _documentWindow;
    private readonly List<ReadingWindow> _readingWindows = [];
    private DocumentReaderRegistry? _readers;
    private IDocumentPageRenderer? _documentPageRenderer;
    private DocumentTranslator? _documentTranslationService;
    private IDocumentExportService? _documentExportService;
    private bool _isExiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 独立修复包只打开安装向导，不加载配置、密钥或文献库，也不接管正在运行的轻译。
        if (e.Args.Contains("--babeldoc-kit", StringComparer.OrdinalIgnoreCase))
        {
            _localOnly = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ThemeManager.SetFollowingSystemTheme(true);
            var directory = Path.Combine(AppContext.BaseDirectory, "engine-kit");
            var wizard = new BabelDocSetupWindow(directory);
            MainWindow = wizard;
            wizard.ShowDialog();
            Shutdown(wizard.Installed ? 0 : 1);
            return;
        }

        // 独立本机研读不接管已有轻译进程，不加载用户设置、凭据、生词本或全局输入钩子。
        if (e.Args.Contains("--offline", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                _localOnly = true;
                ShutdownMode = ShutdownMode.OnLastWindowClose;
                ThemeManager.SetFollowingSystemTheme(true);
                _translationService = new LocalOnlyTranslationService();
                BuildDocumentServices(CreateOcr());
                var reader = OpenReading(null);
                var path = e.Args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
                if (reader is not null && path is not null)
                {
                    await reader.OpenAsync(path);
                    if (e.Args.Contains("--annotate", StringComparer.OrdinalIgnoreCase)) reader.OpenPageNotes();
                    else if (e.Args.Contains("--margins",StringComparer.OrdinalIgnoreCase)) reader.SetMargins(true);
                }
                else if (reader != null && e.Args.Contains("--margin-example", StringComparer.OrdinalIgnoreCase))
                    await reader.ShowMarginExampleAsync();
                else if (e.Args.Contains("--example", StringComparer.OrdinalIgnoreCase))
                    reader?.LoadSnapshot(ReadingSnapshot.Example());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Windows.MessageBox.Show("无法启动本机研读，请检查安装文件是否完整。", "轻译");
                Shutdown(1);
            }
            return;
        }

        _singleInstance = new SingleInstanceCoordinator(
            () => Dispatcher.BeginInvoke(ShowReading));
        if (!_singleInstance.IsPrimaryInstance)
        {
            _singleInstance.SignalPrimaryInstance();
            Shutdown();
            return;
        }

        try
        {
            _snapshot = await _settingsRepository.LoadAsync();
            ThemeManager.SetFollowingSystemTheme(
                _snapshot.Settings.FollowSystemTheme);
            await _vocabularyBook.InitializeAsync();
            _vocabularyBook.Changed += OnVocabularyBookChanged;
            _translationService =
                new OpenAiCompatibleTranslationService(_httpClient);
            var ocrService = CreateOcr();
            _selectionController = new SelectionTranslationController(
                _translationService,
                BuildTranslationOptions,
                () => _snapshot.CreateTranslationOptions(forLatex: true),
                ocrService,
                _vocabularyBook,
                ShowVocabularyBook,
                ShowSettings,
                () => _snapshot.Settings.LatexSendScreenshot,
                () => new RememberedCardSize(
                    _snapshot.Settings.RememberCardSize,
                    _snapshot.Settings.CardSize),
                OnCardResized);
            _selectionController.SetDisabledApplications(
                _snapshot.Settings.DisabledApplications);
            _selectionController.ConfigureSelection(_snapshot.Settings);
            _selectionController.ReviewOptions = BuildReviewOptions;
            _selectionController.NotifySelection += message => _trayIcon?.ShowMessage("轻译 · 选区直译", message);
            _selectionController.ExcerptCountChanged += count =>
            {
                _trayIcon?.SetExcerptCount(count);
                foreach (var reader in _readingWindows.ToArray()) reader.SetCollectedCount(count);
            };
            _selectionController.Start();
            _selectionController.SetEnabled(
                _snapshot.Settings.IsSelectionEnabled);
            _ocrController = new OcrCaptureController(
                ocrService,
                _selectionController,
                () => _snapshot.Settings.LatexSendScreenshot);
            _selectionController.FormulaImageRequested += (_, _) => _ocrController.StartCapture();
            _selectionController.ReadingRequested += OpenSelection;
            BuildDocumentServices(ocrService);
            _globalHotkey = new GlobalHotkeyService();
            _globalHotkey.Pressed += (_, _) =>
                _ocrController.StartCapture();
            _englishHotkey = new GlobalHotkeyService();
            _englishHotkey.Pressed += (_, _) => ShowChineseToEnglish();
            _documentHotkey = new GlobalHotkeyService();
            _documentHotkey.Pressed += (_, _) => ShowDocumentTranslation();
            _selectionHotkey = new GlobalHotkeyService();
            _selectionHotkey.Pressed += (_, _) => _selectionController.TranslateCurrentSelection();

            _trayIcon = new TrayIconService(
                _snapshot.Settings.IsSelectionEnabled,
                _snapshot.Settings.OcrHotkey,
                _snapshot.Settings.ChineseToEnglishHotkey,
                _snapshot.Settings.DocumentHotkey,
                OnSelectionEnabledChanged,
                _ocrController.StartCapture,
                _ocrController.ExtractOnly,
                ShowChineseToEnglish,
                ShowDocumentTranslation,
                ShowReading,
                _selectionController.OpenExcerpts,
                ShowVocabularyBook,
                ShowSettings,
                ExitApplication);
            _trayIcon.SetVocabularyCount(_vocabularyBook.Count);
            ThemeManager.ThemeChanged += OnThemeChanged;
            RegisterHotkeys(_snapshot.Settings);

            if (!e.Args.Contains("--background",StringComparer.OrdinalIgnoreCase))
            {
                var reader=OpenReading(null);
                if (reader!=null && e.Args.Contains("--resume-last",StringComparer.OrdinalIgnoreCase))
                    await reader.ContinueLastPaperAsync();
            }
        }
        catch (Exception exception)
        {
            System.Windows.MessageBox.Show(
                $"轻译启动失败：{exception.Message}",
                "轻译",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            ExitApplication();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _globalHotkey?.Dispose();
        _englishHotkey?.Dispose();
        _documentHotkey?.Dispose();
        _selectionHotkey?.Dispose();
        _vocabularyBook.Changed -= OnVocabularyBookChanged;
        _selectionController?.Dispose();
        _ocrController?.Dispose();
        _trayIcon?.Dispose();
        _singleInstance?.Dispose();
        _httpClient.Dispose();
        base.OnExit(e);
    }

    private TranslationServiceOptions BuildTranslationOptions() =>
        _snapshot.CreateTranslationOptions() with { PreferredTerms = _sessionTerms };

    private TranslationServiceOptions BuildReviewOptions() =>
        _snapshot.CreateTranslationOptions(forReview: true) with { PreferredTerms = _sessionTerms };

    private void ShowSettings()
    {
        if (_isExiting)
        {
            return;
        }

        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        if (_translationService is null)
        {
            return;
        }

        _settingsWindow = new MainWindow(
            _snapshot,
            _settingsRepository,
            _startupRegistration,
            _translationService,
            _ocrController?.Status ??
            new OcrServiceStatus(
                OcrEngineKind.Unavailable,
                false,
                "OCR 引擎不可用"),
            _installedApplicationCatalog.Discover());
        _settingsWindow.SettingsSaved += OnSettingsSaved;
        _settingsWindow.OcrRequested += (_, _) =>
            Dispatcher.BeginInvoke(
                () => _ocrController?.StartCapture());
        _settingsWindow.DocumentTranslationRequested += (_, _) =>
            Dispatcher.BeginInvoke(ShowDocumentTranslation);
        _settingsWindow.ReadingRequested += (_, _) => Dispatcher.BeginInvoke(ShowReading);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShowVocabularyBook()
    {
        if (_isExiting)
        {
            return;
        }

        if (_vocabularyWindow is { IsVisible: true })
        {
            _vocabularyWindow.Activate();
            return;
        }

        _vocabularyWindow = new VocabularyBookWindow(
            _vocabularyBook);
        _vocabularyWindow.Closed += (_, _) =>
            _vocabularyWindow = null;
        _vocabularyWindow.Show();
        _vocabularyWindow.Activate();
    }

    private void ShowChineseToEnglish()
    {
        if (_isExiting || _translationService is null) return;
        _englishWindow ??= new ChineseToEnglishWindow(
            _translationService,
            BuildTranslationOptions,
            ShowSettings, reviewOptions: BuildReviewOptions);
        _englishWindow.ShowForInput();
    }

    private void ShowReading() => OpenReading(null);

    private void OpenSelection(ReadingSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() =>
        {
            _selectionController?.HideAfterTransfer();
            OpenReading(snapshot);
        });

    private ReadingWindow? OpenReading(ReadingSnapshot? selection, bool newWindow = false)
    {
        if (_isExiting || _readers is null || _translationService is null || _documentExportService is null) return null;
        var window = newWindow ? null : _readingWindows.LastOrDefault(w => selection is null ||
            (!w.HasDocument && !w.Busy && string.IsNullOrWhiteSpace(w.Home.InputBox.Text)));
        if (window is null)
        {
            window = new ReadingWindow(new ReadingServices(
                new DocumentTranslator(_readers.Readers, _translationService, BuildTranslationOptions),
                _readers.PageRenderer, _documentExportService,
                new ReadingAssistant(_translationService, BuildTranslationOptions, BuildReviewOptions,
                    () => _snapshot.CreateTranslationOptions(forLatex: true)),
                BuildTranslationOptions, () => _snapshot.Settings, () => _vocabularyBook.Count,
                LaunchReadingTool, _localOnly,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LightTranslate", "reader-cover.txt"), _localOnly ? null : _library));
            _readingWindows.Add(window);
            window.PublishTerms += terms => _sessionTerms = terms.ToArray();
            if (!_localOnly && _selectionController is not null)
            {
                window.ExcerptRequested += _selectionController.TranslateExcerpt;
                window.PreviewMouseDown += (_, _) => _selectionController.DismissExcerptCard();
                window.SetCollectedCount(_selectionController.ExcerptCount);
            }
            window.PeerRequested += (path, evidence) =>
            {
                var peer = OpenReading(null, newWindow: true);
                if (peer is not null) _ = peer.OpenCompanionAsync(path, evidence);
            };
            window.Closed += (_, _) => _readingWindows.Remove(window);
            window.Activated += (_, _) =>
            {
                _readingWindows.Remove(window);
                _readingWindows.Add(window);
            };
            window.Show();
        }
        if (selection is not null) _ = window.LoadTransferredAsync(selection);
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        return window;
    }

    internal ReadingWindow? WindowForSource(Guid id) =>
        _readingWindows.LastOrDefault(w => w.CurrentItem?.Id == id) ?? OpenReading(null, newWindow: true);

    private void LaunchReadingTool(string action)
    {
        if (_localOnly) return;
        switch (action)
        {
            case "Selections": OnSelectionEnabledChanged(!_snapshot.Settings.IsSelectionEnabled); break;
            case "Collected": _selectionController?.OpenExcerpts(); break;
            case "Layout": ShowDocumentTranslation(); break;
            case "Ocr": _ocrController?.StartCapture(); break;
            case "Extract": _ocrController?.ExtractOnly(); break;
            case "English": ShowChineseToEnglish(); break;
            case "Vocabulary": ShowVocabularyBook(); break;
            case "Settings": ShowSettings(); break;
        }
    }

    private static FallbackOcrService CreateOcr() => new(new WindowsMediaOcrEngine(),
        new TesseractOcrEngine(Path.Combine(AppContext.BaseDirectory, "tessdata")));

    /// <summary>
    /// 文档对照翻译的组合根：读取器（PDF / Markdown）→ 页渲染器 → 翻译编排 → 导出。
    /// 这里只装配，不含任何业务规则。
    /// </summary>
    private void BuildDocumentServices(IOcrService ocrService)
    {
        if (_translationService is null)
        {
            return;
        }

        var registry = DocumentReaderRegistry.CreateDefault(ocrService);
        _readers = registry;
        var renderer = registry.PageRenderer;
        var exporter = new DocumentExportService(
        [
            new PdfDocumentExporter(registry.Readers, renderer),
            new MarkdownDocumentExporter()
        ]);

        _documentPageRenderer = renderer;
        _documentExportService = exporter;
        _documentTranslationService = new DocumentTranslator(
            registry.Readers,
            _translationService,
            BuildTranslationOptions);
    }

    private void ShowDocumentTranslation()
    {
        if (_isExiting ||
            _documentTranslationService is null ||
            _documentPageRenderer is null ||
            _documentExportService is null)
        {
            return;
        }

        var path = PickDocumentPath();
        if (path is null)
        {
            return;
        }

        // 外部 BabelDOC 引擎：独立进程翻译 PDF，完成后打开生成的双语/仅译文 PDF。
        if (_snapshot.Settings.DocumentTranslationEngine ==
                DocumentTranslationEngine.BabelDoc &&
            string.Equals(
                Path.GetExtension(path),
                ".pdf",
                StringComparison.OrdinalIgnoreCase))
        {
            var options = _snapshot.CreateTranslationOptions();
            var external = new ExternalBabelDocWindow(
                path,
                options.Model,
                options.BaseUrl,
                options.ApiKey,
                options.ThinkingMode == ThinkingMode.Disabled);
            // 轻译常驻托盘时主窗口并未 Show 过；WPF 不允许把未显示的窗口设为 Owner，
            // 直接赋值会抛 InvalidOperationException 并结束进程。
            var owner = System.Windows.Application.Current.MainWindow;
            if (owner is { IsVisible: true })
            {
                external.Owner = owner;
            }
            else
            {
                external.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            external.ReadingRequested += OpenSelection;
            external.Show();
            return;
        }

        if (_snapshot.Settings.DocumentTranslationEngine ==
                DocumentTranslationEngine.BabelDoc &&
            !string.Equals(
                Path.GetExtension(path),
                ".pdf",
                StringComparison.OrdinalIgnoreCase))
        {
            System.Windows.MessageBox.Show(
                "BabelDOC 外部引擎只支持 PDF，当前文档将改用内置引擎。",
                "轻译",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        // 已装好的 PDF 阅读器不再重复打开同一篇文档，直接激活既有窗口。
        if (DocumentTranslationWindow.TryActivate(path)) return;

        var exportService = _documentExportService;
        _documentWindow = new DocumentTranslationWindow(
            _documentTranslationService,
            _documentPageRenderer,
            exportService.ExportAsync,
            () => _snapshot.Settings.DocumentExportFormat,
            () => _snapshot.Settings.DocumentViewMode,
            () => _snapshot.Settings.DocumentDualLayout);
        _documentWindow.ReadingRequested += OpenSelection;
        _documentWindow.Closed += (sender, _) =>
        {
            if (ReferenceEquals(_documentWindow, sender)) _documentWindow = null;
        };
        _documentWindow.Show();
        _documentWindow.OpenDocument(path);
    }

    private static string? PickDocumentPath()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要对照翻译的文档",
            Filter = "支持的文档 (*.pdf;*.md;*.markdown)|*.pdf;*.md;*.markdown"
                + "|PDF 文档 (*.pdf)|*.pdf"
                + "|Markdown 文档 (*.md;*.markdown)|*.md;*.markdown",
            CheckFileExists = true,
            Multiselect = false
        };
        return dialog.ShowDialog() == true
            ? dialog.FileName
            : null;
    }

    private void OnVocabularyBookChanged(
        object? sender,
        EventArgs e) =>
        Dispatcher.BeginInvoke(
            () => _trayIcon?.SetVocabularyCount(
                _vocabularyBook.Count));

    private void OnSettingsSaved(
        object? sender,
        SettingsSnapshot snapshot)
    {
        var previousSettings = _snapshot.Settings;
        var previousTranslation=BuildTranslationOptions();
        _snapshot = snapshot;
        ThemeManager.SetFollowingSystemTheme(
            snapshot.Settings.FollowSystemTheme);
        _trayIcon?.SetTheme(ThemeManager.IsDark);
        _selectionController?.SetEnabled(
            snapshot.Settings.IsSelectionEnabled);
        _selectionController?.SetDisabledApplications(
            snapshot.Settings.DisabledApplications);
        _selectionController?.ConfigureSelection(snapshot.Settings);
        _selectionController?.RefreshProfile(previousTranslation);
        _trayIcon?.SetSelectionEnabled(
            snapshot.Settings.IsSelectionEnabled);
        if (!RegisterHotkeys(snapshot.Settings))
        {
            RegisterHotkeys(previousSettings);
            _snapshot = snapshot with
            {
                Settings = snapshot.Settings with
                {
                    OcrHotkey = previousSettings.OcrHotkey,
                    ChineseToEnglishHotkey = previousSettings.ChineseToEnglishHotkey,
                    SelectionHotkey = previousSettings.SelectionHotkey,
                    DocumentHotkey = previousSettings.DocumentHotkey
                }
            };
            _ = PersistTraySettingAsync(_snapshot);
        }

        _trayIcon?.SetOcrHotkey(
            _snapshot.Settings.OcrHotkey);
        _trayIcon?.SetEnglishHotkey(
            _snapshot.Settings.ChineseToEnglishHotkey);
        _trayIcon?.SetDocumentHotkey(
            _snapshot.Settings.DocumentHotkey);
        _documentWindow?.ApplyPreferences(
            _snapshot.Settings.DocumentViewMode);
        foreach (var window in _readingWindows.ToArray()) window.RefreshSettings();
    }

    private void OnThemeChanged() =>
        _trayIcon?.SetTheme(ThemeManager.IsDark);

    private void OnSelectionEnabledChanged(bool enabled)
    {
        _snapshot = _snapshot with
        {
            Settings = _snapshot.Settings with
            {
                IsSelectionEnabled = enabled
            }
        };
        _selectionController?.SetEnabled(enabled);
        _trayIcon?.SetSelectionEnabled(enabled);
        _settingsWindow?.SyncSelectionEnabled(enabled);
        foreach (var reader in _readingWindows.ToArray()) reader.RefreshSettings();
        RegisterSelectionShortcut(_snapshot.Settings);
        _ = PersistTraySettingAsync(_snapshot);
    }

    // 拖动结束才写一次盘。开关关闭时直接返回，不在用户没启用这个功能的情况下
    // 偷偷攒一个尺寸——否则日后一打开开关，会突然套用一次他早已忘记的拖拽。
    private void OnCardResized(ScreenSize size)
    {
        if (!_snapshot.Settings.RememberCardSize || _isExiting)
        {
            return;
        }

        var sanitized = CardSizePolicy.Sanitize(size);
        if (sanitized is null ||
            sanitized == _snapshot.Settings.CardSize)
        {
            return;
        }

        _snapshot = _snapshot with
        {
            Settings = _snapshot.Settings with
            {
                CardSize = sanitized
            }
        };
        // 设置窗开着时它手里那份快照是旧的，而 SaveAndCloseAsync 是拿
        // _snapshot.Settings 打底再覆盖本页字段的——不同步的话，用户随后
        // 点「保存设置」会把刚拖出来的尺寸覆盖回旧值。
        _settingsWindow?.SyncCardSize(sanitized);
        _ = PersistTraySettingAsync(_snapshot);
    }

    private async Task PersistTraySettingAsync(SettingsSnapshot snapshot)
    {
        try
        {
            await _settingsRepository.SaveAsync(snapshot);
        }
        catch (Exception exception)
        {
            // 原生 IO 文案是英文且带绝对路径，不能直接弹给用户。
            var message = exception switch
            {
                StorageWriteRefusedException refused => refused.Message,
                IOException or UnauthorizedAccessException =>
                    "无法写入设置文件，请检查文件权限或磁盘是否可写。",
                _ => "无法保存设置，请稍后重试。"
            };
            _trayIcon?.ShowMessage("设置保存失败", message);
        }
    }

    private bool RegisterHotkeys(ApplicationSettings settings)
    {
        // 先释放各项，允许用户直接互换快捷键。
        _globalHotkey?.Unregister();
        _englishHotkey?.Unregister();
        _documentHotkey?.Unregister();
        _selectionHotkey?.Unregister();
        var ocrRegistered = RegisterHotkey(
            _globalHotkey, settings.OcrHotkey, "OCR 快捷键");
        var englishRegistered = RegisterHotkey(
            _englishHotkey, settings.ChineseToEnglishHotkey, "中译英快捷键");
        var documentRegistered = RegisterDocumentHotkey(
            _documentHotkey, settings.DocumentHotkey);
        var selected = RegisterSelectionShortcut(settings);
        return ocrRegistered && englishRegistered && documentRegistered && selected;
    }

    private bool RegisterSelectionShortcut(ApplicationSettings settings)
    {
        _selectionHotkey?.Unregister();
        if (!settings.IsSelectionEnabled)
        {
            _trayIcon?.SetSelectionHotkey("");
            return true;
        }
        var ok = _selectionHotkey is not null &&
            HotkeyGestureParser.TryParseDocumentHotkey(settings.SelectionHotkey, out var key) &&
            _selectionHotkey.TryRegister(key!, out _);
        _trayIcon?.SetSelectionHotkey(ok ? settings.SelectionHotkey : "");
        if (!ok)
        {
            _trayIcon?.ShowMessage("选区直译快捷键不可用",
                settings.SelectionHotkey + " 已占用，请在划词设置中更换。");
        }
        return ok;
    }

    /// <summary>
    /// 文档对照翻译的快捷键是组合键（Ctrl+Alt+字母），解析入口与单功能键不同，
    /// 因此单独一个注册方法，失败文案也带上"可在设置中更换"的指路。
    /// </summary>
    private bool RegisterDocumentHotkey(
        GlobalHotkeyService? service,
        string hotkeyText)
    {
        if (service is null)
        {
            return false;
        }

        if (!HotkeyGestureParser.TryParseDocumentHotkey(
                hotkeyText,
                out var gesture))
        {
            _trayIcon?.ShowMessage(
                "文档翻译快捷键",
                "格式无效：请使用 Ctrl+Alt+字母/数字，例如 Ctrl+Alt+D。");
            return false;
        }

        if (!service.TryRegister(gesture!, out var errorMessage))
        {
            _trayIcon?.ShowMessage(
                "文档翻译快捷键",
                $"{hotkeyText}：{errorMessage ?? "快捷键注册失败。"} 可在设置中更换，也可从托盘菜单打开。");
            return false;
        }

        return true;
    }

    private bool RegisterHotkey(
        GlobalHotkeyService? service,
        string hotkeyText,
        string title)
    {
        if (service is null)
        {
            return false;
        }

        if (!HotkeyGestureParser.TryParse(
                hotkeyText,
                out var gesture))
        {
            _trayIcon?.ShowMessage(
                title,
                "快捷键格式无效，请在设置中重新选择。");
            return false;
        }

        if (!service.TryRegister(
                gesture!,
                out var errorMessage))
        {
            _trayIcon?.ShowMessage(
                title,
                $"{hotkeyText}：{errorMessage ?? "快捷键注册失败。"} 可在设置中更换，也可从托盘菜单打开。");
            return false;
        }

        return true;
    }

    /// <summary>
    /// 下拉框关闭时拦下滚轮，并转交给外层滚动区。
    /// WPF 的 ComboBox 在曾经获得键盘焦点后会一直响应滚轮换项，而设置页里
    /// 「换项」并不是无害的：ProfileComboBox 会重建整个表单并取消进行中的连接
    /// 测试，InstalledApplicationsComboBox 会把光标经过的程序直接写进软件禁用
    /// 名单。用户在滚动页面时并不期望发生这些，而且每次换项都要重建表单，
    /// 表现为明显卡顿。下拉展开时滚轮仍用于滚动列表。
    /// </summary>
    private void ComboBox_OnPreviewMouseWheel(
        object sender,
        System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox comboBox ||
            comboBox.IsDropDownOpen)
        {
            return;
        }

        e.Handled = true;

        // 预览事件被标记处理后，冒泡的 MouseWheel 不会再发出，滚动区因此收不到
        // 这一次滚动。手动向上转发一次，页面才会跟着滚。
        var forwarded = new System.Windows.Input.MouseWheelEventArgs(
            e.MouseDevice,
            e.Timestamp,
            e.Delta)
        {
            RoutedEvent = System.Windows.UIElement.MouseWheelEvent
        };
        if (FindScrollableAncestor(comboBox) is { } ancestor)
        {
            ancestor.RaiseEvent(forwarded);
        }
    }

    private static System.Windows.UIElement? FindScrollableAncestor(
        System.Windows.DependencyObject element)
    {
        var current = System.Windows.Media.VisualTreeHelper.GetParent(element);
        while (current is not null)
        {
            if (current is System.Windows.UIElement uiElement)
            {
                return uiElement;
            }

            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        var readers = _readingWindows.ToArray();
        if (_selectionController?.ExcerptCount > 0 && System.Windows.MessageBox.Show(
                "摘录夹还有未整理的文字。退出将清空这些内容，仍要退出吗？", "轻译",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (readers.Any(reader => !reader.ConfirmExit())) return;
        var pads = Windows.OfType<NotebookWindow>().ToArray();
        if (pads.Any(pad => !pad.ConfirmClose())) return;
        foreach (var pad in pads) pad.CloseForExit();
        _isExiting = true;
        foreach (var reader in readers) reader.CloseForExit();
        _settingsWindow?.Close();
        _vocabularyWindow?.Close();
        _englishWindow?.CloseForExit();
        Shutdown();
    }
}
