using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Tests.Reading;

public class FeishuNotesTests : IDisposable
{
    private readonly string _output = Path.Combine(Path.GetTempPath(), "notebook-" + Guid.NewGuid() + ".docx");

    private static byte[] Image()
    {
        using var pixels = new SKBitmap(60, 30);
        pixels.Erase(SKColors.Teal);
        using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static ReadingSnapshot Fixture(string comment = "一条中文按语")
    {
        var book = ReadingSnapshot.FromText("Figure 1. A result.", "Simulation");
        return book with
        {
            Layout = book.Layout with
            {
                SourcePath = Path.Combine("C:\\private-folder", "publication.pdf"),
                Blocks = [book.Layout.Blocks[0] with
                {
                    Kind = DocumentBlockKind.FigureCaption, Translation = "图 1. 结果。", Status = DocumentBlockStatus.Done
                }]
            },
            Annotations = [new PageAnnotation(Guid.NewGuid(), 1, new ScreenRect(20, 20, 20, 10),
                AnnotationKind.Figure, "图示", book.Layout.Blocks[0].Text, comment, Image())]
        };
    }

    private string DocumentText()
    {
        using var archive = ZipFile.OpenRead(_output);
        using var stream = archive.GetEntry("word/document.xml")!.Open();
        return XDocument.Load(stream).Root!.Value;
    }

    [Fact]
    public async Task PreservesCaptionTranslationAndCommentWithoutPrivateSourceFolder()
    {
        await NotebookExport.WriteFeishuAsync(_output, Fixture("测量 & <复核>\n第二行"), default);
        var text = DocumentText();
        Assert.Contains("题注译文", text);
        Assert.Contains("图 1. 结果。", text);
        Assert.Contains("测量 & <复核>", text);
        Assert.Contains("第二行", text);
        Assert.DoesNotContain("private-folder", text);
        NotebookWordWriter.ValidateFeishuPackage(_output, 1);
    }

    [Fact]
    public async Task DoesNotInferAmbiguousCaptionTranslations()
    {
        var book = Fixture();
        var original = book.Layout.Blocks[0];
        var layout = book.Layout with { Blocks = [original, original with { Id = "other", Translation = "另一图注" }] };
        await NotebookExport.WriteFeishuAsync(_output, book with { Layout = layout }, default);
        Assert.DoesNotContain("题注译文", DocumentText());
    }

    [Fact]
    public async Task InvalidImageCannotOverwriteOlderFile()
    {
        File.WriteAllText(_output, "prior");
        var book = Fixture();
        book = book with { Annotations = [book.Annotations[0] with { Image = [1, 3, 98, 223] }] };
        await Assert.ThrowsAsync<InvalidDataException>(() => NotebookExport.WriteFeishuAsync(_output, book, default));
        Assert.Equal("prior", File.ReadAllText(_output));
    }

    [Fact]
    public async Task MissingEmbeddedImageIsRejected()
    {
        await NotebookExport.WriteFeishuAsync(_output, Fixture(), default);
        using (var archive = ZipFile.Open(_output, ZipArchiveMode.Update))
            archive.GetEntry("word/media/image1.png")!.Delete();
        Assert.Throws<InvalidDataException>(() => NotebookWordWriter.ValidateFeishuPackage(_output, 1));
    }

    [Fact]
    public async Task UnrenderableMathRetainsExactSource()
    {
        const string input = @"$$\badcommand{p_{2}}$$";
        var message = await NotebookExport.WriteFeishuAsync(_output, Fixture(input), default, _ => null);
        Assert.Contains("LaTeX", message);
        Assert.Contains(input, DocumentText());
    }

    [Fact]
    public async Task SimpleVariablesRemainEditable()
    {
        await NotebookExport.WriteFeishuAsync(_output, Fixture("设 $x$ 和 $y$ 表示输入。"), default);
        Assert.Contains("设 x 和 y 表示输入。", DocumentText());
    }

    [Fact]
    public async Task CancellingDoesNotReplaceOrTruncateExistingNotes()
    {
        File.WriteAllText(_output, "prior");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NotebookExport.WriteFeishuAsync(_output, Fixture(), cancellation.Token));
        Assert.Equal("prior", File.ReadAllText(_output));
    }

