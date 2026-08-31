using System.Windows;
using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

public partial class SelectionIconWindow : Window
{
    public SelectionIconWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowPlacementService.MakeNonActivating(this);
    }

    public event EventHandler? TranslationRequested;

    public void ShowNear(ScreenPoint anchor) =>
        WindowPlacementService.PlaceAndShow(this, anchor);

    private void TranslateButton_OnClick(object sender, RoutedEventArgs e) =>
        TranslationRequested?.Invoke(this, EventArgs.Empty);
}

