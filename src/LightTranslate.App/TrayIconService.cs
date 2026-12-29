using System.Drawing;
using System.Windows.Forms;

namespace LightTranslate.App;

internal sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripLabel _headerLabel;
    private readonly ToolStripMenuItem _selectionItem;
    private readonly ToolStripMenuItem _ocrItem;
    private readonly ToolStripMenuItem _englishItem;
    private readonly ToolStripMenuItem _documentItem;
    private readonly ToolStripMenuItem _vocabularyItem;
    private readonly ToolStripMenuItem _excerptItem;
    private readonly ToolStripLabel _statusLabel;
    private readonly Icon _activeIcon;
    private readonly Icon _pausedIcon;
    private bool _suppressToggle;
    private bool _isDark;

    internal TrayIconService(
        bool selectionEnabled,
        string ocrHotkey,
        string englishHotkey,
        string documentHotkey,
        Action<bool> selectionEnabledChanged,
        Action ocrRequested,
        Action extractRequested,
        Action englishRequested,
        Action documentRequested,
        Action readingRequested,
        Action excerptsRequested,
        Action vocabularyRequested,
        Action settingsRequested,
        Action exitRequested)
    {
        _activeIcon = LoadIcon(
            "Assets/LightTranslate.ico",
            SystemIcons.Application);
        _pausedIcon = LoadIcon(
            "Assets/LightTranslate-paused.ico",
            SystemIcons.Application);

        _headerLabel = new ToolStripLabel("轻译")
        {
            Font = new Font(
                "Microsoft YaHei UI",
                10F,
                FontStyle.Bold),
            ForeColor = Color.FromArgb(24, 32, 52),
            Margin = new Padding(8, 7, 8, 0)
        };
        _statusLabel = new ToolStripLabel
        {
            Font = new Font(
                "Microsoft YaHei UI",
                8.5F,
                FontStyle.Regular),
            Margin = new Padding(8, 0, 8, 7)
        };

        _selectionItem = CreateMenuItem("划词翻译");
        _selectionItem.Checked = selectionEnabled;
        _selectionItem.CheckOnClick = true;
        _selectionItem.CheckedChanged += (_, _) =>
        {
            if (_suppressToggle)
            {
                return;
            }

            UpdateSelectionAppearance(_selectionItem.Checked);
            selectionEnabledChanged(_selectionItem.Checked);
        };

        _ocrItem = CreateMenuItem("OCR 框选");
        _ocrItem.ShortcutKeyDisplayString = ocrHotkey;
        _ocrItem.Click += (_, _) => ocrRequested();
        var extractItem = CreateMenuItem("框选取字 · 仅本机");
        extractItem.Click += (_, _) => extractRequested();

        _englishItem = CreateMenuItem("中文 → 英文");
        _englishItem.ShortcutKeyDisplayString = englishHotkey;
        _englishItem.Click += (_, _) => englishRequested();

        var readingItem = CreateMenuItem("打开研读台");
        readingItem.Click += (_, _) => readingRequested();
        _excerptItem = CreateMenuItem("整理摘录夹");
        _excerptItem.Enabled = false;
        _excerptItem.Click += (_, _) => excerptsRequested();
        _documentItem = CreateMenuItem("版式对照翻译");
        _documentItem.ShortcutKeyDisplayString = documentHotkey;
        _documentItem.Click += (_, _) => documentRequested();

        _vocabularyItem = CreateMenuItem("打开生词本");
        _vocabularyItem.Click += (_, _) => vocabularyRequested();

        var settingsItem = CreateMenuItem("打开设置");
        settingsItem.Click += (_, _) => settingsRequested();
        var exitItem = CreateMenuItem("退出轻译");
        exitItem.Click += (_, _) => exitRequested();

        _menu = new ContextMenuStrip
        {
            Font = new Font(
                "Microsoft YaHei UI",
                9F,
                FontStyle.Regular),
            MinimumSize = new Size(238, 0),
            Padding = new Padding(5),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Renderer = new ToolStripProfessionalRenderer(
                new TrayColorTable(false))
        };
        _menu.Items.Add(_headerLabel);
        _menu.Items.Add(_statusLabel);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(readingItem);
        _menu.Items.Add(_excerptItem);
        _menu.Items.Add(_selectionItem);
        _menu.Items.Add(_ocrItem);
        _menu.Items.Add(extractItem);
        _menu.Items.Add(_englishItem);
        _menu.Items.Add(_documentItem);
        _menu.Items.Add(_vocabularyItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => readingRequested();
        _isDark = ThemeManager.IsDark;
        ApplyTheme();
        UpdateSelectionAppearance(selectionEnabled);
    }

    internal void SetSelectionEnabled(bool enabled)
    {
        _suppressToggle = true;
        _selectionItem.Checked = enabled;
        _suppressToggle = false;
        UpdateSelectionAppearance(enabled);
    }

    internal void SetOcrHotkey(string hotkey) =>
        _ocrItem.ShortcutKeyDisplayString = hotkey;

    internal void SetSelectionHotkey(string hotkey) =>
        _selectionItem.ShortcutKeyDisplayString = hotkey.Length == 0 ? "" : "直译 " + hotkey;

    internal void SetExcerptCount(int count)
    {
        _excerptItem.Text = $"整理摘录夹（{count}）";
        _excerptItem.Enabled = count > 0;
    }

    internal void SetEnglishHotkey(string hotkey) =>
        _englishItem.ShortcutKeyDisplayString = hotkey;

    internal void SetDocumentHotkey(string hotkey) =>
        _documentItem.ShortcutKeyDisplayString = hotkey;

    internal void SetTheme(bool dark)
    {
        if (_isDark == dark)
        {
            return;
        }

        _isDark = dark;
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        _menu.Renderer = new ToolStripProfessionalRenderer(
            new TrayColorTable(_isDark));
        var textColor = _isDark
            ? Color.FromArgb(240, 240, 245)
            : Color.FromArgb(24, 32, 52);
        _headerLabel.ForeColor = textColor;
        foreach (ToolStripItem item in _menu.Items)
        {
            if (item is ToolStripMenuItem)
            {
                item.ForeColor = textColor;
            }
        }

        UpdateSelectionAppearance(_selectionItem.Checked);
    }

    internal void SetVocabularyCount(int count) =>
        _vocabularyItem.Text = count == 0
            ? "打开生词本"
            : $"打开生词本 ({count})";

    internal void ShowMessage(string title, string message)
    {
        _notifyIcon.BalloonTipTitle = title;
        _notifyIcon.BalloonTipText = message;
        _notifyIcon.ShowBalloonTip(3500);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
    }

    private void UpdateSelectionAppearance(bool enabled)
    {
        _notifyIcon.Icon = enabled
            ? _activeIcon
            : _pausedIcon;
        _notifyIcon.Text = enabled
            ? "轻译 · 划词翻译已开启"
            : "轻译 · 划词翻译已暂停";
        _statusLabel.Text = enabled
            ? "划词翻译已开启"
            : "划词翻译已暂停";
        _statusLabel.ForeColor = enabled
            ? _isDark
                ? Color.FromArgb(61, 183, 131)
                : Color.FromArgb(2, 122, 72)
            : _isDark
                ? Color.FromArgb(154, 154, 168)
                : Color.FromArgb(102, 112, 133);
    }

    private static ToolStripMenuItem CreateMenuItem(string text) =>
        new(text)
        {
            ForeColor = Color.FromArgb(24, 32, 52),
            Padding = new Padding(4, 4, 4, 4)
        };

    private static Icon LoadIcon(
        string resourcePath,
        Icon fallback)
    {
        try
        {
            var resource =
                System.Windows.Application.GetResourceStream(
                    new Uri(
                        $"pack://application:,,,/{resourcePath}",
                        UriKind.Absolute));
            if (resource is null)
            {
                return (Icon)fallback.Clone();
            }

            using (resource.Stream)
            using (var source = new Icon(resource.Stream))
            {
                return new Icon(source, new Size(32, 32));
            }
        }
        catch (Exception)
        {
            return (Icon)fallback.Clone();
        }
    }

    private sealed class TrayColorTable : ProfessionalColorTable
    {
        private readonly bool _dark;

        internal TrayColorTable(bool dark)
        {
            _dark = dark;
            UseSystemColors = false;
        }

        private Color Surface => _dark
            ? Color.FromArgb(42, 42, 49)
            : Color.White;

        private Color Outline => _dark
            ? Color.FromArgb(75, 75, 88)
            : Color.FromArgb(218, 221, 230);

        private Color AccentLine => _dark
            ? Color.FromArgb(139, 127, 245)
            : Color.FromArgb(201, 194, 248);

        private Color Hover => _dark
            ? Color.FromArgb(64, 46, 58)
            : Color.FromArgb(238, 234, 253);

        private Color Divider => _dark
            ? Color.FromArgb(75, 75, 88)
            : Color.FromArgb(228, 231, 236);

        public override Color ToolStripDropDownBackground => Surface;

        public override Color MenuBorder => Outline;

        public override Color MenuItemBorder => AccentLine;

        public override Color MenuItemSelected => Hover;

        public override Color MenuItemPressedGradientBegin => Hover;

        public override Color MenuItemPressedGradientEnd => Hover;

        public override Color SeparatorDark => Divider;

        public override Color SeparatorLight => Surface;

        public override Color ImageMarginGradientBegin => Surface;

        public override Color ImageMarginGradientMiddle => Surface;

        public override Color ImageMarginGradientEnd => Surface;
    }
}
