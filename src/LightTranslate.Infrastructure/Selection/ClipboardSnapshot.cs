using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace LightTranslate.Infrastructure.Selection;

internal sealed class ClipboardSnapshot
{
    private const long MaximumBinaryFormatBytes = 64L * 1024L * 1024L;
    private readonly IReadOnlyList<ClipboardEntry> _entries;

    private ClipboardSnapshot(IReadOnlyList<ClipboardEntry> entries)
    {
        _entries = entries;
    }

    internal bool IsEmpty => _entries.Count == 0;

    internal static bool TryCapture(out ClipboardSnapshot? snapshot)
    {
        var dataObject = Clipboard.GetDataObject();
        return TryCapture(dataObject, out snapshot);
    }

    internal static bool TryCapture(
        IDataObject? dataObject,
        out ClipboardSnapshot? snapshot)
    {
        snapshot = null;
        if (dataObject is null)
        {
            snapshot = new ClipboardSnapshot([]);
            return true;
        }

        var entries = new List<ClipboardEntry>();
        foreach (var format in dataObject.GetFormats(autoConvert: false))
        {
            if (!dataObject.GetDataPresent(format, autoConvert: false))
            {
                return false;
            }

            object? data;
            try
            {
                data = dataObject.GetData(format, autoConvert: false);
            }
            catch (OutOfMemoryException)
            {
                // Some clipboard formats (for example a delayed-rendered
                // CF_BITMAP whose source process is gone) make GetData
                // fail with E_OUTOFMEMORY. Treat the clipboard as unsafe
                // instead of letting the exception escape.
                return false;
            }

            if (!TryCloneData(data, out var cloned))
            {
                return false;
            }

            entries.Add(new ClipboardEntry(format, cloned!));
        }

        snapshot = new ClipboardSnapshot(entries);
        return true;
    }

    internal IDataObject CreateDataObject()
    {
        var result = new DataObject();
        foreach (var entry in _entries)
        {
            result.SetData(entry.Format, entry.Data, autoConvert: false);
        }

        return result;
    }

    private static bool TryCloneData(object? data, out object? clone)
    {
        switch (data)
        {
            case string text:
                clone = string.Concat(text);
                return true;
            case string[] files:
                clone = files.ToArray();
                return true;
            case byte[] bytes when bytes.LongLength <= MaximumBinaryFormatBytes:
                clone = bytes.ToArray();
                return true;
            case MemoryStream memory when memory.Length <= MaximumBinaryFormatBytes:
                clone = new MemoryStream(memory.ToArray(), writable: false);
                return true;
            case Stream stream when stream.CanRead:
                return TryCloneStream(stream, out clone);
            case BitmapSource bitmap:
                return TryCloneBitmap(bitmap, out clone);
            case int or uint or short or ushort or long or ulong or byte or sbyte:
                clone = data;
                return true;
            default:
                clone = null;
                return false;
        }
    }

    private static bool TryCloneStream(Stream source, out object? clone)
    {
        clone = null;
        if (source.CanSeek && source.Length > MaximumBinaryFormatBytes)
        {
            return false;
        }

        var originalPosition = source.CanSeek ? source.Position : 0;
        try
        {
            if (source.CanSeek)
            {
                source.Position = 0;
            }

            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            if (buffer.Length > MaximumBinaryFormatBytes)
            {
                return false;
            }

            clone = new MemoryStream(buffer.ToArray(), writable: false);
            return true;
        }
        finally
        {
            if (source.CanSeek)
            {
                source.Position = originalPosition;
            }
        }
    }

    private static bool TryCloneBitmap(BitmapSource source, out object? clone)
    {
        clone = null;
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var encoded = new MemoryStream();
            encoder.Save(encoded);
            encoded.Position = 0;

            var frame = BitmapFrame.Create(
                encoded,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            frame.Freeze();
            clone = frame;
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private sealed record ClipboardEntry(string Format, object Data);
}
