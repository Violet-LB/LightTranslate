using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Documents;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Documents.Pdf;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>三个格式共用同一份研读快照。Markdown 图片用相邻独立目录，PDF 和 Word 内嵌。</summary>
public static partial class NotebookExport
{
    public static Task<string> WriteAsync(string target, ReadingSnapshot book, CancellationToken token,
        Func<MathTextPart, byte[]?>? typeset = null) =>
        WriteCoreAsync(target, book, token, false, typeset);

    /// <summary>生成单个本地 DOCX。无需飞书权限，图片、题注、译文和评论均不依赖外部资源。</summary>
    public static Task<string> WriteFeishuAsync(string target, ReadingSnapshot book, CancellationToken token,
        Func<MathTextPart, byte[]?>? typeset = null) =>
        WriteCoreAsync(target, book, token, true, typeset);

    private static async Task<string> WriteCoreAsync(string target, ReadingSnapshot book, CancellationToken token,
        bool feishu, Func<MathTextPart, byte[]?>? typeset)
    {
        var path = Path.GetFullPath(target);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (feishu && extension != ".docx") throw new InvalidDataException("飞书版笔记需要保存为 .docx 文件。");
        if (extension is not (".docx" or ".pdf" or ".md") ||
            path.Equals(book.Layout.SourcePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择一个不同于原文的 Word、PDF 或 Markdown 文件。");
        if (book.Annotations.Count + book.Notes.Count + book.Glossary.Count == 0)
            throw new InvalidDataException("请先添加一条笔记、摘录或术语。");
        if (!MarginMarkup.FitsBook(book)) throw new InvalidDataException("笔记配图过大或数据不完整，请检查后再导出。");

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = new List<string>();
        string? assets = null;
        var message = "";
        try
        {
            if (extension == ".md")
            {
                var exportIds = ReadingGuide.VisibleBlocks(book.Layout).Select(b => b.Id).ToHashSet();
                var pictures = book.Annotations.Select(n => n.Markup).Concat(book.Notes
                        .Where(n => exportIds.Contains(n.BlockId)).Select(n => n.Markup))
                    .OfType<MarginMarkup>().SelectMany(m => m.Pictures).ToArray();
                if (book.Annotations.Count > 0 || pictures.Length > 0)
                {
                    var name = Path.GetFileNameWithoutExtension(path) + ".assets";
                    assets = Path.Combine(Path.GetDirectoryName(path)!, name);
                    if (Directory.Exists(assets) || File.Exists(assets)) assets += "-" + Guid.NewGuid().ToString("N")[..8];
                    Directory.CreateDirectory(assets);
                    var files = book.Annotations.Select(n => (Name: n.Id.ToString("N"), Image: n.Image))
                        .Concat(pictures.Select(p => (Name: "note-" + p.Id.ToString("N"), Image: p.Preview)));
                    foreach (var item in files)
                    {
                        var resource = Path.Combine(assets, item.Name + ".png");
                        await using var output = new FileStream(resource, FileMode.CreateNew, FileAccess.Write,
                            FileShare.None, 65536, true);
                        created.Add(resource);
                        await output.WriteAsync(item.Image, token).ConfigureAwait(false);
                    }
                    message = "请一起保留图片目录 " + Path.GetFileName(assets);
                }
                var text = ReadingNoteWriter.Write(book, Path.GetFileName(assets));
                await File.WriteAllTextAsync(temp, text, token).ConfigureAwait(false);
            }
            else
            {
                message = await Task.Run(() =>
                {
                    var parts = Contents(book, feishu).ToArray();
                    if (feishu) return NotebookWordWriter.WriteFeishu(temp, parts, token, typeset);
                    using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
                    return WriteDocument(file, parts, token, extension, typeset);
                }, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
            created.Clear();
            return message;
        }
        finally
        {
            foreach (var item in created.Append(temp))
            {
                try { File.Delete(item); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public enum Format { Title, Heading, Detail, Text, Quote, Image, Section, Grid }
    public sealed record Part(Format Style, string Text, byte[]? Png = null, int Width = 0, int Height = 0) { public bool Typeset { get; init; } }

    public static IEnumerable<Part> MarkupParts(MarginMarkup? markup)
    {
        if (markup == null) yield break;
        if (markup.Description.Length > 0) yield return new(Format.Detail, "标记　" + markup.Description);
        foreach (var picture in markup.Pictures)
        {
            using var codec = SKCodec.Create(new MemoryStream(picture.Preview, false));
            if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
                Math.Max(codec.Info.Width, codec.Info.Height) > MarginPicture.MaxSide)
                throw new InvalidDataException("笔记配图已损坏或超过尺寸限制，导出已中止。");
            yield return new(Format.Image, "笔记配图", picture.Preview, codec.Info.Width, codec.Info.Height);
            if (picture.Caption.Length > 0) yield return new(Format.Detail, "图注　" + picture.Caption);
        }
    }

    public static IEnumerable<Part> Contents(ReadingSnapshot book, bool feishu = false)
    {
        var layout = book.Layout;
        yield return new(Format.Title, string.IsNullOrWhiteSpace(layout.Title) ? "研读笔记" : layout.Title);
        if (book.IsExample) yield return new(Format.Detail, "本地教学示例，数据为假设值。");
        if (!string.IsNullOrWhiteSpace(layout.SourcePath))
            yield return new(Format.Detail, "来源文件　" + Path.GetFileName(layout.SourcePath));
        var index = 0;
        if (feishu && book.Annotations.Count > 0) yield return new(Format.Section, "原页笔记");
        var captions = feishu ? layout.Blocks.Where(b => b.Kind is DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption)
            .ToLookup(b => (b.PageNumber, b.Text.Trim())) : null;
        foreach (var item in book.Annotations.OrderBy(a => a.Page).ThenBy(a => a.Bounds.Top))
        {
            using var source = SKCodec.Create(new MemoryStream(item.Image, writable: false));
            if (source is null || (long)source.Info.Width * source.Info.Height > 20_000_000)
                throw new InvalidDataException("原页批注图片已损坏或过大。");
            index++;
            yield return new(Format.Heading, feishu ? $"{index:D2}　{item.DisplayLabel}（{item.Locator}）" :
                $"{index:D2}　{item.DisplayLabel}　{item.Locator}");
            yield return new(Format.Image, item.DisplayLabel, item.Image, source.Info.Width, source.Info.Height);
            if (!string.IsNullOrWhiteSpace(item.Quote))
            {
                var label = feishu ? item.Kind switch
                {
                    AnnotationKind.Figure => "图注",
                    AnnotationKind.Table => "表注",
                    AnnotationKind.Character => "字符",
                    _ => "原文"
                } : "原文";
                yield return new(Format.Quote, label + "　" + item.Quote);
                if (captions is not null && item.Kind is AnnotationKind.Figure or AnnotationKind.Table)
                {
                    var pair = captions[(item.Page, item.Quote.Trim())].Take(2).ToArray();
                    if (pair.Length == 1 && pair[0].Translation is { Length: > 0 } caption)
                        yield return new(Format.Text, "题注译文　" + caption);
                }
            }
            if (!string.IsNullOrWhiteSpace(item.MarginTranslation))
                yield return new(Format.Text, "译文　" + item.MarginTranslation);
            if (!string.IsNullOrWhiteSpace(item.Comment))
                yield return new(Format.Text, "我的笔记　" + item.Comment);
            foreach (var part in MarkupParts(item.Markup)) yield return part;
        }
        if (feishu && book.Notes.Count > 0) yield return new(Format.Section, "段落摘录");
        var blocks = ReadingGuide.VisibleBlocks(layout);
        var anchors = ReadingGuide.Index(blocks);
        var linked = anchors.ToDictionary(a => a.Id);
        var notes = book.Notes.ToDictionary(n => n.BlockId);
        foreach (var anchor in anchors)
        {
            if (!notes.TryGetValue(anchor.Id, out var note)) continue;
            var block = blocks[anchor.Index];
            yield return new(Format.Heading, $"{++index:D2}　{note.Category}　{Locator(anchor, layout.Kind)}");
            if (!string.IsNullOrWhiteSpace(note.Origin)) yield return new(Format.Detail, "来源　" + note.Origin);
            if (anchor.Section != "" && anchor.Section != block.Text)
                yield return new(Format.Detail, anchor.Section);
            var text = note.Excerpt.Length > 0 && block.Text.Contains(note.Excerpt, StringComparison.Ordinal)
                ? note.Excerpt : block.Text;
            yield return new(Format.Quote, "原文　" + (text.Length == 0 ? ReadingGuide.Describe(block.Kind) + "，请查看原页。" : text));
            if (!string.IsNullOrWhiteSpace(block.Translation))
            {
                yield return new(Format.Text, (note.Excerpt.Length > 0 ? "所在段译文　" :
                    book.Revised.Contains(block.Id) ? "修订译文　" : "译文　") + block.Translation);
                if (TranslationReview.Compare(block.Text, block.Translation, book.Glossary).HasDifferences)
                    yield return new(Format.Detail, "原译文存在数值、引文或术语差异，请核对。");
                foreach (var cue in Core.Translation.FidelityCheck.Inspect(block.Text, block.Translation, block.Direction))
                    yield return new(Format.Detail, "待核对　" + cue);
            }
            if (linked.TryGetValue(note.RelatedBlockId, out var peer))
            {
                var related = blocks[peer.Index];
                yield return new(Format.Detail, "对照证据　" + Locator(peer, layout.Kind));
                yield return new(Format.Quote, related.Text.Length == 0 ? "请参阅原页图表。" : related.Text);
                if (related.Translation is { Length: > 0 } translation)
                    yield return new(Format.Text, "对照段译文　" + translation);
            }
            if (note.OtherPaper is { } other)
            {
                yield return new(Format.Detail, $"跨文对读　{other.Title}　{other.Location.Replace(" · ", "，")}　{other.FileName}");
                yield return new(Format.Quote, other.Original);
                if (other.Translation.Length > 0) yield return new(Format.Text, "另一篇的译文　" + other.Translation);
            }
            if (!string.IsNullOrWhiteSpace(note.Comment)) yield return new(Format.Text, "我的笔记　" + note.Comment);
            foreach (var part in MarkupParts(note.Markup)) yield return part;
            if (!string.IsNullOrWhiteSpace(note.Analysis)) yield return new(Format.Detail, "AI 解读（未经核实）　" + note.Analysis);
        }
        if (book.Glossary.Count > 0) yield return new(feishu ? Format.Section : Format.Heading, "本文术语");
        foreach (var term in book.Glossary) yield return new(Format.Text, term.Source + "　" + term.Target);
    }

    private static string Locator(ReadingAnchor anchor, DocumentKind kind) =>
        anchor.Reference(kind).Replace(" · ", "，", StringComparison.Ordinal);

    internal static (double Width, double Height) Size(Part item)
    {
        var scale = Math.Min(460d / item.Width, Math.Min(282d / item.Height, item.Typeset ? 0.25 : item.Width < 90 ? 0.86 : 0.39));
        return (item.Width * scale, item.Height * scale);
    }

    private static string WriteDocument(Stream file, Part[] parts, CancellationToken token, string extension,
        Func<MathTextPart, byte[]?>? typeset)
    {
        var math = new NoteMathLayout(typeset, token);
        if (extension == ".pdf") return WritePdf(file, parts, token, math) + math.Hint;
        NotebookWordWriter.Write(file, parts, token, typeset == null ? null : math);
        return math.Hint;
    }

    private static string WritePdf(Stream output, Part[] parts, CancellationToken token, NoteMathLayout math)
    {
        var font = PdfDocumentExporter.LoadDefaultFont();
        if (font.Font is null) throw new InvalidDataException("找不到支持中文的字体，请改用 Word 导出。");
        using var writer = new PdfDocumentWriter { Font = font.Font };
        const double width = 612, height = 792, margin = 66, end = height - margin;
        var text = new List<PdfTextRun>();
        var images = new List<PdfInlineImage>();
        var decoded = new Dictionary<byte[], PdfImageSource>();
        PdfImageSource GetImage(byte[] png)
        {
            if (!decoded.TryGetValue(png, out var source)) decoded[png] = source = NoteMathLayout.Decode(png);
            return source;
        }
        var rules = new List<PdfRule>();
        var cursor = margin;
        var page = 0;
        void Finish()
        {
            if (text.Count == 0 && images.Count == 0) return;
            page++;
            var label = page.ToString(System.Globalization.CultureInfo.InvariantCulture);
            text.Add(new(label, (width - writer.MeasureText(label, 10)) / 2, height - 42, 10, 50));
            writer.AddPage(new PdfPageComposite(page, width, height, null, [], NoteScriptFallback.Apply(text,font.Font))
                { InlineImages = images.ToArray(), Rules = rules.ToArray() });
            rules.Clear();
            text.Clear();
            images.Clear();
            cursor = margin;
        }
        double FigureGroup(int first)
        {
            // 先排算一小组，避免原图、出处和最后一句短评分别落在两页。
            var total = 0d;
            var picture = false;
            for (var n = first; n < parts.Length && n <= first + 7; n++)
            {
                var entry = parts[n];
                if (entry.Style is Format.Title or Format.Grid ||
                    n != first && (entry.Style == Format.Section || (entry.Style == Format.Heading &&
                        (n > first + 1 || parts[first].Style != Format.Section)))) break;
                if (entry.Png != null)
                {
                    if (picture) break;
                    picture = true;
                    total += Size(entry).Height + 10;
                    continue;
                }
                if (entry.Text.Length > 580) break;
                var fontPt = entry.Style switch { Format.Section => 16, Format.Heading => 14, Format.Detail => 10.5, _ => 12 };
                var lines = writer.WrapText(entry.Text,fontPt,width-2*margin-(entry.Style == Format.Quote ? 12 : 0));
                total += lines.Count * fontPt * 1.52 + 7 + (entry.Style is Format.Heading or Format.Section ? 11 : 0);
            }
            return picture && total <= end - margin - 14 ? total + 12 : 0;
        }
        for (var index = 0; index < parts.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var part = parts[index];
            if (part.Style is Format.Heading or Format.Section or Format.Image &&
                cursor > margin && cursor + FigureGroup(index) > end) Finish();
            if (part.Png is not null)
            {
                var size = Size(part);
                if (cursor + size.Height > end) Finish();
                var source = GetImage(part.Png);
                images.Add(new(source, new PdfImagePlacement((width - size.Width) / 2, height - cursor - size.Height, size.Width, size.Height)));
                cursor += size.Height + 10;
                continue;
            }
            if (part.Style == Format.Grid)
            {
                var rows = TableCells(part.Text);
                var columns = rows[0].Length;
                var available = width - margin * 2;
                var comparison = columns > 1 && rows[0][0] == "比较项";
                var first = comparison ? 65d : available / columns;
                var other = columns < 2 ? first : (available - first) / (columns - 1);
                double CellWidth(int c) => c == 0 ? first : other;
                double Left(int c) => margin + (c == 0 ? 0d : first + (c-1)*other);
                var fontPt = columns > 5 ? 9d : 10.5;
                var leading = fontPt * 1.55;
                IReadOnlyList<string> CellText(string text, int col)
                {
                    var max = CellWidth(col)-9;
                    if (!comparison || !text.EndsWith('〕')) return writer.WrapText(text,fontPt,max);
                    var at = text.IndexOf('〔');
                    if (at < 0) return writer.WrapText(text,fontPt,max);
                    var marks = text[at..].Split(' ',StringSplitOptions.RemoveEmptyEntries);
                    if (!marks.All(mark => mark.Length is >= 4 and <= 8 && mark[0] == '〔' && mark[^1] == '〕' &&
                        char.IsAsciiLetterUpper(mark[1]) && mark[2..^1].All(char.IsAsciiDigit)))
                        return writer.WrapText(text,fontPt,max);
                    var lines = writer.WrapText(text[..at].TrimEnd(),fontPt,max).ToList();
                    foreach (var mark in marks)
                    {
                        if (lines.Count == 0 || writer.MeasureText(lines[^1]+" "+mark,fontPt) > max)
                            lines.Add(mark);
                        else lines[^1] = (lines[^1]+" "+mark).Trim();
                    }
                    return lines;
                }
                var header = rows[0].Select(CellText).ToArray();
                var headerHeight = header.Max(c => c.Count)*leading + 10;
                var repeat = headerHeight < 138;
                void Rule(bool strong) => rules.Add(new PdfRule(margin,cursor,available,strong ? .88 : .42,strong ? .24 : .64));
                void DrawRow(int j)
                {
                    var cells = j == 0 ? header : rows[j].Select(CellText).ToArray();
                    var lineCount = Math.Max(1,cells.Max(c => c.Count));
                    var rowHeight = lineCount * leading + 10;
                    if (j > 0 && cursor + rowHeight > end && rowHeight + (repeat ? headerHeight : 0) < end-margin)
                    {
                        Rule(true);
                        Finish();
                        if (repeat) DrawRow(0);
                    }
                    if (j == 0) Rule(true);
                    cursor += 5;
                    for (var line = 0; line < lineCount; line++)
                    {
                        if (cursor + leading + 5 > end)
                        {
                            Finish();
                            if (j != 0 && repeat) DrawRow(0);
                            cursor += 5;
                        }
                        for (var col = 0; col < cells.Length; col++)
                            if (line < cells[col].Count)
                                text.Add(new(cells[col][line],Left(col)+4,cursor,fontPt,CellWidth(col)-9,
                                    Bold: j == 0 || (comparison && col == 0)));
                        cursor += leading;
                    }
                    cursor += 5;
                    Rule(j == 0 || j == rows.Length-1);
                }
                if (repeat && cursor + headerHeight + leading*2 + 12 > end) Finish();
                for (var j = 0; j < rows.Length; j++)
                {
                    token.ThrowIfCancellationRequested();
                    DrawRow(j);
                }
                cursor += 9;
                continue;
            }
            var heading = part.Style is Format.Heading or Format.Title or Format.Section;
            var fontSize = part.Style switch { Format.Title => 19, Format.Section => 16, Format.Heading => 14, Format.Detail => 10.5, _ => 12 };
            var indent = part.Style == Format.Quote ? 12 : 0;
            var maxWidth = width - margin * 2 - indent;
            var lineHeight = fontSize * 1.52;
            if (part.Style is Format.Quote or Format.Text &&
                math.Layout(writer, part.Text, fontSize, maxWidth) is { } mixed)
            {
                var mixedHeight = mixed.Sum(row => row.Height);
                if (mixedHeight < end - margin && cursor + mixedHeight > end) Finish();
                foreach (var row in mixed)
                {
                    if (cursor + row.Height > end) Finish();
                    text.AddRange(row.Text.Select(r => r with { Left = margin + indent + r.Left, Top = cursor + r.Top }));
                    foreach (var image in row.Images)
                        images.Add(new(GetImage(image.Png), new(margin + indent + image.Left,
                            height - cursor - image.Top - image.Height, image.Width, image.Height)));
                    cursor += row.Height;
                }
                cursor += 7;
                continue;
            }
            var lines = writer.WrapText(part.Text, fontSize, maxWidth);
            var imageAfter = index + 1 < parts.Length && parts[index + 1].Png is not null
                ? Size(parts[index + 1]).Height + 10 : 0;
            var keep = heading ? lines.Count * lineHeight + 54 + imageAfter : Math.Min(2, lines.Count) * lineHeight;
            if (cursor + keep + 11 > end) Finish();
            if (heading && cursor > margin) cursor += 11;
            foreach (var line in lines)
            {
                if (cursor + lineHeight > end) Finish();
                text.Add(new(line, margin + indent, cursor, fontSize, maxWidth, Bold: heading));
                cursor += lineHeight;
            }
            cursor += 7;
        }
        Finish();
        token.ThrowIfCancellationRequested();
        writer.Write(output);
        return writer.MissingCharacters.Count > 0 ? $"当前字体缺少 {writer.MissingCharacters.Count} 个字符，请核对或导出 Word。" : "";
    }
}
