using System.Windows;
using Microsoft.Win32;

namespace LightTranslate.App;

/// <summary>
/// 负责在浅色/深色主题资源之间切换。
/// 两个主题字典都定义了同一组令牌键，替换应用级合并字典后，
/// XAML 中的 DynamicResource 引用会自动刷新。
/// </summary>
internal static class ThemeManager
{
    private const string LightThemePath = "Themes/Light.xaml";
    private const string DarkThemePath = "Themes/Dark.xaml";

    private static bool _isDark;
    private static bool _isFollowingSystem;
    private static bool _isHooked;

    internal static event Action? ThemeChanged;

    internal static bool IsDark => _isDark;

    internal static void Apply(bool dark)
    {
        var changed = _isDark != dark;
        _isDark = dark;
        var application = System.Windows.Application.Current;
        if (application is null ||
            (!changed && application.Resources.MergedDictionaries.Count > 0))
        {
            return;
        }

        var merged = application.Resources.MergedDictionaries;
        var source = dark ? DarkThemePath : LightThemePath;
        var next = new ResourceDictionary
        {
            Source = new Uri(source, UriKind.Relative)
        };

        merged.Clear();
        merged.Add(next);

        if (changed)
        {
            ThemeChanged?.Invoke();
        }
    }

    internal static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value &&
                   value == 0;
        }
        catch
        {
            return false;
        }
    }

    internal static void SetFollowingSystemTheme(bool follow)
    {
        _isFollowingSystem = follow;
        if (follow)
        {
            Apply(IsSystemDark());
            StartFollowingSystemTheme();
        }
        else
        {
            StopFollowingSystemTheme();
            Apply(false);
        }
    }

    private static void StartFollowingSystemTheme()
    {
        if (_isHooked)
        {
            return;
        }

        _isHooked = true;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    private static void StopFollowingSystemTheme()
    {
        if (!_isHooked)
        {
            return;
        }

        _isHooked = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    private static void OnUserPreferenceChanged(
        object sender,
        UserPreferenceChangedEventArgs e)
    {
        if (!_isFollowingSystem)
        {
            return;
        }

        var dark = IsSystemDark();
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            () => Apply(dark));
    }
}
