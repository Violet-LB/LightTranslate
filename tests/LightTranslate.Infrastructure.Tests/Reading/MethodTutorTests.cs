using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Reading;

public sealed class MethodTutorTests
{
    private const string Source = "Given an input vector, the encoder returns a short representation.";
    private static MethodGuide Guide(string text = Source)
    {
        var layout = new DocumentLayout
        {
            SourcePath = "private-name.pdf",
            Blocks = [new DocumentBlock { Id = "a", Kind = DocumentBlockKind.Abstract, PageNumber = 1,
                Text = text, Rect = new(0, 0, 240, 40), Translation = "本地译文不应发送" }]
        };
        return MethodGuide.Build(layout, null, [new(1, "encoder", new(.1, .2, .3, .1))]);
    }

    private const string Lesson = """
        {"overview":"把输入压缩成向量","steps":[
        {"title":"编码","answer":"先编码。","source":1,"quote":"the encoder returns","label":1},
        {"title":"未知","answer":"缺少依据。","source":999,"quote":"the encoder returns","label":30},
        {"title":"引句有误","answer":"尚无法判定。","source":1,"quote":"the encoder is absent"}],
        "talk":"我先看输入，再看编码器。","caution":"样例不含实验结果。"}
        """;

    [Fact]
    public void OnlyExactQuotesAndRealNodeIdsAreLinked()
    {
        var lesson = MethodTutor.Parse(Guide(), "json\n" + Lesson, false);
        Assert.True(lesson.Generated);
        Assert.False(lesson.WithImage);
        Assert.Equal("encoder", lesson.Steps[0].Label?.Text);
        Assert.NotNull(lesson.Steps[0].Source);
        Assert.All(lesson.Steps.Skip(1), step =>
        {
            Assert.Null(step.Source);
            Assert.Null(step.Label);
            Assert.Empty(step.Quote);
        });
        Assert.DoesNotContain("the encoder is absent", lesson.ForNote("示例"));
        Assert.Contains("我先看输入", lesson.ForNote("示例"));
    }

    [Theory]
    [InlineData("not structured")]
    [InlineData("{\"steps\":[null,{}]}")]
    [InlineData("{\"steps\":1}")]
    public void InvalidLessonCannotReplaceTheLocalGuide(string response) =>
        Assert.Throws<InvalidDataException>(() => MethodTutor.Parse(Guide(), response, false));

    [Fact]
    public async Task OnlyAnExplicitImageRequestUsesTheImageProvider()
    {
        var handler = new Recorder();
        using var client = new HttpClient(handler);
        var options = new TranslationServiceOptions { Model = "text-only", ApiKey = "test-only" };
        var tutor = new MethodTutor(new OpenAiCompatibleTranslationService(client),
            () => options, () => options with { Model = "visual" });
        var map = Guide();
        var text = await tutor.ExplainAsync(map, "How does this work?", tutor.Options(false), null, default);
        Assert.Single(handler.Sent);
        Assert.False(text.WithImage);
        var first = handler.Sent[0];
        Assert.Contains("text-only", first);
        Assert.DoesNotContain("image_url", first);
        using var json = JsonDocument.Parse(first);
        var content = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        Assert.Contains(Source, content);
        Assert.Contains("How does this work?", content);
        Assert.DoesNotContain("private-name", content);
        Assert.DoesNotContain("本地译文", content);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIW2P4//8/AwAI/AL+KDvleAAAAABJRU5ErkJggg==");
        var result = await tutor.ExplainAsync(map, "", tutor.Options(true), png, default);
        Assert.True(result.WithImage);
        Assert.Equal(2, handler.Sent.Count);
        using var sent = JsonDocument.Parse(handler.Sent[^1]);
        Assert.Equal("visual", sent.RootElement.GetProperty("model").GetString());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(png),
            sent.RootElement.GetProperty("messages")[1].GetProperty("content")[1]
                .GetProperty("image_url").GetProperty("url").GetString());
        await Assert.ThrowsAsync<InvalidOperationException>(() => tutor.ExplainAsync(
            Guide("password: private-test-only"), "", options, null, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tutor.ExplainAsync(
            map, "password: private-test-only", options, null, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tutor.ExplainAsync(
            map, "", options, null, new CancellationToken(true)));
        Assert.Equal(2, handler.Sent.Count);
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Sent.Add(await request.Content!.ReadAsStringAsync(token));
            var response = new { choices = new[] { new { message = new { content = Lesson }, finish_reason = "stop" } } };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json") };
        }
    }
}
