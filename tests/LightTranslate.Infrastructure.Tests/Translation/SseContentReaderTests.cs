using System.Text;
using LightTranslate.Core.Translation;
using System.IO;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Translation;

public sealed class SseContentReaderTests
{
    [Theory]
    [InlineData("stop")]
    [InlineData("length")]
    [InlineData("content_filter")]
    public async Task ReadAsync_RecognizesFinishReasonWithoutDone(string reason)
    {
        var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"译文\"}}]}\n\n" +
            $"data: {{\"choices\":[{{\"delta\":{{}},\"finish_reason\":\"{reason}\"}}]}}\n\n";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));
        var result = await SseContentReader.ReadAsync(stream, null, CancellationToken.None);
        Assert.True(result.Completed);
        Assert.Equal(reason, result.FinishReason);
        Assert.Equal("译文", result.Content);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"choices\":[null]}")]
    [InlineData("{\"error\":{\"message\":\"provider failed\"}}")]
    public async Task ReadAsync_RejectsInvalidShapesAndProviderErrors(string payload)
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes($"data: {payload}\n\n"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SseContentReader.ReadAsync(stream, null, CancellationToken.None));
    }

    [Fact]
    public async Task ReadAsync_CombinesChunksAndReportsProgress()
    {
        const string sse =
            """
            data: {"model":"fake-model","choices":[{"delta":{"content":"你"}}]}

            data: {"choices":[{"delta":{"content":"好"}}]}

            data: [DONE]

            """;
        await using var stream = new MemoryStream(
            Encoding.UTF8.GetBytes(sse));
        var updates = new List<string>();

        var result = await SseContentReader.ReadAsync(
            stream,
            new ImmediateProgress<string>(updates.Add),
            CancellationToken.None);

        Assert.Equal("你好", result.Content);
        Assert.True(result.Completed);
        Assert.Equal("fake-model", result.Model);
        Assert.Equal(["你", "你好"], updates);
    }

    [Fact]
    public async Task ReadAsync_ReportsIncompleteStreamWithoutDoneMarker()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"部分\"}}]}\n\n";
        await using var stream = new MemoryStream(
            Encoding.UTF8.GetBytes(sse));

        var result = await SseContentReader.ReadAsync(
            stream,
            progress: null,
            CancellationToken.None);

        Assert.Equal("部分", result.Content);
        Assert.False(result.Completed);
    }

    [Fact]
    public async Task ReadAsync_RejectsInvalidJsonEvent()
    {
        await using var stream = new MemoryStream(
            Encoding.UTF8.GetBytes("data: nope\n\n"));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => SseContentReader.ReadAsync(
                stream,
                progress: null,
                CancellationToken.None));
    }

    [Fact]
    public async Task ReadAsync_HonorsCancellation()
    {
        await using var stream = new MemoryStream([]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SseContentReader.ReadAsync(
                stream,
                progress: null,
                cancellation.Token));
    }

    [Theory]
    [InlineData(": keep-alive\n\n")]
    [InlineData("data: {\"choices\":[{\"delta\":{}}]}\n\n")]
    [InlineData("data: {\"choices\":[]}\n\n")]
    public async Task HeartbeatsDoNotKeepAStalledTranslationAlive(string pulse)
    {
        await using var stream = new PulseStream(pulse);
        var error = await Assert.ThrowsAsync<TranslationException>(() => SseContentReader.ReadAsync(
            stream, null, CancellationToken.None, TimeSpan.FromMilliseconds(200)));
        Assert.Equal(TranslationFailureKind.Timeout, error.Kind);
        Assert.Equal("已收到", error.PartialText);
    }

    [Theory]
    [InlineData("content")]
    [InlineData("reasoning_content")]
    public async Task RealProgressRenewsIdleIntervalWithoutExposingReasoning(string field)
    {
        await using var stream = new PulseStream(
            "data: {\"choices\":[{\"delta\":{\"" + field + "\":\"文\"}}]}\n\n");
        var updates = new List<string>();
        var result = await SseContentReader.ReadAsync(stream,
            new ImmediateProgress<string>(updates.Add), CancellationToken.None, TimeSpan.FromMilliseconds(350));
        Assert.True(result.Completed);
        Assert.Equal(field == "content" ? "已收到" + new string('文', 20) : "已收到", result.Content);
        Assert.Equal(result.Content, updates[^1]);
        Assert.Equal(field == "content" ? 21 : 1, updates.Count);
    }

    // 每个包独立到达，避免 StreamReader 预读完整内存流而掩盖超时。
    private sealed class PulseStream(string pulse) : MemoryStream
    {
        private int _step;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var step = _step++;
            if (step > 21) return 0;
            if (step > 0) await Task.Delay(25, cancellationToken);
            var chunk = step switch
            {
                0 => "data: {\"choices\":[{\"delta\":{\"content\":\"已收到\"}}]}\n\n",
                21 => "data: [DONE]\n\n",
                _ => pulse
            };
            return Encoding.UTF8.GetBytes(chunk, buffer.Span);
        }
    }

    private sealed class ImmediateProgress<T>(Action<T> report)
        : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
