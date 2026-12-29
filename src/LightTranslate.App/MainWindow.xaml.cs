using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Input;
using LightTranslate.Core.Ocr;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Translation;
using LightTranslate.DocumentTranslation;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Selection;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Storage;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.App;

public partial class MainWindow : Window
{
    private static readonly SettingChoice[] ThinkingModeChoices =
    [
        new("服务默认（不发送）", ThinkingMode.ProviderDefault),
        new("关闭", ThinkingMode.Disabled),
        new("开启", ThinkingMode.Enabled)
    ];
    private static readonly SettingChoice[] ReasoningEffortChoices =
    [
        new("服务默认（不发送）",
            ReasoningEffortLevel.ProviderDefault),
        new("none（不思考）", ReasoningEffortLevel.None),
        new("minimal（极低）", ReasoningEffortLevel.Minimal),
        new("low（低）", ReasoningEffortLevel.Low),
        new("medium（中）", ReasoningEffortLevel.Medium),
        new("high（高）", ReasoningEffortLevel.High),
        new("xhigh（很高）", ReasoningEffortLevel.XHigh),
        new("max（最高）", ReasoningEffortLevel.Max)
    ];
    private static readonly string[] OcrHotkeyChoices =
        Enumerable.Range(1, 11)
            .Select(number => $"F{number}")
            .ToArray();
    private static readonly SettingChoice[] DocumentViewModeChoices =
        DocumentViewModePolicy.All
            .Select(mode => new SettingChoice(
                DocumentViewModePolicy.Describe(mode),
                mode))
            .ToArray();
    private static readonly SettingChoice[] DocumentExportFormatChoices =
    [
        new("PDF（默认，保版面）", DocumentExportFormat.Pdf),
        new("Markdown（可继续编辑）", DocumentExportFormat.Markdown)
    ];
    private static readonly SettingChoice[] DocumentDualLayoutChoices =
        DocumentDualLayoutPolicy.Options
            .Select(layout => new SettingChoice(
                DocumentDualLayoutPolicy.Describe(layout),
                layout))
            .ToArray();

    private static readonly SettingChoice[] DocumentEngineChoices =
        DocumentTranslationEnginePolicy.All
            .Select(engine => new SettingChoice(
                DocumentTranslationEnginePolicy.Describe(engine),
                engine))
            .ToArray();

    private readonly UserSettingsRepository _settingsRepository;
    private readonly StartupRegistrationService _startupRegistration;
    private readonly ITranslationService _translationService;
    private readonly OcrServiceStatus _ocrStatus;
    private readonly IReadOnlyList<InstalledApplicationInfo>
        _installedApplications;
    private readonly bool _isOnboarding;
    private readonly ObservableCollection<EditableTranslationProfile>
        _profiles = [];
    private SettingsSnapshot _snapshot;
    private CancellationTokenSource? _testCancellation;
    private EditableTranslationProfile? _currentProfile;
    private bool _isLoadingProfile;

