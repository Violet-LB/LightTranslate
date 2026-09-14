using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Translation;

public sealed class OpenAiCompatibleTranslationServiceTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, TranslationFailureKind.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, TranslationFailureKind.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests, TranslationFailureKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, TranslationFailureKind.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadGateway, TranslationFailureKind.ServiceUnavailable)]
    public async Task TranslateAsync_MapsHttpStatus(
        HttpStatusCode statusCode,
        TranslationFailureKind expectedKind)
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent("{}")
            }));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.TranslateAsync(
                "A paragraph.",
                TranslationMode.Paragraph,
                CreateOptions(),
                progress: null,
                CancellationToken.None));

        Assert.Equal(expectedKind, exception.Kind);
    }

    [Fact]
    public async Task TranslateAsync_MapsBillingErrorBeforeGenericStatus()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(
                HttpStatusCode.PaymentRequired)
            {
                Content = new StringContent(
                    """{"error":{"message":"Insufficient balance"}}""")
            }));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.TranslateAsync(
                "A paragraph.",
                TranslationMode.Paragraph,
                CreateOptions(),
                progress: null,
                CancellationToken.None));

        Assert.Equal(TranslationFailureKind.Billing, exception.Kind);
    }

    [Fact]
    public async Task TranslateAsync_MapsClientTimeout()
    {
        using var client = CreateClient((_, _) =>
            throw new TaskCanceledException("timeout"));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.TranslateAsync(
                "A paragraph.",
                TranslationMode.Paragraph,
                CreateOptions(),
                progress: null,
                CancellationToken.None));

        Assert.Equal(TranslationFailureKind.Timeout, exception.Kind);
    }

    [Fact]
    public async Task TranslateAsync_PropagatesCallerCancellation()
    {
        using var client = CreateClient(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var service = new OpenAiCompatibleTranslationService(client);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.TranslateAsync(
                "A paragraph.",
                TranslationMode.Paragraph,
                CreateOptions(),
                progress: null,
                cancellation.Token));
    }

    [Fact]
    public async Task TranslateAsync_MapsEmptyCompletedStream()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(SseResponse("data: [DONE]\n\n")));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.TranslateAsync(
                "A paragraph.",
                TranslationMode.Paragraph,
                CreateOptions(),
                progress: null,
                CancellationToken.None));

        Assert.Equal(TranslationFailureKind.EmptyResponse, exception.Kind);
    }

    [Fact]
    public async Task TranslateAsync_MapsStreamWithoutDoneAsInterrupted()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(SseResponse(
                "data: {\"choices\":[{\"delta\":{\"content\":\"部分\"}}]}\n\n")));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.TranslateAsync(
                "A paragraph.",
                TranslationMode.Paragraph,
                CreateOptions(),
                progress: null,
                CancellationToken.None));

        Assert.Equal(
            TranslationFailureKind.StreamInterrupted,
            exception.Kind);
    }

    [Fact]
    public async Task TranslateWord_RetriesInvalidJsonOnceWithoutJsonMode()
    {
        var requestBodies = new List<string>();
        var requestCount = 0;
        using var client = CreateClient(async (request, token) =>
        {
            requestBodies.Add(
                await request.Content!.ReadAsStringAsync(token));
            requestCount++;
            var modelContent = requestCount == 1
                ? "not-json"
                : """{"word":"test","phonetic":"/test/","senses":[{"partOfSpeech":"名词","meanings":["测试"]}]}""";
            return JsonResponse(modelContent);
        });
        var service = new OpenAiCompatibleTranslationService(client);

        var result = await service.TranslateAsync(
            "test",
            TranslationMode.Word,
            CreateOptions(),
            progress: null,
            CancellationToken.None);

        Assert.Equal(2, requestCount);
        Assert.NotNull(result.Word);
        using var first = JsonDocument.Parse(requestBodies[0]);
        using var second = JsonDocument.Parse(requestBodies[1]);
        Assert.True(first.RootElement.TryGetProperty(
            "response_format",
            out _));
        Assert.False(second.RootElement.TryGetProperty(
            "response_format",
            out _));
    }

    [Fact]
    public async Task TestConnection_ReturnsActualResponseModel()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"model":"server-model","choices":[{"message":{"content":"OK"}}]}""",
                    Encoding.UTF8,
                    "application/json")
            }));
        var service = new OpenAiCompatibleTranslationService(client);

        var result = await service.TestConnectionAsync(
            CreateOptions(),
            CancellationToken.None);

        Assert.Equal("server-model", result.ResponseModel);
    }

    [Fact]
    public async Task ConvertToLatexAsync_ReturnsNormalizedContent()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(JsonResponse(
                "```latex\n质能关系为 $E = mc^2$。\n```")));
        var service = new OpenAiCompatibleTranslationService(client);

        var latex = await service.ConvertToLatexAsync(
            new LatexConversionRequest { Text = "E = mc^2" },
            CreateOptions(),
            CancellationToken.None);

        // 模型经常无视提示词加上代码围栏，这里必须兜住。
        Assert.Equal("质能关系为 $E = mc^2$。", latex);
    }

    [Fact]
    public async Task ConvertToLatexAsync_RequestsNonStreamingJson()
    {
        string? body = null;
        using var client = CreateClient(async (request, _) =>
        {
            body = await request.Content!.ReadAsStringAsync();
            return JsonResponse("$x^2$");
        });
        var service = new OpenAiCompatibleTranslationService(client);

        await service.ConvertToLatexAsync(
            new LatexConversionRequest { Text = "x^2" },
            CreateOptions(),
            CancellationToken.None);

        using var document = JsonDocument.Parse(body!);
        Assert.False(
            document.RootElement.GetProperty("stream").GetBoolean());
        Assert.False(
            document.RootElement.TryGetProperty(
                "response_format",
                out _));
    }

    [Fact]
    public async Task ConvertToLatexAsync_ThrowsEmptyResponseWhenContentMissing()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"model":"test-model","choices":[]}""",
                    Encoding.UTF8,
                    "application/json")
            }));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.ConvertToLatexAsync(
                new LatexConversionRequest { Text = "x^2" },
                CreateOptions(),
                CancellationToken.None));

        Assert.Equal(
            TranslationFailureKind.EmptyResponse,
            exception.Kind);
    }

    [Fact]
    public async Task ConvertToLatexAsync_ThrowsNotConfiguredWhenApiKeyMissing()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(JsonResponse("$x^2$")));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.ConvertToLatexAsync(
                new LatexConversionRequest { Text = "x^2" },
                new TranslationServiceOptions
                {
                    BaseUrl = "https://example.test/v1",
                    Model = "test-model"
                },
                CancellationToken.None));

        Assert.Equal(TranslationFailureKind.NotConfigured, exception.Kind);
    }

    [Fact]
    public async Task ConvertToLatexAsync_WithImage_UsesImageRejectionMessage()
    {
        using var client = CreateClient((_, _) =>
            Task.FromResult(new HttpResponseMessage(
                HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"error":{"message":"no such field"}}""")
            }));
        var service = new OpenAiCompatibleTranslationService(client);

        var exception = await Assert.ThrowsAsync<TranslationException>(
            () => service.ConvertToLatexAsync(
                new LatexConversionRequest
                {
                    Text = "x^2",
                    Png = new byte[] { 1, 2, 3 }
                },
                CreateOptions(),
                CancellationToken.None));

        // 默认文案「翻译服务拒绝了请求」看不出是模型不支持图片。
        Assert.Contains(
            "图片",
            exception.UserMessage,
            StringComparison.Ordinal);
        Assert.NotEqual(
            "翻译服务拒绝了请求，请检查设置。",
            exception.UserMessage);
    }

    private static TranslationServiceOptions CreateOptions() =>
        new()
        {
            ApiKey = "test-key",
            BaseUrl = "https://example.test/v1",
            Model = "test-model"
        };

    private static HttpClient CreateClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>
            handler) =>
        new(new StubHttpMessageHandler(handler))
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

    private static HttpResponseMessage SseResponse(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                content,
                Encoding.UTF8,
                "text/event-stream")
        };

    private static HttpResponseMessage JsonResponse(string modelContent)
    {
        var content = JsonSerializer.Serialize(new
        {
            model = "test-model",
            choices = new[]
            {
                new
                {
                    message = new { content = modelContent }
                }
            }
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                content,
                Encoding.UTF8,
                "application/json")
        };
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>
            handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
