using System.Buffers.Binary;
using System.Text.Json;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;

namespace LightTranslate.Core.Tests.Reading;

public sealed class MarginMarkupTests
{
    private const string OnePixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

    private static MarginPicture Picture() => new(Guid.NewGuid(), Convert.FromBase64String(OnePixel), "混淆矩阵");

    [Fact]
    public void SplitRetainsGroupDrawingAndMarksEvenWhenTitleAndTextAreEmpty()
    {
        var a = new NoteItem { Image = Picture().Preview, Markup = Markup() };
        var b = new NoteItem { Image = Picture().Preview };
        var group = NoteItem.Group([a, b]) with { Title = "", Ink = new([2, 9], Picture().Preview), Markup = Markup() };
        var items = new ResearchNotebook("复现", [group]).Split(0).Items;
        Assert.Equal(3, items.Count);
        Assert.Equal(group.Ink, items[0].Ink);
        Assert.Equal(group.Markup, items[0].Markup);
        Assert.Equal(a, items[1]);
        Assert.Equal(b, items[2]);
    }

    [Theory]
    [InlineData(@"\(x_i\)")]
    [InlineData(@"\[x_i\]")]
    [InlineData(@"\\(x_i\\)")]
    [InlineData("~~~math\nx_i\n~~~")]
    [InlineData("\u0060\u0060\u0060latex\nx_i\n\u0060\u0060\u0060")]
    [InlineData(@"\begin{aligned} x &= y \end{aligned}")]
    [InlineData("$x_i$")]
    public void FormulaEntriesDoNotNestExistingDelimiters(string raw)
    {
        Assert.True(MathTextParser.HasDisplayFormula(raw));
        Assert.Equal(raw, MathTextParser.AsFormulaEntry(raw));
        Assert.Equal("$$x_i$$", MathTextParser.AsFormulaEntry("x_i"));
        Assert.False(MathTextParser.HasDisplayFormula("~~~python\nprint('$x_i$')\n~~~"));
    }

    private static MarginMarkup Markup() => new()
    {
        Color = MarginColor.Coral,
        Symbol = MarginSymbol.Question,
        Pictures = [Picture()]
    };

    [Fact]
    public void NoNewPropertiesInReadingNotesWithoutAttachments()
    {
        var note = new ReadingNote("one", "疑问", "需要验证");
        var payload = JsonSerializer.Serialize(note);
        Assert.DoesNotContain("Markup", payload);
        Assert.Equal(note, JsonSerializer.Deserialize<ReadingNote>(payload));
        Assert.Null(JsonSerializer.Deserialize<ReadingNote>("""{"BlockId":"one","Category":"疑问","Comment":"需要验证"}""")!.Markup);
    }

    [Fact]
    public void OnlyTheEditableAndRenderedImagesAreSerialized()
    {
        var picture = Picture();
        var drawing = picture with { Strokes = [42, 6], Original = picture.Preview };
        var markup = Markup() with { Pictures = [drawing] };
        var encoded = JsonSerializer.Serialize(markup);
        Assert.DoesNotContain("Background", encoded);
        Assert.DoesNotContain("SearchText", encoded);
        Assert.DoesNotContain("Description", encoded);
        Assert.Equal(drawing.Original, drawing.Background);
        Assert.Equal(picture.Preview, picture.Background);
        Assert.Equal(2 * picture.Preview.Length + 2, markup.Size);
        var saved = JsonSerializer.Deserialize<MarginMarkup>(encoded)!;
        Assert.True(saved.IsValid());
        Assert.Equal("疑问 · 珊瑚", saved.Description);
        Assert.Contains("混淆矩阵", saved.SearchText);
        Assert.Equal(drawing.Background, saved.Pictures.Single().Background);
        Assert.Equal(drawing.Strokes, saved.Pictures.Single().Strokes);
    }

