using System.Globalization;
using System.Text;
using LightTranslate.Core.Text;
using LightTranslate.Infrastructure.Documents.Pdf;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>按行混排。只有公式用本机生成的图片，周围正文仍进入可搜索文字层。</summary>
internal sealed class NoteMathLayout(Func<MathTextPart, byte[]?>? typeset, CancellationToken token)
{
    private readonly Dictionary<(MathTextKind Kind, string Latex), NotebookExport.Part?> _cache = [];
    private long _pixels;
    internal int Fallback { get; private set; }
    internal string Hint => Fallback == 0 ? "" : $"有 {Fallback} 条公式保留 LaTeX 源码。";
    internal sealed record Picture(byte[] Png, double Left, double Top, double Width, double Height);
    internal sealed record Line(List<PdfTextRun> Text, List<Picture> Images, double Height);

    internal NotebookExport.Part? Formula(MathTextPart piece)
    {
        token.ThrowIfCancellationRequested();
        var key = (piece.Kind, piece.Content);
        if (!_cache.TryGetValue(key, out var part) && _cache.Count < 500)
        {
            if (typeset?.Invoke(piece) is { Length: > 0 } png)
            {
                using var codec = SKCodec.Create(new MemoryStream(png, false));
                if (codec is not null && codec.EncodedFormat == SKEncodedImageFormat.Png &&
                    (_pixels + (long)codec.Info.Width * codec.Info.Height) <= 36_000_000)
                {
                    _pixels += (long)codec.Info.Width * codec.Info.Height;
                    part = new(NotebookExport.Format.Image, piece.Source, png, codec.Info.Width, codec.Info.Height)
                    { Typeset = true };
                }
            }
            _cache[key] = part;
        }
        if (part == null) Fallback++;
        return part == null || part.Text == piece.Source ? part : part with { Text = piece.Source };
    }

    internal List<Line>? Layout(PdfDocumentWriter writer, string content, double size, double width)
    {
        if (typeset == null || content.IndexOfAny(['$', '\\', (char)96, '~']) < 0) return null;
        var parts = MathTextParser.ParseForDisplay(content);
        if (parts.All(p => p.Kind == MathTextKind.Text)) return null;
        var lines = new List<Line>();
        var runs = new List<PdfTextRun>();
        var images = new List<Picture>();
        var buffer = new StringBuilder();
        var x = 0d;
        var start = 0d;
        var height = size * 1.55;

        void Flush()
        {
            if (buffer.Length == 0) return;
            runs.Add(new(buffer.ToString(), start, 0, size, width - start + size));
            buffer.Clear();
        }

        void Finish()
        {
            Flush();
            if (runs.Count == 0 && images.Count == 0) return;
            lines.Add(new(runs.Select(r => r with { Top = (height - size * 1.55) / 2 }).ToList(),
                images.Select(p => p with { Top = (height - p.Height) / 2 }).ToList(), height));
            x = start = 0;
            height = size * 1.55;
            runs.Clear();
            images.Clear();
        }

        void Text(string value)
        {
            var text = value.ReplaceLineEndings("\n");
            for (var i = 0; i < text.Length;)
            {
                var at = i;
                if (text[i] == '\n') { Finish(); i++; continue; }
                if (char.IsAsciiLetterOrDigit(text[i]))
                    while (i < text.Length && char.IsAsciiLetterOrDigit(text[i]) && i - at < 80) i++;
                else i += StringInfo.GetNextTextElementLength(text.AsSpan(i));
                var word = text[at..i];
                var advance = writer.MeasureText(word, size);
                if (advance > width && i - at > 1 && char.IsAsciiLetterOrDigit(text[at]))
                {
                    i = at + 1;
                    word = text[at..i];
                    advance = writer.MeasureText(word, size);
                }
                var hanging = "。！？，：；、）】》%.!?,:;)]".Contains(word[0]);
                if (x > 0 && x + advance > width + (hanging ? size : 0)) Finish();
                if (x == 0 && string.IsNullOrWhiteSpace(word)) continue;
                buffer.Append(word);
                x += advance;
            }
        }

        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.Kind == MathTextKind.Text || Formula(part) is not { Png: { } png } picture)
            {
                Text(part.Source);
                continue;
            }
            Flush();
            var display = part.Kind == MathTextKind.DisplayMath;
            var scale = Math.Min(size / 48, Math.Min((width - 4) / picture.Width, 200d / picture.Height));
            var w = picture.Width * scale;
            var h = picture.Height * scale;
            if (display || x + w + 4 > width) Finish();
            if (display) x = (width - w) / 2;
            images.Add(new(png, x + (display ? 0 : 2), 0, w, h));
            height = Math.Max(height, h + (display ? 10 : 4));
            x = start = x + w + 4;
            if (display) Finish();
        }
        Finish();
        return lines;
    }

    internal static PdfImageSource Decode(byte[] png)
    {
        using var decoded = SKBitmap.Decode(png) ?? throw new InvalidDataException("不能完整解码笔记配图。");
        using var bgra = decoded.Copy(SKColorType.Bgra8888);
        return new PdfImageSource(bgra.Width, bgra.Height, bgra.RowBytes, bgra.Bytes, true);
    }
}
