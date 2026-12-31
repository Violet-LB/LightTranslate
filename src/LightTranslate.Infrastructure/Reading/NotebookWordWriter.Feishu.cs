using System.IO.Compression;
using System.Xml.Linq;
using LightTranslate.Core.Text;
using SkiaSharp;
using static LightTranslate.Infrastructure.Reading.NotebookExport;

namespace LightTranslate.Infrastructure.Reading;

internal static partial class NotebookWordWriter
{
    // 飞书云文档是流式块编辑器。所有信息放在正文，标题有原生大纲级别，
    // 每幅原页选区是一张内嵌 PNG，题注、译文和读者按语各自保留为可编辑段落。
    internal static string WriteFeishu(string path, Part[] parts, CancellationToken token,
        Func<MathTextPart, byte[]?>? typeset)
    {
        var images = 0;
        var math = 0;
        var fallback = 0;
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            var body = new XElement(W + "body");
            var relations = new XElement(Relationships + "Relationships",
                Link("rId1", "styles", "styles.xml"));
            Save(zip, "[Content_Types].xml", new XElement(Types + "Types",
                Default("rels", "application/vnd.openxmlformats-package.relationships+xml"),
                Default("xml", "application/xml"), Default("png", "image/png"),
                Override("document.xml", "document.main"), Override("styles.xml", "styles")));
            Save(zip, "_rels/.rels", new XElement(Relationships + "Relationships",
                Link("rId1", "officeDocument", "word/document.xml")));

            XElement Attach(string caption, byte[] bytes, MathTextKind? formula = null)
            {
                token.ThrowIfCancellationRequested();
                // 不把不完整的原件悄悄略过。源图的像素和字节全部原样保留。
                if (bytes.Length > 20_000_000)
                    throw new InvalidDataException("单幅图片超出 20 MB，请将该区域分成两次框选后导出。");
                using var codec = SKCodec.Create(new MemoryStream(bytes, false));
                if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
                    (long)codec.Info.Width * codec.Info.Height > 20_000_000)
                    throw new InvalidDataException("笔记中有损坏或过大的图片，请重新截取对应原页。");
                using var checkedImage = new SKBitmap(codec.Info);
                if (codec.GetPixels(checkedImage.Info, checkedImage.GetPixels()) != SKCodecResult.Success)
                    throw new InvalidDataException("未能完整读取笔记图片，请重新截取原页。");
                var id = ++images;
                var media = $"media/image{id}.png";
                relations.Add(Link("pic" + id, "image", media));
                using (var entry = zip.CreateEntry("word/" + media, CompressionLevel.NoCompression).Open())
                    entry.Write(bytes);

                var width = codec.Info.Width;
                var height = codec.Info.Height;
                var picture = new Part(Format.Image, caption, bytes, width, height);
                // 上限等于正文宽度。小图不铺满全行，符号仍保持可辨识的大小。
                var scale = formula switch
                {
                    MathTextKind.InlineMath => Math.Min(.25, Math.Min(320d / width, 38d / height)),
                    MathTextKind.DisplayMath => Math.Min(.25, Math.Min(454d / width, 260d / height)),
                    _ => Math.Min(454d / width, Math.Min(410d / height, width <= 90 ? .88 : .435))
                };
                var element = Picture(picture, id, (width * scale, height * scale));
                if (formula == MathTextKind.InlineMath)
                    AlignFormulaBaseline(element.Element(W + "r")!, height * scale);
                var props = element.Element(W + "pPr")!;
                props.Add(new XElement(W + "spacing", Attr("after", 90), Attr("lineRule", "auto"), Attr("line", 240)),
                    Val("jc", "center"));
                return element;
            }

            static XElement Paragraph(string style, bool join) => new(W + "p",
                new XElement(W + "pPr", Val("pStyle", style), join ? new XElement(W + "keepNext") : null,
                    style is "Heading1" or "Heading2" ? Val("outlineLvl", style == "Heading1" ? 0 : 1) : null));