    public MainWindow(
        SettingsSnapshot snapshot,
        UserSettingsRepository settingsRepository,
        StartupRegistrationService startupRegistration,
        ITranslationService translationService,
        OcrServiceStatus ocrStatus,
        IReadOnlyList<InstalledApplicationInfo>
            installedApplications)
    {
        _snapshot = snapshot;
        _settingsRepository = settingsRepository;
        _startupRegistration = startupRegistration;
        _translationService = translationService;
        _ocrStatus = ocrStatus;
        _installedApplications = installedApplications;
        _isOnboarding = !snapshot.Settings.HasCompletedOnboarding;

        InitializeComponent();
        if (SystemParameters.WorkArea.Height > 0)
            Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 32));
        NavModel.IsChecked = true;
        PopulateFields();
        ShowRecoveryNotice();
        Closed += OnClosed;
    }

    // A recovered settings file shows up as "everything went back to default",
    // which reads as user error unless the window says what actually happened
    // and where the original was preserved.
    private void ShowRecoveryNotice()
    {
        var messages = new List<string>();
        if (_settingsRepository.IsWriteRefused)
        {
            messages.Add(
                "设置文件当前无法读取（可能正被其他程序占用）。为避免覆盖原有数据，"
                + "本次运行不会保存任何设置改动；请关闭占用该文件的程序后重新启动轻译。");
        }
        else if (_settingsRepository.RecoveredFromUnreadableFile)
        {
            messages.Add(string.IsNullOrWhiteSpace(
                    _settingsRepository.LastBackupPath)
                ? "设置文件无法读取，已改用默认设置。"
                : $"设置文件无法读取，原文件已备份到：{_settingsRepository.LastBackupPath}");
        }

        if (_settingsRepository.HasUnreadableCredential)
        {
            messages.Add(
                "已保存的 API Key 无法解密，请重新填写后再保存。"
                + "在您重新填写之前，原有凭据文件不会被覆盖。");
        }

        if (messages.Count == 0)
        {
            return;
        }

        RecoveryBannerText.Text = string.Join(
            Environment.NewLine,
            messages);
        RecoveryBanner.Visibility = Visibility.Visible;
    }

    public event EventHandler<SettingsSnapshot>? SettingsSaved;

    public event EventHandler? OcrRequested;

    /// <summary>设置页点「打开文档对照翻译」时触发。</summary>
    public event EventHandler? DocumentTranslationRequested;
    public event EventHandler? ReadingRequested;
    internal void SyncSelectionEnabled(bool enabled) => SelectionEnabledCheckBox.IsChecked = enabled;

    private void OpenReading_OnClick(object sender, RoutedEventArgs e) =>
        ReadingRequested?.Invoke(this, EventArgs.Empty);

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string group }) return;
        var section = group switch
        {
            "Shortcut" => ShortcutSection,
            "Document" => DocumentSection,
            "System" => SystemSection,
            _ => ModelSection
        };
        SettingsScroll.ScrollToVerticalOffset(section.TranslatePoint(new System.Windows.Point(), Groups).Y);
    }

    private void SettingsScroll_Changed(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != SettingsScroll || !IsLoaded) return;
        var y = SettingsScroll.VerticalOffset + 18;
        var active = SettingsScroll.ScrollableHeight > 0 &&
                     SettingsScroll.VerticalOffset >= SettingsScroll.ScrollableHeight - 1 ? NavSystem :
            y >= DocumentSection.TranslatePoint(new System.Windows.Point(), Groups).Y ? NavDocument :
            y >= ShortcutSection.TranslatePoint(new System.Windows.Point(), Groups).Y ? NavShortcut : NavModel;
        active.IsChecked = true;
    }

    private void PopulateFields()
    {
        ThinkingModeComboBox.ItemsSource = ThinkingModeChoices;
        ReasoningEffortComboBox.ItemsSource =
            ReasoningEffortChoices;
        OcrHotkeyComboBox.ItemsSource = OcrHotkeyChoices;
        EnglishHotkeyComboBox.ItemsSource = OcrHotkeyChoices;
        foreach (var profile in _snapshot.Settings.TranslationProfiles)
        {
            _profiles.Add(new EditableTranslationProfile(
                profile,
                _snapshot.GetApiKey(profile.Id)));
        }

        ProfileComboBox.ItemsSource = _profiles;
        ProfileComboBox.SelectedItem =
            _profiles.FirstOrDefault(profile =>
                string.Equals(
                    profile.Id,
                    _snapshot.Settings.ActiveTranslationProfileId,
                    StringComparison.Ordinal)) ??
            _profiles.First();
        UpdateProfileButtons();
        SelectionEnabledCheckBox.IsChecked =
            _snapshot.Settings.IsSelectionEnabled;
        DomainBox.ItemsSource = Enum.GetValues<TranslationDomain>().Select(TranslationExpertise.Name).ToArray();
        DomainBox.SelectedIndex = (int)_snapshot.Settings.TranslationDomain;
        PresentationBox.SelectedIndex = (int)_snapshot.Settings.SelectionPresentation;
        SelectionHotkeyBox.Text = _snapshot.Settings.SelectionHotkey;
        CleanSelectionBox.IsChecked = _snapshot.Settings.CleanPdfSelections;
        ChineseSelectionBox.IsChecked = _snapshot.Settings.IncludeChineseSelections;
        LocalWordBox.IsChecked = _snapshot.Settings.PreferLocalWords;
        DisabledApplicationsBox.Text = string.Join(
            Environment.NewLine,
            SelectionAppPolicy.NormalizeEntries(
                _snapshot.Settings.DisabledApplications));
        InstalledApplicationsComboBox.ItemsSource =
            _installedApplications;
        InstalledApplicationsStatusText.Text =
            _installedApplications.Count == 0
                ? "未找到可映射到进程名的已安装程序，仍可在下方手动填写。"
                : $"已找到 {_installedApplications.Count} 个程序；选择后自动加入名单。";
        OcrHotkeyComboBox.SelectedItem =
            OcrHotkeyChoices.Contains(
                _snapshot.Settings.OcrHotkey,
                StringComparer.OrdinalIgnoreCase)
                ? _snapshot.Settings.OcrHotkey.ToUpperInvariant()
                : ApplicationSettings.DefaultOcrHotkey;
        OcrStatusText.Text = _ocrStatus.Description;
        EnglishHotkeyComboBox.SelectedItem =
            _snapshot.Settings.ChineseToEnglishHotkey;
        DocumentHotkeyBox.Text = _snapshot.Settings.DocumentHotkey;
        DocumentViewModeComboBox.ItemsSource = DocumentViewModeChoices;
        DocumentViewModeComboBox.SelectedItem =
            DocumentViewModeChoices.FirstOrDefault(choice =>
                choice.Value is DocumentViewMode mode &&
                mode == _snapshot.Settings.DocumentViewMode) ??
            DocumentViewModeChoices[0];
        DocumentExportFormatComboBox.ItemsSource =
            DocumentExportFormatChoices;
        DocumentExportFormatComboBox.SelectedItem =
            DocumentExportFormatChoices.FirstOrDefault(choice =>
                choice.Value is DocumentExportFormat format &&
                format == _snapshot.Settings.DocumentExportFormat) ??
            DocumentExportFormatChoices[0];
        DocumentDualLayoutComboBox.ItemsSource = DocumentDualLayoutChoices;
        DocumentDualLayoutComboBox.SelectedItem =
            DocumentDualLayoutChoices.FirstOrDefault(choice =>
                choice.Value is DocumentDualLayout dualLayout &&
                dualLayout == _snapshot.Settings.DocumentDualLayout) ??
            DocumentDualLayoutChoices[0];
        DocumentEngineComboBox.ItemsSource = DocumentEngineChoices;
        DocumentEngineComboBox.SelectedItem =
            DocumentEngineChoices.FirstOrDefault(choice =>
                choice.Value is DocumentTranslationEngine engine &&
                engine == _snapshot.Settings.DocumentTranslationEngine) ??
            DocumentEngineChoices[0];
        RefreshBabelDocStatus();
        var statusInk = _ocrStatus.IsAvailable ? "SuccessBrush" : "DangerBrush";
        var statusTint = _ocrStatus.IsAvailable ? "SuccessSoftBrush" : "DangerSoftBrush";
        OcrStatusText.SetResourceReference(ForegroundProperty, statusInk);
        OcrStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, statusInk);
        OcrStatusBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, statusTint);
        OcrStatusBorder.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, statusTint);
        LatexScreenshotCheckBox.IsChecked =
            _snapshot.Settings.LatexSendScreenshot;
        LatexProfileComboBox.ItemsSource = _profiles;
        ReviewProfileBox.ItemsSource = _profiles;
        ReviewProfileBox.SelectedItem = _profiles.FirstOrDefault(profile =>
            profile.Id == _snapshot.Settings.ReviewProfileId) ?? _currentProfile;
        UseReviewer.IsChecked = _snapshot.Settings.ReviewProfileId.Length > 0;
        LatexProfileComboBox.SelectedItem = _profiles.FirstOrDefault(profile =>
            profile.Id == _snapshot.Settings.LatexTranslationProfileId) ??
            _currentProfile;
        SeparateLatexProfileCheckBox.IsChecked =
            !string.IsNullOrEmpty(_snapshot.Settings.LatexTranslationProfileId);
        RememberCardSizeCheckBox.IsChecked =
            _snapshot.Settings.RememberCardSize;
        FollowThemeCheckBox.IsChecked =
            _snapshot.Settings.FollowSystemTheme;

        try
        {
            StartupCheckBox.IsChecked =
                _startupRegistration.IsEnabled();
        }
        catch (UnauthorizedAccessException)
        {
            StartupCheckBox.IsChecked =
                _snapshot.Settings.StartWithWindows;
        }

        if (_isOnboarding)
        {
            Title = "欢迎使用轻译";
            HeaderTitle.Text = "欢迎使用轻译";
            HeaderSubtitle.Text =
                "配置翻译模型，或先打开研读台，在本机读论文。";
            LaterButton.Visibility = Visibility.Visible;
            SaveButton.Content = "保存并开始使用";
        }
    }

    private void ProfileComboBox_OnSelectionChanged(
        object sender,
        System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isLoadingProfile)
        {
            return;
        }

        _testCancellation?.Cancel();
        CaptureCurrentProfile();
        _currentProfile =
            ProfileComboBox.SelectedItem as EditableTranslationProfile;
        if (_currentProfile is not null)
        {
            PopulateProfileFields(_currentProfile);
        }

        ConnectionStatusText.Text =
            "保存前可先验证当前配置是否可用";
        ConnectionStatusText.Foreground =
            (System.Windows.Media.Brush)FindResource("MutedTextBrush");
        UpdateProfileButtons();
    }

    private void ProfileNameBox_OnTextChanged(
        object sender,
        System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!_isLoadingProfile && _currentProfile is not null)
        {
            _currentProfile.Name = ProfileNameBox.Text;
        }
    }

    private void AddProfileButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        if (_profiles.Count >= 30)
        {
            SaveStatusText.Text =
                "最多可以保存 30 套模型配置。";
            return;
        }

        CaptureCurrentProfile();
        var profile = new EditableTranslationProfile(
            Guid.NewGuid().ToString("N"),
            CreateUniqueProfileName(),
            string.Empty,
            string.Empty,
            string.Empty,
            ThinkingMode.Disabled,
            ReasoningEffortLevel.ProviderDefault);
        _profiles.Add(profile);
        ProfileComboBox.SelectedItem = profile;
        ProfileNameBox.Focus();
        ProfileNameBox.SelectAll();
        SaveStatusText.Text =
            "已新建配置，请填写接口信息后保存设置。";
        UpdateProfileButtons();
    }

    private void DeleteProfileButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentProfile is null || _profiles.Count <= 1)
        {
            SaveStatusText.Text = "至少需要保留一套模型配置。";
            return;
        }

        var result = System.Windows.MessageBox.Show(
            $"确定删除“{DisplayProfileName(_currentProfile)}”吗？",
            "删除模型配置",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        if (ReferenceEquals(LatexProfileComboBox.SelectedItem, _currentProfile))
        {
            SeparateLatexProfileCheckBox.IsChecked = false;
        }
        var removedIndex = _profiles.IndexOf(_currentProfile);
        if (ReferenceEquals(ReviewProfileBox.SelectedItem, _currentProfile))
            UseReviewer.IsChecked = false;
        _profiles.Remove(_currentProfile);
        _currentProfile = null;
        ProfileComboBox.SelectedIndex = Math.Min(
            removedIndex,
            _profiles.Count - 1);
        SaveStatusText.Text =
            "配置已从列表移除，保存设置后生效。";
        UpdateProfileButtons();
    }

    private void PopulateProfileFields(
        EditableTranslationProfile profile)
    {
        _isLoadingProfile = true;
        try
        {
            ProfileNameBox.Text = profile.Name;
            ApiKeyBox.Password = profile.ApiKey;
            BaseUrlBox.Text = profile.BaseUrl;
            ModelBox.Text = profile.Model;
            ThinkingModeComboBox.SelectedValue =
                profile.ThinkingMode;
            ReasoningEffortComboBox.SelectedValue =
                profile.ReasoningEffort;
        }
        finally
        {
            _isLoadingProfile = false;
        }
    }

    private void CaptureCurrentProfile()
    {
        if (_currentProfile is null || _isLoadingProfile)
        {
            return;
        }

        _currentProfile.Name = ProfileNameBox.Text;
        _currentProfile.ApiKey = ApiKeyBox.Password;
        _currentProfile.BaseUrl = BaseUrlBox.Text;
        _currentProfile.Model = ModelBox.Text;
        _currentProfile.ThinkingMode =
            ThinkingModeComboBox.SelectedValue is ThinkingMode mode
                ? mode
                : ThinkingMode.ProviderDefault;
        _currentProfile.ReasoningEffort =
            ReasoningEffortComboBox.SelectedValue is
                ReasoningEffortLevel effort
                ? effort
                : ReasoningEffortLevel.ProviderDefault;
    }

    private string CreateUniqueProfileName()
    {
        const string baseName = "新模型配置";
        var candidate = baseName;
        var suffix = 2;
        while (_profiles.Any(profile =>
                   string.Equals(
                       profile.Name.Trim(),
                       candidate,
                       StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseName} {suffix++}";
        }

        return candidate;
    }

    private void UpdateProfileButtons()
    {
        AddProfileButton.IsEnabled = _profiles.Count < 30;
        DeleteProfileButton.IsEnabled = _profiles.Count > 1;
    }

    private async void TestButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        _testCancellation?.Cancel();
        _testCancellation?.Dispose();
        _testCancellation = new CancellationTokenSource();
        TestButton.IsEnabled = false;
        ConnectionStatusText.Foreground =
            (System.Windows.Media.Brush)FindResource("MutedTextBrush");
        ConnectionStatusText.Text = "正在测试连接…";

        try
        {
            var result = await _translationService.TestConnectionAsync(
                BuildTranslationOptions(),
                _testCancellation.Token);
            ConnectionStatusText.Foreground =
                (System.Windows.Media.Brush)FindResource("SuccessBrush");
            ConnectionStatusText.Text =
                $"连接成功 · 实际响应模型：{result.ResponseModel}";
        }
        catch (OperationCanceledException)
        {
            ConnectionStatusText.Text = "连接测试已取消。";
        }
        catch (TranslationException exception)
        {
            ConnectionStatusText.Foreground =
                (System.Windows.Media.Brush)FindResource("DangerBrush");
            ConnectionStatusText.Text = exception.UserMessage;
        }
        catch (Exception)
        {
            ConnectionStatusText.Foreground =
                (System.Windows.Media.Brush)FindResource("DangerBrush");
            ConnectionStatusText.Text = "连接测试失败，请检查设置。";
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private async void SaveButton_OnClick(
        object sender,
        RoutedEventArgs e) =>
        await SaveAndCloseAsync();

    private async void LaterButton_OnClick(
        object sender,
        RoutedEventArgs e) =>
        await SaveAndCloseAsync();

    private void StartOcrButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        Close();
        OcrRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OpenDocumentTranslationButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        Close();
        DocumentTranslationRequested?.Invoke(this, EventArgs.Empty);
    }

    private void InstallBabelDocButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        var wizard = new BabelDocSetupWindow
        {
            Owner = this
        };
        wizard.ShowDialog();
        RefreshBabelDocStatus();
        if (!wizard.Installed)
        {
            return;
        }

        DocumentEngineComboBox.SelectedItem = DocumentEngineChoices
            .FirstOrDefault(choice =>
                choice.Value is DocumentTranslationEngine engine &&
                engine == DocumentTranslationEngine.BabelDoc);
    }

    private void RefreshBabelDocStatus()
    {
        if (BabelDocStatusText is null)
        {
            return;
        }

        var executable = BabelDocTranslationService.FindExecutable();
        BabelDocStatusText.Text = executable is null
            ? "未检测到 BabelDOC，点击左侧按钮一键安装。"
            : "已安装 BabelDOC。";
        BabelDocStatusText.SetResourceReference(ForegroundProperty,
            executable is null ? "MutedTextBrush" : "SuccessBrush");
    }

    private void RestoreDisabledApplicationsButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        DisabledApplicationsBox.Text = string.Join(
            Environment.NewLine,
            SelectionAppPolicy.RecommendedDisabledApplications);
        InstalledApplicationsStatusText.Text =
            "已恢复推荐的终端禁用项。";
    }

    private void InstalledApplicationsComboBox_OnSelectionChanged(
        object sender,
        System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (InstalledApplicationsComboBox.SelectedItem is not
            InstalledApplicationInfo application)
        {
            return;
        }

        var current = SelectionAppPolicy.ParseEntries(
            DisabledApplicationsBox.Text);
        if (current.Contains(
                application.ProcessName,
                StringComparer.OrdinalIgnoreCase))
        {
            InstalledApplicationsStatusText.Text =
                $"{application.DisplayName} 已在禁用名单中。";
        }
        else
        {
            var updated = SelectionAppPolicy.NormalizeEntries(
                current.Append(application.ProcessName));
            if (!updated.Contains(
                    application.ProcessName,
                    StringComparer.OrdinalIgnoreCase))
            {
                InstalledApplicationsStatusText.Text =
                    "禁用名单已达到 200 项上限。";
            }
            else
            {
                DisabledApplicationsBox.Text = string.Join(
                    Environment.NewLine,
                    updated);
                DisabledApplicationsBox.ScrollToEnd();
                InstalledApplicationsStatusText.Text =
                    $"已加入 {application.DisplayName}（{application.ProcessName}.exe）。";
            }
        }

        InstalledApplicationsComboBox.SelectedIndex = -1;
    }

    private async Task SaveAndCloseAsync()
    {
        SaveButton.IsEnabled = false;
        LaterButton.IsEnabled = false;
        SaveStatusText.Text = string.Empty;

        try
        {
            CaptureCurrentProfile();
            if (_currentProfile is null)
            {
                throw new ArgumentException("请选择一套模型配置。");
            }

            ValidateProfiles();

            if (UseReviewer.IsChecked == true && ReviewProfileBox.SelectedItem is not EditableTranslationProfile)
                throw new ArgumentException("请为专业精校指定一个模型配置。");
            if (SeparateLatexProfileCheckBox.IsChecked == true &&
                LatexProfileComboBox.SelectedItem is not EditableTranslationProfile)
            {
                throw new ArgumentException("请选择公式转换使用的模型配置。");
            }

            if (!HotkeyGestureParser.TryParse(
                    OcrHotkeyComboBox.SelectedItem as string,
                    out var hotkey))
            {
                throw new ArgumentException(
                    "请选择一个 OCR 快捷键（F1–F11）。");
            }

            var activeProfile = _currentProfile;
            if (!HotkeyGestureParser.TryParse(
                    EnglishHotkeyComboBox.SelectedItem as string,
                    out var englishHotkey))
            {
                throw new ArgumentException("请选择一个中译英快捷键（F1–F11）。");
            }
            if (hotkey!.VirtualKey == englishHotkey!.VirtualKey)
            {
                throw new ArgumentException("中译英与 OCR 需要使用不同的快捷键。");
            }

            if (!HotkeyGestureParser.TryParseDocumentHotkey(
                    DocumentHotkeyBox.Text,
                    out var documentHotkey))
            {
                throw new ArgumentException(
                    "文档翻译快捷键格式无效：请使用 Ctrl+Alt 加一个字母或数字，例如 Ctrl+Alt+D。");
            }

            if (HotkeyGestureParser.AreEquivalent(hotkey, documentHotkey) ||
                HotkeyGestureParser.AreEquivalent(englishHotkey, documentHotkey))
            {
                throw new ArgumentException(
                    "文档翻译快捷键不能与 OCR 或中译英快捷键相同。");
            }

            if (!HotkeyGestureParser.TryParseDocumentHotkey(SelectionHotkeyBox.Text, out var quickKey) ||
                HotkeyGestureParser.AreEquivalent(quickKey, documentHotkey))
                throw new ArgumentException("选区直译须使用 Ctrl+Alt 加一个字母或数字，不能与文档翻译重复。");

            if (DocumentViewModeComboBox.SelectedItem is not
                    SettingChoice { Value: DocumentViewMode viewMode })
            {
                throw new ArgumentException("请选择打开文档时的默认视图。");
            }

            if (DocumentExportFormatComboBox.SelectedItem is not
                    SettingChoice { Value: DocumentExportFormat exportFormat })
            {
                throw new ArgumentException("请选择默认导出格式。");
            }

            if (DocumentDualLayoutComboBox.SelectedItem is not
                    SettingChoice { Value: DocumentDualLayout dualLayout })
            {
                throw new ArgumentException("请选择双语 PDF 的对照排布。");
            }

            if (DocumentEngineComboBox.SelectedItem is not
                    SettingChoice { Value: DocumentTranslationEngine documentEngine })
            {
                throw new ArgumentException("请选择文档翻译引擎。");
            }
            var profileSettings = _profiles
                .Select(profile => profile.ToSettings())
                .ToArray();
            var settings = _snapshot.Settings with
            {
                ActiveTranslationProfileId = activeProfile.Id,
                ReviewProfileId = UseReviewer.IsChecked == true &&
                    ReviewProfileBox.SelectedItem is EditableTranslationProfile reviewer ? reviewer.Id : "",
                LatexTranslationProfileId =
                    SeparateLatexProfileCheckBox.IsChecked == true &&
                    LatexProfileComboBox.SelectedItem is EditableTranslationProfile latexProfile
                        ? latexProfile.Id : string.Empty,
                TranslationProfiles = profileSettings,
                BaseUrl = activeProfile.BaseUrl.Trim(),
                Model = activeProfile.Model.Trim(),
                UseDeepSeekNonThinking =
                    activeProfile.ThinkingMode ==
                    ThinkingMode.Disabled,
                IsSelectionEnabled =
                    SelectionEnabledCheckBox.IsChecked == true,
                SelectionHotkey = HotkeyGestureParser.Format(quickKey!),
                TranslationDomain = (TranslationDomain)Math.Max(0, DomainBox.SelectedIndex),
                SelectionPresentation = (SelectionPresentation)Math.Max(0, PresentationBox.SelectedIndex),
                IncludeChineseSelections = ChineseSelectionBox.IsChecked == true,
                CleanPdfSelections = CleanSelectionBox.IsChecked == true,
                PreferLocalWords = LocalWordBox.IsChecked == true,
                DisabledApplications =
                    SelectionAppPolicy.ParseEntries(
                        DisabledApplicationsBox.Text),
                OcrHotkey = hotkey!.DisplayText,
                ChineseToEnglishHotkey = englishHotkey.DisplayText,
                DocumentHotkey = HotkeyGestureParser.Format(documentHotkey!),
                DocumentViewMode = viewMode,
                DocumentExportFormat = exportFormat,
                DocumentDualLayout = dualLayout,
                DocumentTranslationEngine = documentEngine,
                LatexSendScreenshot =
                    LatexScreenshotCheckBox.IsChecked == true,
                RememberCardSize =
                    RememberCardSizeCheckBox.IsChecked == true,
                FollowSystemTheme =
                    FollowThemeCheckBox.IsChecked == true,
                StartWithWindows =
                    StartupCheckBox.IsChecked == true,
                HasCompletedOnboarding = true
            };
            var updated = new SettingsSnapshot(
                settings,
                _profiles.ToDictionary(
                    profile => profile.Id,
                    profile => profile.ApiKey.Trim(),
                    StringComparer.Ordinal));

            // Persist before touching the registry. Writing the Run key first
            // meant a storage failure left the registry changed while the
            // settings file still held the old value, and the user was told
            // the startup entry was the problem.
            try
            {
                await _settingsRepository.SaveAsync(updated);
            }
            catch (StorageWriteRefusedException refused)
            {
                SaveStatusText.Text = refused.Message;
                return;
            }
            catch (UnauthorizedAccessException)
            {
                SaveStatusText.Text =
                    "无法写入设置文件，请检查文件权限或磁盘是否可写。";
                return;
            }
            catch (IOException)
            {
                SaveStatusText.Text = "无法保存设置，请稍后重试。";
                return;
            }

            _snapshot = updated;
            SettingsSaved?.Invoke(this, updated);

            try
            {
                _startupRegistration.SetEnabled(
                    settings.StartWithWindows,
                    Environment.ProcessPath ??
                    Process.GetCurrentProcess().MainModule?.FileName ??
                    throw new InvalidOperationException(
                        "无法确定应用程序路径。"),
                    System.Reflection.Assembly
                        .GetEntryAssembly()?.Location);
            }
            catch (UnauthorizedAccessException)
            {
                SaveStatusText.Text =
                    "设置已保存，但无法修改开机启动设置，请检查系统权限。";
                return;
            }
            catch (IOException)
            {
                SaveStatusText.Text =
                    "设置已保存，但无法修改开机启动设置，请稍后重试。";
                return;
            }

            Close();
        }
        catch (ArgumentException exception)
        {
            SaveStatusText.Text = exception.Message;
        }
        catch (Exception)
        {
            SaveStatusText.Text = "无法保存设置，请稍后重试。";
        }
        finally
        {
            SaveButton.IsEnabled = true;
            LaterButton.IsEnabled = true;
        }
    }

    private TranslationServiceOptions BuildTranslationOptions() =>
        new()
        {
            ApiKey = ApiKeyBox.Password.Trim(),
            BaseUrl = BaseUrlBox.Text.Trim(),
            Model = ModelBox.Text.Trim(),
            ThinkingMode =
                ThinkingModeComboBox.SelectedValue is
                    ThinkingMode mode
                    ? mode
                    : ThinkingMode.ProviderDefault,
            ReasoningEffort =
                ReasoningEffortComboBox.SelectedValue is
                    ReasoningEffortLevel effort
                    ? effort
                    : ReasoningEffortLevel.ProviderDefault
        };

    private void ValidateProfiles()
    {
        if (_profiles.Count > 30)
        {
            throw new ArgumentException(
                "最多可以保存 30 套模型配置。");
        }

        var usedNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _profiles)
        {
            profile.Name = profile.Name.Trim();
            profile.BaseUrl = profile.BaseUrl.Trim();
            profile.Model = profile.Model.Trim();
            profile.ApiKey = profile.ApiKey.Trim();

            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                throw new ArgumentException("配置名称不能为空。");
            }

            if (profile.Name.Length > 60)
            {
                throw new ArgumentException(
                    $"配置名称“{profile.Name}”超过 60 个字符。");
            }

            if (!usedNames.Add(profile.Name))
            {
                throw new ArgumentException(
                    $"配置名称“{profile.Name}”重复，请使用不同名称。");
            }

            try
            {
                _ = ApiEndpointBuilder.Build(profile.BaseUrl);
            }
            catch (ArgumentException)
            {
                throw new ArgumentException(
                    $"配置“{profile.Name}”的 Base URL 无效。");
            }

            if (string.IsNullOrWhiteSpace(profile.Model))
            {
                throw new ArgumentException(
                    $"配置“{profile.Name}”的模型名称不能为空。");
            }
        }
    }

    private static string DisplayProfileName(
        EditableTranslationProfile profile) =>
        string.IsNullOrWhiteSpace(profile.Name)
            ? "未命名配置"
            : profile.Name.Trim();

    private void OnClosed(object? sender, EventArgs e)
    {
        _testCancellation?.Cancel();
        _testCancellation?.Dispose();
    }

    public sealed class EditableTranslationProfile :
        INotifyPropertyChanged
    {
        private string _name;

        internal EditableTranslationProfile(
            TranslationProfileSettings settings,
            string apiKey)
            : this(
                settings.Id,
                settings.Name,
                apiKey,
                settings.BaseUrl,
                settings.Model,
                settings.ThinkingMode,
                settings.ReasoningEffort)
        {
        }

        internal EditableTranslationProfile(
            string id,
            string name,
            string apiKey,
            string baseUrl,
            string model,
            ThinkingMode thinkingMode,
            ReasoningEffortLevel reasoningEffort)
        {
            Id = id;
            _name = name;
            ApiKey = apiKey;
            BaseUrl = baseUrl;
            Model = model;
            ThinkingMode = thinkingMode;
            ReasoningEffort = reasoningEffort;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        internal string Id { get; }

        public string Name
        {
            get => _name;
            set
            {
                if (string.Equals(
                        _name,
                        value,
                        StringComparison.Ordinal))
                {
                    return;
                }

                _name = value;
                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        internal string ApiKey { get; set; }

        internal string BaseUrl { get; set; }

        internal string Model { get; set; }

        internal ThinkingMode ThinkingMode { get; set; }

        internal ReasoningEffortLevel ReasoningEffort { get; set; }

        internal TranslationProfileSettings ToSettings() =>
            new()
            {
                Id = Id,
                Name = Name.Trim(),
                BaseUrl = BaseUrl.Trim(),
                Model = Model.Trim(),
                ThinkingMode = ThinkingMode,
                ReasoningEffort = ReasoningEffort
            };

        public override string ToString() =>
            string.IsNullOrWhiteSpace(Name)
                ? "未命名配置"
                : Name.Trim();
    }

    // 卡片改过尺寸后由组合根同步进来。SaveAndCloseAsync 是拿 _snapshot.Settings
    // 打底、只覆盖本页字段的，不同步的话，用户在本窗口开着时拖动卡片定下的
    // 尺寸会被随后的「保存设置」覆盖回旧值。
    internal void SyncCardSize(ScreenSize? cardSize) =>
        _snapshot = _snapshot with
        {
            Settings = _snapshot.Settings with
            {
                CardSize = cardSize
            }
        };

    public sealed record SettingChoice(string Label, object Value)
    {
        public override string ToString() => Label;
    }
}
