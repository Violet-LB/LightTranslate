using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Infrastructure.Selection;

namespace LightTranslate.Infrastructure.Tests.Selection;

public sealed class ClipboardSnapshotTests
{
    [Fact]
    public void TryCapture_ClonesCommonClipboardFormats()
    {
        var source = new DataObject();
        var files = new[] { @"C:\papers\sample.pdf" };
        var bitmap = new WriteableBitmap(
            2,
            2,
            96,
            96,
            PixelFormats.Bgra32,
            palette: null);
        bitmap.Freeze();

        source.SetData(DataFormats.UnicodeText, "plain text", autoConvert: false);
        source.SetData(DataFormats.Html, "<b>html</b>", autoConvert: false);
        source.SetData(DataFormats.Rtf, @"{\rtf1 test}", autoConvert: false);
        source.SetData(DataFormats.FileDrop, files, autoConvert: false);
        source.SetData(DataFormats.Bitmap, bitmap, autoConvert: false);

        var captured = ClipboardSnapshot.TryCapture(source, out var snapshot);

        Assert.True(captured);
        Assert.NotNull(snapshot);
        var clone = snapshot.CreateDataObject();
        Assert.Equal(
            "plain text",
            clone.GetData(DataFormats.UnicodeText, autoConvert: false));
        Assert.Equal(
            "<b>html</b>",
            clone.GetData(DataFormats.Html, autoConvert: false));
        Assert.Equal(
            @"{\rtf1 test}",
            clone.GetData(DataFormats.Rtf, autoConvert: false));

        var clonedFiles = Assert.IsType<string[]>(
            clone.GetData(DataFormats.FileDrop, autoConvert: false));
        Assert.Equal(files, clonedFiles);
        Assert.NotSame(files, clonedFiles);

        var clonedBitmap = Assert.IsAssignableFrom<BitmapSource>(
            clone.GetData(DataFormats.Bitmap, autoConvert: false));
        Assert.True(clonedBitmap.IsFrozen);
        Assert.NotSame(bitmap, clonedBitmap);
    }

    [Fact]
    public void TryCapture_RejectsUnknownObjectFormat()
    {
        var source = new DataObject();
        source.SetData("UnsafeDelayedFormat", new object(), autoConvert: false);

        Assert.False(ClipboardSnapshot.TryCapture(source, out var snapshot));
        Assert.Null(snapshot);
    }
}

