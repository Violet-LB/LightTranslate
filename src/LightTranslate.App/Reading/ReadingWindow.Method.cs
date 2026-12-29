using System.Globalization;
using System.Windows;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private void ConnectMethod()
    {
        Methods.SourceRequested += source =>
        {
            if (!_byId.TryGetValue(source.BlockId, out var target)) return;
            if (_writing) SetWriting(false);
            if (_marginMode) ClearRegion();
            Jump(target);
            Notify("已定位到" + source.Reference + "。按 F4 可回到方法导读。");
        };
        Methods.NotebookRequested += async entry => await OpenPadAsync(entry);
    }

    internal async Task ShowMethodExampleAsync()
    {
        var prior = _snapshot;
        await OpenAsync(MethodExample.PathName);
        if (prior != _snapshot && SourcePath == MethodExample.PathName) await OpenMethodAsync();
    }

    private async void Method_Click(object sender, RoutedEventArgs e) => await OpenMethodAsync();

    internal async Task OpenMethodAsync()
    {
        if (Busy || _closing || !HasDocument || Home.IsVisible || Methods.IsOpen || _snapshot == null) return;
        _speech.Stop();
        HideReference();
        PictureDetail.Close();
        var snapshot = Snapshot();
        MethodFigure? selected = null;
        if (_marginMode && Margins.Selected is { Picture.Length: > 0 } chosen && Margins.TargetInView())
            selected = FromCrop(chosen.Page, chosen.Bounds, chosen.Picture);
        else if (_writing && PageNotes.Active is { } note)
            selected = FromCrop(note.Page, note.Bounds, note.Image);
        await Methods.OpenAsync(snapshot, _services, CurrentItem?.Id ?? Guid.Empty, _pdfAvailable,
            token => HasMatchingPdfAsync(snapshot, token), selected);
    }

    private static MethodFigure FromCrop(int page, ScreenRect rect, byte[] png)
    {
        var id = string.Create(CultureInfo.InvariantCulture,
            $"area-{page}-{rect.X:F1}-{rect.Y:F1}-{rect.Width:F1}-{rect.Height:F1}");
        return new(id, page, rect, "当前选图", null, null, 0, png);
    }
}