    [Fact]
    public void InvalidMetadataOrUnsupportedContainerIsRejected()
    {
        var picture = Picture();
        Assert.True(picture.IsValid());
        Assert.False((picture with { Id = Guid.Empty }).IsValid());
        Assert.False((picture with { Caption = new string('字', MarginPicture.MaxCaption + 1) }).IsValid());
        Assert.False((picture with { Preview = [1, 2, 3] }).IsValid());
        Assert.False((picture with { Preview = new byte[100] }).IsValid());
        Assert.False((picture with { Strokes = [] }).IsValid());
        Assert.False((picture with { Strokes = new byte[MarginPicture.MaxStrokeBytes + 1] }).IsValid());
        Assert.False((picture with { Original = picture.Preview }).IsValid());
        Assert.False((picture with { Preview = new byte[MarginPicture.MaxPngBytes + 1] }).IsValid());
        Assert.False((picture with { Caption = null! }).IsValid());
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(9000, 1)]
    [InlineData(1, 3000)]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    public void RejectsInvalidPngDimensionsBeforeDecoding(uint width, uint height)
    {
        var picture = Picture();
        BinaryPrimitives.WriteUInt32BigEndian(picture.Preview.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(picture.Preview.AsSpan(20), height);
        Assert.False(picture.IsValid());
    }

    [Fact]
    public void EnforcesImageCountIdentifiersAndMarkDomain()
    {
        var m = Markup();
        var first = m.Pictures[0];
        Assert.False((m with { Color = (MarginColor)99 }).IsValid());
        Assert.False((m with { Symbol = (MarginSymbol)(-5) }).IsValid());
        Assert.False((m with { Pictures = null! }).IsValid());
        Assert.False((m with { Pictures = [null!] }).IsValid());
        Assert.False((m with { Pictures = [first, first] }).IsValid());
        var eight = Enumerable.Range(0, MarginMarkup.MaxPictures).Select(_ => Picture()).ToArray();
        Assert.True((m with { Pictures = eight }).IsValid());
        Assert.False((m with { Pictures = [.. eight, Picture()] }).IsValid());
        Assert.True(new MarginMarkup().IsEmpty);
        var line = new MarginMarkup { UnderlineOnly = true };
        Assert.False(line.IsEmpty);
        Assert.Equal("下划线", line.Description);
        Assert.True(line.WithoutPictures()?.UnderlineOnly);
        Assert.Null(new MarginMarkup { Pictures = eight }.WithoutPictures());
        Assert.Equal(m.Description, m.WithoutPictures()!.Description);
        Assert.Empty(m.WithoutPictures()!.Pictures);
        Assert.Single(m.Pictures);
    }

    [Fact]
    public void SizeIsCountedAcrossAllEntriesBeforeWriting()
    {
        var book = ReadingSnapshot.Example();
        var bytes = new byte[MarginPicture.MaxPngBytes];
        var png = Picture().Preview;
        png.AsSpan(0, 33).CopyTo(bytes);
        png.AsSpan(^12).CopyTo(bytes.AsSpan(^12));
        var notes = Enumerable.Range(0, 9).Select(i => new ReadingNote(i.ToString(), "要点", "")
        {
            Markup = new() { Pictures = [Picture() with { Preview = bytes }] }
        }).ToArray();
        Assert.True(MarginMarkup.FitsBook(book with { Notes = notes[..8] }));
        Assert.False(MarginMarkup.FitsBook(book with { Notes = notes }));
    }

    [Fact]
    public void AttachedNoteIsSearchableAndCollectedAsIndependentSnapshot()
    {
        var book = ReadingSnapshot.Example();
        var block = ReadingGuide.VisibleBlocks(book.Layout)[2];
        var note = new ReadingNote(block.Id, "要点", "") { Markup = Markup() };
        book = book with { Notes = [note] };
        Assert.Contains("珊瑚", ReadingGuide.FindText(block, note, "珊瑚"));
        Assert.Contains("混淆矩阵", ReadingGuide.FindText(block, note, "混淆矩阵"));
        var material = NotebookMaterial.FromText(book, Guid.NewGuid(), block, 2, note);
        Assert.True(NoteSources.Contains(material, ["图", "疑问", "批注"]));
        Assert.False(NoteSources.Contains(material, ["手写"]));
        Assert.True(NoteSources.Contains(material with
        {
            Markup = Markup() with
            {
                Pictures = [Picture() with { Strokes = [1] }]
            }
        }, ["手写"]));
        var without = material with { Markup = null };
        Assert.Null(without.Markup);
        Assert.NotNull(note.Markup);
    }

    [Fact]
    public void MarkdownIncludesCaptionAndSafeRelativePictureLink()
    {
        var book = ReadingSnapshot.Example();
        var picture = Picture() with { Caption = "![外部资源](https://example.invalid/image.png) <img>" };
        var note = book.Notes[0] with { Markup = Markup() with { Pictures = [picture] } };
        var text = ReadingNoteWriter.Write(book with { Notes = [note] }, "My pictures");
        Assert.Contains($"![笔记配图](My%20pictures/note-{picture.Id:N}.png)", text);
        Assert.Contains("疑问 · 珊瑚", text);
        Assert.DoesNotContain("![外部资源](https", text);
        Assert.DoesNotContain("<img>", text);
    }

    [Fact]
    public void MarkdownKeepsMathOperatorsAndEscapesLinksInNearbyText()
    {
        const string measure = @"$p<0.05$，$\mathbb{E}\![z]$ 和 $f_{[a,b]}(x)$，$x<y$";
        var mixed = ReadingNoteWriter.MarkdownFragment(measure + " ![源](https://example.invalid/) <img>");
        Assert.StartsWith(@"$p<0.05$，$\mathbb{E}\![z]$ 和 $f_{[a,b]}(x)$，$x\lt y$", mixed);
        Assert.DoesNotContain("![源](", mixed);
        Assert.DoesNotContain("<img>", mixed);
        Assert.DoesNotContain("&lt;0.05", mixed);
        Assert.DoesNotContain("<img", ReadingNoteWriter.MarkdownFragment(@"$\text{<img src=x>}$"));
        Assert.Equal("$[0,1](x)$", ReadingNoteWriter.MarkdownFragment("$[0,1](x)$"));
    }
}