            static XElement TextRun(string text, bool bold = false, bool italic = false) =>
                new(W + "r", bold || italic ? new XElement(W + "rPr",
                    bold ? new XElement(W + "b") : null, italic ? new XElement(W + "i") : null) : null,
                    new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(text)));

            void WriteText(Part part, bool joinNext)
            {
                var style = part.Style switch
                {
                    Format.Title => "Title", Format.Section => "Heading1", Format.Heading => "Heading2",
                    Format.Detail => "Meta", Format.Quote => "Quote", _ => "Normal"
                };
                var text = part.Text.ReplaceLineEndings("\n");
                var node = Paragraph(style, joinNext);
                if (text.Length < 280 && part.Style is Format.Detail or Format.Text or Format.Quote)
                    node.Element(W + "pPr")!.Add(new XElement(W + "keepLines"));
                var label = text.IndexOf('　');
                if (label is > 0 and < 15 && part.Style is Format.Text or Format.Quote && IsPrefix(text[..label]))
                {
                    node.Add(TextRun(text[..(label + 1)], bold: true));
                    text = text[(label + 1)..];
                }

                void Finish()
                {
                    if (node.Elements(W + "r").Any()) body.Add(node);
                    node = Paragraph(style, false);
                }

                void Plain(string value)
                {
                    var first = true;
                    foreach (var row in value.Split('\n'))
                    {
                        if (!first) Finish();
                        if (row.Length > 0) node.Add(TextRun(row));
                        first = false;
                    }
                }

                // 存档中的 LaTeX 不变。简短变量保持可编辑，复杂公式用本地排版结果，
                // 源码同时放入图像替代文字；不支持的写法直接保留源串并报告。
                if (part.Style is Format.Title or Format.Heading or Format.Section or Format.Detail)
                {
                    Plain(text);
                    Finish();
                    return;
                }
                foreach (var piece in MathTextParser.ParseForDisplay(text))
                {
                    token.ThrowIfCancellationRequested();
                    if (piece.Kind == MathTextKind.Text) { Plain(piece.Content); continue; }
                    if (piece.Kind == MathTextKind.InlineMath && piece.Content.Length <= 32 &&
                        piece.Content.All(c => char.IsLetterOrDigit(c) || " +-.,=()<>≤≥±×".Contains(c)))
                    {
                        node.Add(TextRun(piece.Content, italic: true));
                        continue;
                    }
                    if (math >= 500 || typeset?.Invoke(piece) is not { Length: > 0 } png)
                    {
                        fallback++;
                        Plain(piece.Source);
                        continue;
                    }
                    math++;
                    var rendered = Attach(piece.Source, png, piece.Kind);
                    if (piece.Kind == MathTextKind.DisplayMath)
                    {
                        Finish();
                        KeepLeadWithFormula(body.LastNode as XElement);
                        body.Add(rendered);
                    }
                    else node.Add(rendered.Element(W + "r"));
                }
                Finish();
            }

            for (var i = 0; i < parts.Length; ++i)
            {
                token.ThrowIfCancellationRequested();
                var part = parts[i];
                if (part.Style == Format.Grid) { body.Add(NativeTable(part.Text)); continue; }
                var followed = KeepWithFollowing(parts,i);
                if (part.Png is { } image)
                {
                    var picture = Attach(part.Text, image);
                    if (followed)
                        picture.Element(W + "pPr")!.Element(W + "pStyle")!.AddAfterSelf(new XElement(W + "keepNext"));
                    body.Add(picture);
                }
                else WriteText(part, followed);
            }

            body.Add(new XElement(W + "sectPr",
                new XElement(W + "pgSz", Attr("w", 12240), Attr("h", 15840)),
                new XElement(W + "pgMar", Attr("top", 1440), Attr("right", 1440), Attr("bottom", 1440),
                    Attr("left", 1440), Attr("header", 720), Attr("footer", 720), Attr("gutter", 0))));
            Save(zip, "word/document.xml", new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W),
                new XAttribute(XNamespace.Xmlns + "r", R), new XAttribute(XNamespace.Xmlns + "wp", WP),
                new XAttribute(XNamespace.Xmlns + "a", A), new XAttribute(XNamespace.Xmlns + "pic", Pic), body));
            Save(zip, "word/styles.xml", new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W),
                Style("Normal", "Normal", 24), Style("Title", "Title", 36, true),
                Style("Heading1", "heading 1", 30, true), Style("Heading2", "heading 2", 26, true),
                Style("Quote", "Quote", 22), Style("Meta", "Source information", 21)));
            Save(zip, "word/_rels/document.xml.rels", relations);
        }
        token.ThrowIfCancellationRequested();
        ValidateFeishuPackage(path, images);
        var hint = $"已嵌入 {images} 张图（含 {math} 个排版公式）";
        return fallback == 0 ? hint : hint + $"。另有 {fallback} 处公式无法绘制，已保留 LaTeX 原文。";
    }

    private static bool IsPrefix(string label) => label is "原文" or "译文" or "题注译文" or "修订译文" or
        "表注" or "图注" or "字符" or "所在段译文" or "对照段译文" or "另一篇的译文" or "我的笔记";

    /// <summary>关闭压缩包后沿每条 r:embed 反查实际媒体文件，再由调用方原子替换目标。</summary>
    internal static void ValidateFeishuPackage(string path, int expected)
    {
        if (new FileInfo(path).Length > 600_000_000)
            throw new InvalidDataException("文档超过飞书的 600 MB 导入上限，请按筛选结果分批导出。");
        using var zip = ZipFile.OpenRead(path);
        XDocument Read(string name)
        {
            using var stream = zip.GetEntry(name)?.Open() ?? throw new InvalidDataException("文档结构不完整，原文件已保留。");
            return XDocument.Load(stream);
        }

        var rels = Read("word/_rels/document.xml.rels").Descendants(Relationships + "Relationship").ToArray();
        var links = rels.Where(r => (string?)r.Attribute("Type") == R.NamespaceName + "/image")
            .ToDictionary(e => e.Attribute("Id")!.Value, e => e.Attribute("Target")!.Value);
        var doc = Read("word/document.xml");
        var refs = doc.Descendants(A + "blip").Select(i => (string?)i.Attribute(R + "embed")).ToArray();
        if (rels.Any(r => r.Attribute("TargetMode") is not null) ||
            doc.Descendants(WP + "anchor").Any() || doc.Descendants(WP + "inline").Count() != expected ||
            links.Count != expected || refs.Length != expected || refs.Distinct().Count() != expected ||
            refs.Any(r => r is null || !links.TryGetValue(r, out var name) ||
                !name.StartsWith("media/", StringComparison.Ordinal) || zip.GetEntry("word/" + name) is not { Length: > 0 }))
            throw new InvalidDataException("笔记图片与文档引用不一致，已停止保存。");
    }
}
