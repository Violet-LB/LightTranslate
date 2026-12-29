using System.Windows;
using LightTranslate.Core.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private ReadingAppearance _appearance = new();
    private ResourceDictionary? _customPaper;

    private void Appearance_Click(object sender, RoutedEventArgs e)
    {
        AppearancePopup.IsOpen = true;
    }

    private void Appearance_Changed(object sender, RoutedEventArgs e)
    {
        var paper = ToneNight.IsChecked == true ? ReadingPaper.Night :
            ToneWarm.IsChecked == true ? ReadingPaper.Warm :
            ToneWhite.IsChecked == true ? ReadingPaper.White : ReadingPaper.System;
        var appearance = new ReadingAppearance(paper, Modern.IsChecked == true,
            Compact.IsChecked == true ? -1 : Relaxed.IsChecked == true ? 1 : 0, NarrowWidth.IsChecked == true) { Parallel = _appearance.Parallel };
        var (row, fraction) = ViewAnchor();
        ApplyAppearance(appearance);
        RefreshDisplay();
        if (row is not null) Reveal(row, fraction);
    }

    private void ApplyAppearance(ReadingAppearance appearance)
    {
        var changed = _appearance.Paper != appearance.Paper;
        _appearance = appearance;
        (appearance.Paper switch
        {
            ReadingPaper.Night => ToneNight,
            ReadingPaper.Warm => ToneWarm,
            ReadingPaper.White => ToneWhite,
            _ => ToneSystem
        }).IsChecked = true;
        (appearance.SansSerif ? Modern : Classic).IsChecked = true;
        (appearance.Spacing < 0 ? Compact : appearance.Spacing > 0 ? Relaxed : Normal).IsChecked = true;
        (appearance.Narrow ? NarrowWidth : StandardWidth).IsChecked = true;
        if (!changed) return;

        if (_customPaper is not null)
            Resources.MergedDictionaries.Remove(_customPaper);
        _customPaper = null;
        if (appearance.Paper == ReadingPaper.System) return;
        var name = appearance.Paper == ReadingPaper.Night ? "Dark" :
            appearance.Paper == ReadingPaper.Warm ? "Warm" : "Light";
        _customPaper = new ResourceDictionary
        {
            Source = new Uri($"/LightTranslate;component/Themes/{name}.xaml", UriKind.Relative)
        };
        Resources.MergedDictionaries.Add(_customPaper);
    }
}