    [Fact]
    public async Task FeishuTargetIsAlwaysDocx()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            NotebookExport.WriteFeishuAsync(_output + ".md", Fixture(), default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FourPapersAndTwelveCitationsSurviveWordExport(bool feishu)
    {
        var papers = Enumerable.Range(0,4).Select(number =>
        {
            var paper = PaperRecord.Empty($"Study {number+1}");
            var id = Guid.NewGuid();
            for (var field=0;field<3;field++)
                paper = paper.Attach(field,new NoteItem { Kind=NoteElement.Figure, Paper=id, CropId=Guid.NewGuid(),
                    Source=paper.Title, Locator=$"第 {field+1} 页", Image=Image(), Body=$"critical note {number}_{field}" })
                    .SetValue(field,$"claim {number}_{field}");
            return paper;
        });
        var table = PaperRecord.TableFor(papers);
        await NotebookExport.WriteResearchAsync(_output,new ResearchNotebook("证据检查",[table]),feishu,default);
        using var zip=ZipFile.OpenRead(_output);
        var xml=XDocument.Load(zip.GetEntry("word/document.xml")!.Open());
        var body=xml.Root!.Value;
        Assert.Equal(12,xml.Descendants().Count(x=>x.Name.LocalName=="inline"));
        Assert.Equal(30,xml.Descendants().Count(x=>x.Name.LocalName=="tc"));
        Assert.Contains(xml.Descendants(),x=>x.Name.LocalName=="tblHeader");
        Assert.Contains(xml.Descendants(),x=>x.Name.LocalName=="cantSplit");
        foreach (var citation in table.Citations)
        {
            Assert.Equal(3,body.Split(citation.Mark).Length);
            Assert.Contains(citation.Material.Body,body);
        }
        Assert.DoesNotContain(zip.Entries,e=>e.FullName.Contains("external"));
    }

    [Fact]
    public async Task SubscriptsAndSuperscriptsAreNeverDroppedFromNotebookPdf()
    {
        var file=Path.ChangeExtension(_output,".pdf");
        try
        {
            var sample=new NoteItem { Kind=NoteElement.Text,Body="Risk Sᵢ and area x²" };
            var hint=await NotebookExport.WriteResearchAsync(file,new ResearchNotebook("Symbol proof",[sample]),false,default);
            using var pdf=UglyToad.PdfPig.PdfDocument.Open(file);
            var text=pdf.GetPage(1).Text.Normalize(NormalizationForm.FormKC);
            Assert.Contains("Si",text);
            Assert.Contains("x2",text);
            Assert.DoesNotContain("缺少",hint);
        }
        finally { if(File.Exists(file))File.Delete(file); }
    }

    [Fact]
    public async Task RepeatsHeadersAndPreservesAllLongTableRowsInPdf()
    {
        var file = Path.ChangeExtension(_output,".pdf");
        try
        {
            var rows = Enumerable.Range(1,100).Select(i => $"ROW{i:000}\tData for part {i} with a value\t{i+500}");
            var part = new NoteItem { Kind = NoteElement.Table, Table="SourceLabel\tSection\tMeasure\n"+string.Join("\n", rows) };
            await NotebookExport.WriteResearchAsync(file,new ResearchNotebook("Long table",[part]),false,default);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(file);
            Assert.True(pdf.NumberOfPages >= 3);
            var pages = pdf.GetPages().Select(page=>page.Text).ToArray();
            Assert.All(pages,s=>Assert.Contains("SourceLabel",s));
            var all = string.Concat(pages);
            for (var i=1;i<=100;i++) Assert.Equal(2,all.Split($"ROW{i:000}").Length);
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    public void Dispose()
    {
        if (File.Exists(_output)) File.Delete(_output);
    }
}
