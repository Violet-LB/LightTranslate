using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using LightTranslate.Core.Text;
using static LightTranslate.Infrastructure.Reading.NotebookExport;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>原生 WordprocessingML。正文可编辑，裁图为嵌入式 PNG，打开时无需访问源文件或网络。</summary>
internal static partial class NotebookWordWriter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const string WordType = "application/vnd.openxmlformats-officedocument.wordprocessingml.";

    public static void Write(Stream file, Part[] parts, CancellationToken token, NoteMathLayout? math = null)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
        var types = new XElement(Types + "Types",
            Default("rels", "application/vnd.openxmlformats-package.relationships+xml"),
            Default("xml", "application/xml"), Default("png", "image/png"),
            Override("document.xml", "document.main"), Override("styles.xml", "styles"),
            Override("footer1.xml", "footer"));
        Save(zip, "[Content_Types].xml", types);
        Save(zip, "_rels/.rels", new XElement(Relationships + "Relationships",
            Link("rId1", "officeDocument", "word/document.xml")));
        var links = new XElement(Relationships + "Relationships",
            Link("styles", "styles", "styles.xml"), Link("footer", "footer", "footer1.xml"));
        var body = new XElement(W + "body");
        var imageIndex = 0;
        XElement AttachImage(Part image, bool inline = false)
        {
            var id = ++imageIndex;
            var path = $"media/region-{id}.png";
            links.Add(Link("pic" + id, "image", path));
            using (var entry = zip.CreateEntry("word/" + path, CompressionLevel.NoCompression).Open())
                entry.Write(image.Png!);
            if (!inline)
            {
                var paragraph = Picture(image, id);
                paragraph.Element(W + "pPr")!.Add(Val("jc", "center"));
                return paragraph;
            }
            var scale = Math.Min(.25, Math.Min(320d / image.Width, 38d / image.Height));
            var run = Picture(image, id, (image.Width * scale, image.Height * scale)).Element(W + "r")!;
            AlignFormulaBaseline(run, image.Height * scale);
            return run;
        }
        var sections = parts.Any(p => p.Style == Format.Section);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var keep = KeepWithFollowing(parts, i);
            token.ThrowIfCancellationRequested();
            if (part.Png != null)
            {
                var picture = AttachImage(part);
                if (keep) picture.Element(W + "pPr")!.Element(W + "pStyle")!.AddAfterSelf(new XElement(W + "keepNext"));
                body.Add(picture);
                continue;
            }
            if (part.Style == Format.Grid) { body.Add(NativeTable(part.Text)); continue; }
            var style = part.Style switch
            {
                Format.Title => "Title", Format.Section => "Heading1", Format.Heading => sections ? "Heading2" : "Heading1", Format.Detail => "Meta",
                Format.Quote => "Quote", _ => "Normal"
            };
            var paragraph = new XElement(W + "p", new XElement(W + "pPr", Val("pStyle", style),
                keep ? new XElement(W + "keepNext") : null,
                part.Text.Length < 280 ? new XElement(W + "keepLines") : null));
            void WriteText(string text)
            {
                var lines = Clean(text).ReplaceLineEndings("\n").Split('\n');
                for (var j = 0; j < lines.Length; j++)
                {
                    var run = new XElement(W + "r");
                    if (j > 0) run.Add(new XElement(W + "br"));
                    run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), lines[j]));
                    paragraph.Add(run);
                }
            }
            if (math == null || part.Style is not (Format.Quote or Format.Text)) WriteText(part.Text);
            else foreach (var piece in MathTextParser.ParseForDisplay(part.Text))
                {
                    if (piece.Kind == MathTextKind.Text || math.Formula(piece) is not { } formula)
                    {
                        WriteText(piece.Source);
                        continue;
                    }
                    if (piece.Kind == MathTextKind.InlineMath) paragraph.Add(AttachImage(formula, true));
                    else
                    {
                        var rest = new XElement(W + "p", new XElement(paragraph.Element(W + "pPr")!));
                        if (paragraph.Elements(W + "r").Any())
                        {
                            KeepLeadWithFormula(paragraph);
                            body.Add(paragraph);
                        }
                        body.Add(AttachImage(formula));
                        paragraph = rest;
                    }
                }
            if (paragraph.Elements(W + "r").Any()) body.Add(paragraph);
        }
        body.Add(new XElement(W + "sectPr",
            new XElement(W + "footerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", "footer")),
            new XElement(W + "pgSz", Attr("w", 12240), Attr("h", 15840)),
            new XElement(W + "pgMar", Attr("top", 1440), Attr("right", 1440), Attr("bottom", 1440),
                Attr("left", 1440), Attr("header", 720), Attr("footer", 720), Attr("gutter", 0))));
        Save(zip, "word/document.xml", new XElement(W + "document",
            new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R),
            new XAttribute(XNamespace.Xmlns + "wp", WP), new XAttribute(XNamespace.Xmlns + "a", A),
            new XAttribute(XNamespace.Xmlns + "pic", Pic), body));
        Save(zip, "word/_rels/document.xml.rels", links);
        Save(zip, "word/styles.xml", new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W),
            Style("Normal", "Normal", 24), Style("Title", "Title", 36, true),
            Style("Heading1", "heading 1", 30, true), Style("Heading2", "heading 2", 26, true), Style("Quote", "Quote", 24),
            Style("Meta", "Source information", 21)));
        Save(zip, "word/footer1.xml", new XElement(W + "ftr", new XAttribute(XNamespace.Xmlns + "w", W),
            new XElement(W + "p", new XElement(W + "pPr", Val("pStyle", "Meta"), Val("jc", "center")),
                new XElement(W + "fldSimple", new XAttribute(W + "instr", "PAGE"),
                    new XElement(W + "r", new XElement(W + "t", "1"))))));
    }

    private static void AlignFormulaBaseline(XElement run, double height)
    {
        // Word 默认让行内图的底边停在字母基线上。用半磅调整，让分式中线靠近正文中部。
        var lower = (int)Math.Round(Math.Clamp(height - 10, 0, 26));
        if (lower > 0)
            run.AddFirst(new XElement(W + "rPr", Val("position", (-lower).ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    private static void KeepLeadWithFormula(XElement? paragraph)
    {
        if (paragraph?.Name != W + "p" || paragraph.Element(W + "pPr") is not { } props ||
            props.Element(W + "keepNext") != null) return;
        var length = paragraph.Descendants(W + "t").Sum(t => t.Value.Length);
        if (length is > 0 and < 240) props.Element(W + "pStyle")?.AddAfterSelf(new XElement(W + "keepNext"));
    }

    private static bool KeepWithFollowing(Part[] parts,int index)
    {
        if (index + 1 >= parts.Length) return false;
        var current = parts[index];
        var next = parts[index+1];
        if (next.Style is not (Format.Detail or Format.Quote or Format.Text) || next.Text.Length > 450) return false;
        if (current.Png != null) return true;
        return (current.Style is Format.Detail or Format.Quote && current.Text.Length < 330) ||
            (current.Style == Format.Text && current.Text.Length <= 180 && next.Text.StartsWith("我的笔记　",StringComparison.Ordinal));
    }

    private static XElement NativeTable(string source)
    {
        var rows = TableCells(source);
        var cols = rows[0].Length;
        var first = rows[0][0] == "比较项" && cols > 1 ? 1210 : 9360 / cols;
        var widths = Enumerable.Range(0,cols).Select(k => k == 0 ? first : (9360-first)/(cols-1)).ToArray();
        var rules = new XElement(W + "tblBorders");
        foreach (var edge in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
            rules.Add(new XElement(W + edge, Attr("val", "single"), Attr("sz", 5), Attr("color", "C9D2DC")));
        var table = new XElement(W + "tbl",
            new XElement(W + "tblPr", new XElement(W + "tblW", Attr("w", 9360), Attr("type", "dxa")),
                rules, new XElement(W + "tblLayout", Attr("type", "fixed"))),
            new XElement(W + "tblGrid", widths.Select(w => new XElement(W + "gridCol", Attr("w", w)))));
        for (var i = 0; i < rows.Length; i++)
        {
            var tr = new XElement(W + "tr");
            tr.Add(new XElement(W + "trPr", new XElement(W + "cantSplit"), i == 0 ? new XElement(W + "tblHeader") : null));
            var col = 0;
            foreach (var cell in rows[i])
            {
                tr.Add(new XElement(W + "tc",
                    new XElement(W + "tcPr", new XElement(W + "tcW", Attr("w", widths[col++]), Attr("type", "dxa")),
                        i == 0 ? new XElement(W + "shd", Attr("val", "clear"), Attr("fill", "E7ECF2")) : null),
                    new XElement(W + "p",
                        new XElement(W + "pPr", new XElement(W + "spacing", Attr("before", 65), Attr("after", 65))),
                        new XElement(W + "r", new XElement(W + "rPr", i == 0 ? new XElement(W + "b") : null, Val("sz", 21)),
                            new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(cell))))));
            }
            table.Add(tr);
        }
        return table;
    }

    private static XElement Picture(Part part, int id, (double Width, double Height)? dimensions = null)
    {
        var size = dimensions ?? Size(part);
        var x = (int)Math.Round(size.Width * 12700);
        var y = (int)Math.Round(size.Height * 12700);
        var name = "Original " + id;
        var picture = new XElement(Pic + "pic",
            new XElement(Pic + "nvPicPr",
                new XElement(Pic + "cNvPr", new XAttribute("id", id), new XAttribute("name", name)),
                new XElement(Pic + "cNvPicPr")),
            new XElement(Pic + "blipFill",
                new XElement(A + "blip", new XAttribute(R + "embed", "pic" + id)),
                new XElement(A + "stretch", new XElement(A + "fillRect"))),
            new XElement(Pic + "spPr",
                new XElement(A + "xfrm",
                    new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                    new XElement(A + "ext", new XAttribute("cx", x), new XAttribute("cy", y))),
                new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
        var inline = new XElement(WP + "inline",
            new XElement(WP + "extent", new XAttribute("cx", x), new XAttribute("cy", y)),
            new XElement(WP + "docPr", new XAttribute("id", id), new XAttribute("name", name),
                new XAttribute("descr", Clean(part.Text))),
            new XElement(WP + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noChangeAspect", 1))),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Pic.NamespaceName), picture)));
        return new XElement(W + "p", new XElement(W + "pPr", Val("pStyle", "Normal")),
            new XElement(W + "r", new XElement(W + "drawing", inline)));
    }

    private static XElement Style(string id, string label, int size, bool heading = false)
    {
        var paragraph = new XElement(W + "pPr",
            heading ? new XElement(W + "keepNext") : null,
            heading ? new XElement(W + "keepLines") : null,
            new XElement(W + "widowControl"),
            new XElement(W + "spacing", Attr("before", id is "Heading1" or "Heading2" ? 240 : 0),
                Attr("after", 120), Attr("line", 270), Attr("lineRule", "auto")),
            id == "Quote" ? new XElement(W + "ind", Attr("left", 260)) : null,
            id == "Heading1" ? Val("outlineLvl", 0) : id == "Heading2" ? Val("outlineLvl", 1) : null);
        return new XElement(W + "style", Attr("type", "paragraph"), Attr("styleId", id),
            id == "Normal" ? Attr("default", 1) : null,
            Val("name", label), id != "Normal" ? Val("basedOn", "Normal") : null, Val("next", "Normal"),
            new XElement(W + "qFormat"), paragraph,
            new XElement(W + "rPr",
                new XElement(W + "rFonts", Attr("ascii", "Times New Roman"), Attr("hAnsi", "Times New Roman"),
                    Attr("eastAsia", heading ? "Microsoft YaHei" : "SimSun"), Attr("cs", "Times New Roman")),
                heading ? new XElement(W + "b") : null, Val("color", id == "Meta" ? "535968" : "11141B"),
                Val("sz", size), Val("szCs", size), new XElement(W + "lang", Attr("val", "en-US"), Attr("eastAsia", "zh-CN"))));
    }

    private static string Clean(string text) => string.Concat(text.EnumerateRunes()
        .Where(r => r.Value > char.MaxValue || XmlConvert.IsXmlChar((char)r.Value))
        .Select(r => r.ToString()));

    private static XAttribute Attr(string key, object value) => new(W + key, value);
    private static XElement Val(string name, object value) => new(W + name, Attr("val", value));
    private static XElement Default(string key, string type) =>
        new(Types + "Default", new XAttribute("Extension", key), new XAttribute("ContentType", type));
    private static XElement Override(string path, string suffix) =>
        new(Types + "Override", new XAttribute("PartName", "/word/" + path), new XAttribute("ContentType", WordType + suffix + "+xml"));
    private static XElement Link(string id, string type, string target) =>
        new(Relationships + "Relationship", new XAttribute("Id", id),
            new XAttribute("Type", R.NamespaceName + "/" + type), new XAttribute("Target", target));

    private static void Save(ZipArchive zip, string name, XElement root)
    {
        using var stream = zip.CreateEntry(name).Open();
        new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).Save(stream, SaveOptions.DisableFormatting);
    }
}
