using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Reading;

public sealed class ReadingServicesTests
{
    private static readonly TranslationServiceOptions Options = new() { Model = "local-only" };

    [Fact]
    public async Task InlineMath_DoesNotReachTranslationServiceOrGetRewritten()
    {
        var model = new Model { Reply = "令 [[QY0]] 为目标。" };
        var translator = new DocumentTranslator([], model, Options);
        var input = ReadingSnapshot.FromText(@"Let $\hat{y}_i$ be the target.", "样例");
        var result = await translator.TranslateSelectionAsync(input.Layout, null, [], null, default);
        var request = Assert.Single(model.Requests);
        Assert.DoesNotContain(@"$\hat{y}_i$", request.Text);
        Assert.Contains("[[QY0]]", request.Text);
        Assert.True(request.Options.SkipMathRepair);
        Assert.Equal(@"令 $\hat{y}_i$ 为目标。", result.Layout!.Blocks[0].Translation);
        var bad = new DocumentTranslator([], new Model(), Options);
        var missing = await bad.TranslateSelectionAsync(input.Layout, null, [], null, default);
        Assert.Equal(DocumentBlockStatus.Failed, missing.Layout!.Blocks[0].Status);
        Assert.Null(missing.Layout.Blocks[0].Translation);
    }

    [Fact]
    public async Task LocalRead_AndSelectiveTranslation_RespectScopeAndUseCurrentModel()
    {
        var path = Path.Combine(Path.GetTempPath(), "study-" + Guid.NewGuid() + ".md");
        const string text = """
            # Reading

            ## Results

            Loss is lower by 3%.

            This paragraph is private.

            | name | count |
            |---|---|
            | secret | 10 |

            $$\alpha + 2$$

            ## References

            [12] Example author.
            """;
        await File.WriteAllTextAsync(path, text);
        try
        {
            var model = new Model();
            var options = Options;
            var supplierCalls = 0;
            var translator = new DocumentTranslator([new MarkdownDocumentReader()], model, () =>
            {
                Interlocked.Increment(ref supplierCalls);
                return options;
            });
            var local = await translator.ReadAsync(path, CancellationToken.None);
            Assert.Empty(model.Requests);
            Assert.Equal(0, supplierCalls);
            var layout = Assert.IsType<DocumentLayout>(local.Layout);
            var selected = layout.Blocks.Single(block => block.Text.StartsWith("Loss"));
            var ids = layout.Blocks.Where(block => !block.IsTranslatable).Select(block => block.Id).ToHashSet();
            ids.Add(selected.Id);
            options = Options with { Model = "other-model" };
            var result = await translator.TranslateSelectionAsync(layout, ids,
                [new("Loss", "损失"), new("private", "保密")], null, CancellationToken.None);
            var call = Assert.Single(model.Requests);
            Assert.Equal("other-model", call.Options.Model);
            Assert.Equal("Loss is lower by 3%.", call.Text);
            Assert.Contains("Results", call.Options.SystemPromptOverride);
            Assert.Contains("损失", call.Options.SystemPromptOverride);
            Assert.DoesNotContain("保密", call.Options.SystemPromptOverride);
            Assert.DoesNotContain("secret", call.Options.SystemPromptOverride);
            Assert.DoesNotContain(path, call.Options.SystemPromptOverride);
            Assert.Equal(layout.Blocks.Count, result.Layout!.Blocks.Count);
            Assert.Single(result.Layout.Blocks.Where(block => block.Status == DocumentBlockStatus.Done));
            Assert.Equal(DocumentBlockStatus.Pending, layout.FindBlock(selected.Id)!.Status);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Stop_RetainsCompletedResultsAndRestoresPending()
    {
        var layout = ReadingSnapshot.FromText("First.\n\nSecond.\n\nThird.", "example").Layout;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var model = new Model();
        var progress = new InlineProgress(update =>
        {
            if (update.Block.Status == DocumentBlockStatus.Done) cancel.Cancel();
        });
        var translator = new DocumentTranslator([], model, Options);
        var result = await translator.TranslateSelectionAsync(layout, null, [], progress, cancel.Token);
        Assert.True(result.Succeeded);
        Assert.Contains("已停止", result.Message);
        Assert.Contains(result.Layout!.Blocks, b => b.Status == DocumentBlockStatus.Done && b.Translation == "已有译文");
        Assert.Contains(result.Layout.Blocks, b => b.Status == DocumentBlockStatus.Pending);
        Assert.DoesNotContain(result.Layout.Blocks, b => b.Status == DocumentBlockStatus.Translating);
    }

    [Fact]
    public async Task FailedRetranslation_KeepsPriorVersionAndDoesNotOverCountProgress()
    {
        var layout = ReadingSnapshot.FromText("Sample.", "example", "旧译文").Layout;
        var model = new Model { Fail = true };
        var progress = new List<DocumentTranslationProgress>();
        var translator = new DocumentTranslator([], model, Options);
        var attempt = await translator.TranslateSelectionAsync(layout, null, [],
            new InlineProgress(update => progress.Add(update.Progress)), default);
        var preserved = Assert.Single(attempt.Layout!.Blocks);
        Assert.Equal("旧译文", preserved.Translation);
        Assert.Equal(DocumentBlockStatus.Done, preserved.Status);
        Assert.NotEmpty(preserved.FailureMessage);
        Assert.Equal(1, progress[^1].Fraction);
        Assert.Equal(1, progress[^1].Failed);
        Assert.Equal(0, progress[^1].Completed);
        Assert.Single(model.Requests);
    }

    [Fact]
    public async Task SkipAndCompletionAreCountedSeparately()
    {
        var layout = ReadingSnapshot.FromText("Body\n\n$$a=b$$\n\nSecond.", "example").Layout;
        var model = new Model();
        var translator = new DocumentBlockTranslator(model, Options);
        var progress = new List<DocumentTranslationProgress>();
        translator.StatusSink = new InlineProgress(update => progress.Add(update.Progress));
        var results = await translator.TranslateBlocksAsync(layout.Blocks, default);
        Assert.Equal(3, results.Count);
        Assert.Equal(2, model.Requests.Count);
        Assert.Equal(2, progress[^1].Completed);
        Assert.Equal(1, progress[^1].Skipped);
        Assert.Equal(1, progress[^1].Fraction);
        Assert.All(progress, p => Assert.InRange(p.Fraction, 0, 1));
        Assert.All(progress, p => Assert.True(p.Translating <= p.Pending));
    }

    [Theory]
    [InlineData("Only a toy example.", "Only a toy example.")]
    [InlineData("An invented quote.", "")]
    [InlineData("only a toy example.", "")]
    public async Task Question_OnlyQuotesVerbatimEvidence(string quote, string expected)
    {
        var model = new Model { Reply = JsonSerializer.Serialize(new { answer = "示例", quote }) };
        var block = ReadingSnapshot.FromText("Only a toy example.", "Private name", "不要发送的译文").Layout.Blocks[0];
        var assistant = new ReadingAssistant(model, () => Options);
        var answer = await assistant.AskAsync(block, "依据是什么？", default);
        Assert.Equal(expected, answer.Quote);
        var request = Assert.Single(model.Requests);
        Assert.True(request.Options.SkipMathRepair);
        Assert.DoesNotContain("Private", request.Text);
        Assert.DoesNotContain("不要发送", request.Text);
        using var body = JsonDocument.Parse(request.Text);
        Assert.Equal(block.Text, body.RootElement.GetProperty("passage").GetString());
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public async Task Question_RefusesNonTextAndFallsBackWithoutAdditionalRequests()
    {
        var model = new Model { Reply = "纯文本回答" };
        var assistant = new ReadingAssistant(model, () => Options);
        var demo = ReadingSnapshot.Example();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            assistant.AskAsync(demo.Layout.Blocks[7], "问题", default));
        Assert.Empty(model.Requests);
        var answer = await assistant.AskAsync(demo.Layout.Blocks[2], "问题", default);
        Assert.Equal("纯文本回答", answer.Answer);
        Assert.Equal("", answer.Quote);
        Assert.Single(model.Requests);
    }

    [Fact]
    public async Task EncryptedSession_RoundTripsAndRejectsTampering()
    {
        var path = Path.Combine(Path.GetTempPath(), "study-" + Guid.NewGuid() + ReadingFile.Extension);
        try
        {
            var snapshot = ReadingSnapshot.Example() with
            {
                CurrentBlockId = "p1-b8", PinnedBlockId = "p1-b5", ViewportBlockId = "p1-b7", ViewportFraction = 0.36,
                Notes = [new ReadingNote("p1-b2", "疑问", "PrivateNote123")
                    { RelatedBlockId = "p1-b5", Excerpt = "100 samples" }],
                Scale = 1.3, Appearance = new ReadingAppearance(ReadingPaper.Warm, true, 1, false)
            };
            await ReadingFile.SaveAsync(path, snapshot, default);
            var loaded = await ReadingFile.LoadAsync(path, default);
            Assert.Equal(snapshot.CurrentBlockId, loaded.CurrentBlockId);
            Assert.Equal(snapshot.Notes[0], loaded.Notes[0]);
            Assert.Equal(snapshot.PinnedBlockId, loaded.PinnedBlockId);
            Assert.Equal(snapshot.ViewportFraction, loaded.ViewportFraction);
            Assert.Equal(snapshot.Layout.Blocks[1].Rect, loaded.Layout.Blocks[1].Rect);
            Assert.Equal(snapshot.Layout.Blocks[3].Text, loaded.Layout.Blocks[3].Text);
            Assert.Equal(snapshot.Scale, loaded.Scale);
            Assert.Equal(snapshot.Appearance, loaded.Appearance);
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.DoesNotContain("PrivateNote123", Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain("Accuracy", Encoding.UTF8.GetString(bytes));
            bytes[bytes.Length / 2] ^= 1;
            await File.WriteAllBytesAsync(path, bytes);
            await Assert.ThrowsAsync<CryptographicException>(() => ReadingFile.LoadAsync(path, default));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task BabelTracking_ImportsPairsWithoutRequestingOrInventingLayout()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """
                {"page":[{"paragraph":[{"input":"<style>Analysis</style>","output":"分析"},
                {"input":"1 Method","output":"1 方法"},{"input":"Body","output":"正文"},
                {"input":"Skipped","output":null}]}]}
                """);
            var snapshot = await BabelDocMarkdownExporter.ReadForStudyAsync(path, default);
            Assert.Equal(3, snapshot.Layout.Blocks.Count);
            Assert.Equal("Analysis", snapshot.Layout.Title);
            Assert.Equal(DocumentBlockKind.Heading, snapshot.Layout.Blocks[1].Kind);
            Assert.Equal("正文", snapshot.Layout.Blocks[2].Translation);
            Assert.Empty(snapshot.Layout.SourcePath);
            Assert.NotEmpty(snapshot.Layout.Warnings);
        }
        finally { File.Delete(path); }
    }

    private sealed class InlineProgress(Action<DocumentStatusUpdate> report) : IProgress<DocumentStatusUpdate>
    {
        public void Report(DocumentStatusUpdate value) => report(value);
    }

    private sealed class Model : ITranslationService
    {
        public string Reply { get; init; } = "已有译文";
        public bool Fail { get; init; }
        public ConcurrentQueue<(string Text, TranslationServiceOptions Options)> Requests { get; } = new();

        public Task<TranslationResult> TranslateAsync(string text, TranslationMode mode,
            TranslationServiceOptions options, IProgress<string>? progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Enqueue((text, options));
            if (Fail) throw new TranslationException(TranslationFailureKind.Unknown, "失败");
            return Task.FromResult(TranslationResult.Paragraph(Reply));
        }

        public Task<string> ConvertToLatexAsync(LatexConversionRequest request,
            TranslationServiceOptions options, CancellationToken token) => throw new NotSupportedException();

        public Task<ConnectionTestResult> TestConnectionAsync(TranslationServiceOptions options,
            CancellationToken token) => throw new NotSupportedException();
    }
}
