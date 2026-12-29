using System.Net;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Tests.Fixtures;

namespace LightTranslate.Infrastructure.Tests.Translation;

public sealed class OpenAiCompatibleTranslationServiceTests
{
    [Theory]
    [InlineData(TranslationMode.Word, "猫", "cat")]
    [InlineData(TranslationMode.Paragraph, "这个结果并不意味着因果关系。", "This result does not imply causation.")]
    public async Task ChineseToEnglish_ReturnsEnglishTextWithoutDictionaryParsing(
        TranslationMode mode, string source, string translated)
    {
        var count = 0;
        using var client = CreateClient(async (request, _) =>
        {
            count++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(TranslationPrompts.ChineseToEnglishSystemPrompt,
                body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
            Assert.Equal(source, body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
            Assert.False(body.RootElement.TryGetProperty("response_format", out var unusedFormat));
            return SseResponse("data: " + JsonSerializer.Serialize(new
            {
                choices = new[] { new { delta = new { content = translated } } }
            }) + "\n\ndata: [DONE]\n\n");
        });
        var result = await new OpenAiCompatibleTranslationService(client).TranslateAsync(
            source, mode, CreateOptions() with { Direction = TranslationDirection.ChineseToEnglish },
            null, CancellationToken.None);
        Assert.Equal(translated, result.Text);
        Assert.Equal(TranslationMode.Paragraph, result.Mode);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ChineseToEnglish_MathRepairPreservesEnglishProse()
    {
        const string source = @"激活差异为 $\delta_j$。";
        const string broken = "The activation difference is δj.";
        const string repaired = @"The activation difference is $\delta_j$.";
        var count = 0;
        using var client = CreateClient(async (request, _) =>
        {
            if (++count == 1) return JsonResponse(broken);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var prompt = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
            Assert.Contains("不改变译文语言", prompt);
            using var input = JsonDocument.Parse(
                body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            Assert.Equal(broken, input.RootElement.GetProperty("translation").GetString());
            return JsonResponse(repaired);
        });
        var result = await new OpenAiCompatibleTranslationService(client).TranslateAsync(
            source, TranslationMode.Paragraph,
            CreateOptions() with { Direction = TranslationDirection.ChineseToEnglish },
            null, CancellationToken.None);
        Assert.Equal(repaired, result.Text);
        Assert.Equal(2, count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Paragraph_RepairsRealPdfExampleOnceAndKeepsUncertainty(bool streaming)
    {
        var count = 0;
        using var client = CreateClient(async (request, _) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal("test-model", body.RootElement.GetProperty("model").GetString());
            Assert.Equal("test-key", request.Headers.Authorization!.Parameter);
            if (++count == 1)
            {
                return streaming ? SseResponse("data: " + JsonSerializer.Serialize(new
                {
                    choices = new[] { new { delta = new { content = ActivationDifferenceExample.Broken } } }
                }) + "\n\ndata: [DONE]\n\n") : JsonResponse(ActivationDifferenceExample.Broken);
            }
            Assert.Equal(2, count);
            Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
            var user = body.RootElement.GetProperty("messages")[1].GetProperty("content");
            Assert.Equal(JsonValueKind.String, user.ValueKind);
            using var repairInput = JsonDocument.Parse(user.GetString()!);
            Assert.Equal(ActivationDifferenceExample.Source, repairInput.RootElement.GetProperty("source").GetString());
            Assert.Equal(ActivationDifferenceExample.Broken, repairInput.RootElement.GetProperty("translation").GetString());
            return JsonResponse(ActivationDifferenceExample.Repaired);
        });
        var result = await new OpenAiCompatibleTranslationService(client).TranslateAsync(
            ActivationDifferenceExample.Source, TranslationMode.Paragraph, CreateOptions(), null, CancellationToken.None);
        Assert.Equal(2, count);
        Assert.Equal(ActivationDifferenceExample.Repaired, result.Text);
        Assert.True(result.MathNeedsReview);
    }

    [Theory]
    [InlineData(@"差异 $\delta_j$。")]
    [InlineData("价格 $5 和 $10。")]
    [InlineData("普通译文。")]
    public async Task Paragraph_ValidOutputDoesNotMakeExtraRequest(string translated)
    {
        var count = 0;
        using var client = CreateClient((_, _) =>
        {
            count++;
            return Task.FromResult(JsonResponse(translated));
        });
        var result = await new OpenAiCompatibleTranslationService(client).TranslateAsync(
            "A paragraph.", TranslationMode.Paragraph, CreateOptions(), null, CancellationToken.None);
        Assert.Equal(1, count);
        Assert.False(result.MathNeedsReview);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("truncated")]
    [InlineData("invalid")]
    [InlineData("repeated")]
    [InlineData("formula-only")]
    [InlineData("http")]
    [InlineData("network")]
    public async Task Paragraph_FailedRepairKeepsFullFirstTranslationWithoutRetrying(string failure)
    {
        var count = 0;
        using var client = CreateClient((_, _) =>
        {
            if (++count == 1) return Task.FromResult(JsonResponse(ActivationDifferenceExample.Broken));
            return failure switch
            {
                "empty" => Task.FromResult(JsonResponse("")),
                "truncated" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"choices":[{"message":{"content":"部分内容"},"finish_reason":"length"}]}""")
                }),
                "invalid" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") }),
                "repeated" => Task.FromResult(JsonResponse(ActivationDifferenceExample.Broken)),
                "formula-only" => Task.FromResult(JsonResponse(@"$\delta_j$")),
                "http" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)),
                _ => throw new HttpRequestException("offline")
            };
        });
        var result = await new OpenAiCompatibleTranslationService(client).TranslateAsync(
            ActivationDifferenceExample.Source, TranslationMode.Paragraph, CreateOptions(), null, CancellationToken.None);
        Assert.Equal(2, count);
        Assert.Equal(ActivationDifferenceExample.Broken, result.Text);
        Assert.True(result.MathNeedsReview);
    }

    [Fact]
    public async Task Paragraph_RepairHonorsCallerCancellation()
    {
        var count = 0;
        using var cancellation = new CancellationTokenSource();
        using var client = CreateClient(async (_, token) =>
        {
            if (++count == 1) return JsonResponse(ActivationDifferenceExample.Broken);
            cancellation.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OpenAiCompatibleTranslationService(client).TranslateAsync(ActivationDifferenceExample.Source,
                TranslationMode.Paragraph, CreateOptions(), null, cancellation.Token));
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task Paragraph_CleanedOutputStillWarnsAboutDamagedSource()
    {
        using var client = CreateClient((_, _) => Task.FromResult(JsonResponse(ActivationDifferenceExample.FromImage)));
        var result = await new OpenAiCompatibleTranslationService(client).TranslateAsync(
            ActivationDifferenceExample.Source, TranslationMode.Paragraph, CreateOptions(), null, CancellationToken.None);
        Assert.True(result.MathNeedsReview);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Latex_TextOnlyCannotCertifyLostSourceStructure(bool hasImage)
    {
        using var client = CreateClient((_, _) => Task.FromResult(JsonResponse(ActivationDifferenceExample.FromImage)));
        var result = await new OpenAiCompatibleTranslationService(client).ConvertToLatexAsync(
            new LatexConversionRequest
            {
                Text = ActivationDifferenceExample.Source,
                Png = hasImage ? new byte[] { 1 } : ReadOnlyMemory<byte>.Empty
            }, CreateOptions(), CancellationToken.None);
        Assert.Equal(!hasImage, MathOutputQuality.HasReviewMarker(result));
    }

    [Theory]
    [InlineData("stop", true)]
    [InlineData("length", false)]
    [InlineData("content_filter", false)]
    public async Task Paragraph_FinishReasonDistinguishesCompleteAndTruncated(
        string reason, bool complete)
    {
        var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"保留此译文\"}}]}\n\n" +
            $"data: {{\"choices\":[{{\"delta\":{{}},\"finish_reason\":\"{reason}\"}}]}}\n\n";
        using var client = CreateClient((_, _) => Task.FromResult(SseResponse(sse)));
        var service = new OpenAiCompatibleTranslationService(client);
        var request = service.TranslateAsync("A paper.", TranslationMode.Paragraph,
            CreateOptions(), null, CancellationToken.None);
        if (complete)
        {
            Assert.Equal("保留此译文", (await request).Text);
        }
        else
        {
            var exception = await Assert.ThrowsAsync<TranslationException>(() => request);
            Assert.Equal(TranslationFailureKind.StreamInterrupted, exception.Kind);
            Assert.Equal("保留此译文", exception.PartialText);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("data: broken\n\n")]
    [InlineData("data: {\"error\":{}}\n\n")]
    public async Task Paragraph_PreservesPartialTextOnInterruptedOrMalformedStream(string suffix)
    {
        var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"已生成内容\"}}]}\n\n" + suffix;
        using var client = CreateClient((_, _) => Task.FromResult(SseResponse(sse)));
        var service = new OpenAiCompatibleTranslationService(client);
        var exception = await Assert.ThrowsAsync<TranslationException>(() =>
            service.TranslateAsync("A paper.", TranslationMode.Paragraph,
                CreateOptions(), null, CancellationToken.None));
        Assert.Equal("已生成内容", exception.PartialText);
    }

    [Fact]
    public async Task Paragraph_AcceptsJsonWhenProviderIgnoresStreaming()
    {
        var count = 0;
        using var client = CreateClient((_, _) =>
        {
            count++;
            return Task.FromResult(JsonResponse("完整译文"));
        });
        var result = await new OpenAiCompatibleTranslationService(client).TranslateAsync(
            "A paper.", TranslationMode.Paragraph, CreateOptions(), null, CancellationToken.None);
        Assert.Equal("完整译文", result.Text);
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Paragraph_TimesOutStalledBodyAndKeepsPartialText(bool idleTimeout)
    {
        using var client = CreateClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledStream(
                "data: {\"choices\":[{\"delta\":{\"content\":\"已有译文\"}}]}\n\n"))
        }));
        var options = CreateOptions() with
        {
            RequestTimeout = idleTimeout ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(150),
            StreamIdleTimeout = idleTimeout ? TimeSpan.FromMilliseconds(150) : TimeSpan.FromSeconds(5)
        };
        var exception = await Assert.ThrowsAsync<TranslationException>(() =>
            new OpenAiCompatibleTranslationService(client).TranslateAsync("A paper.",
                TranslationMode.Paragraph, options, null, CancellationToken.None));
        Assert.Equal(TranslationFailureKind.Timeout, exception.Kind);
        Assert.Equal("已有译文", exception.PartialText);
    }

    [Fact]
    public async Task Latex_TimesOutBodyAfterHeadersArrive()
    {
        using var client = CreateClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledStream(""))
        }));
        var exception = await Assert.ThrowsAsync<TranslationException>(() =>
            new OpenAiCompatibleTranslationService(client).ConvertToLatexAsync(
                new LatexConversionRequest { Text = "x_i" },
                CreateOptions() with { RequestTimeout = TimeSpan.FromMilliseconds(150) },
                CancellationToken.None));
        Assert.Equal(TranslationFailureKind.Timeout, exception.Kind);
    }

    [Fact]
    public async Task Paragraph_StalledBodyHonorsUserCancellation()
    {
        using var client = CreateClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledStream(""))
        }));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OpenAiCompatibleTranslationService(client).TranslateAsync("A paper.",
                TranslationMode.Paragraph, CreateOptions(), null, cancellation.Token));
    }

    private sealed class StalledStream(string prefix) : MemoryStream(Encoding.UTF8.GetBytes(prefix))
    {
        public override async Task CopyToAsync(Stream destination, int bufferSize,
            CancellationToken cancellationToken)
        {
            var buffer = new byte[bufferSize];
            while (true)
            {
                var count = await ReadAsync(buffer.AsMemory(), cancellationToken);
                if (count == 0) return;
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (Position < Length)
            {
                return await base.ReadAsync(buffer, cancellationToken);
            }
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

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

    [Fact]
    public async Task MarkedFormula_IsRestoredLocallyForUserTranslation()
    {
        var calls = 0;
        using var client = CreateClient(async (req, ct) =>
        {
            using var json = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            var messages = json.RootElement.GetProperty("messages");
            Assert.Equal("Estimate [[QY0]] for all samples.", messages[1].GetProperty("content").GetString());
            Assert.DoesNotContain("privateVariable", messages[0].GetProperty("content").GetString());
            calls++;
            return JsonResponse("对所有样本估计 [[QY0]]。");
        });
        var service = new OpenAiCompatibleTranslationService(client);
        var options = CreateOptions() with { ProtectInlineContent = true };
        var result = await service.TranslateAsync(@"Estimate $\privateVariable_i$ for all samples.",
            TranslationMode.Paragraph, options, null, default);
        Assert.Equal(@"对所有样本估计 $\privateVariable_i$。", result.Text);
        var pure = await service.TranslateAsync("$x_i$", TranslationMode.Paragraph, options, null, default);
        Assert.Equal("$x_i$", pure.Text);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task MarkedFormula_DamagedReplyIsNeverShownAsFinalText()
    {
        using var client = CreateClient((_, _) => Task.FromResult(JsonResponse("只有一个 [[QY0]]")));
        var service = new OpenAiCompatibleTranslationService(client);
        var error = await Assert.ThrowsAsync<TranslationException>(() =>
            service.TranslateAsync("Compare $a$ and $b$.", TranslationMode.Paragraph,
                CreateOptions() with { ProtectInlineContent = true }, null, default));
        Assert.Equal(TranslationFailureKind.InvalidResponse, error.Kind);
        Assert.Null(error.PartialText);
    }

    [Fact]
    public async Task MismatchedHeadword_IsRetried()
    {
        var calls = 0;
        using var client = CreateClient((_, _) =>
        {
            var word = calls++ == 0 ? "affect" : "effect";
            return Task.FromResult(JsonResponse(JsonSerializer.Serialize(new
            {
                word, phonetic = "/ɪˈfekt/", senses = new[] { new { partOfSpeech = "名词", meanings = new[] { "效应" } } }
            })));
        });
        var result = await new OpenAiCompatibleTranslationService(client)
            .TranslateAsync("effect", TranslationMode.Word, CreateOptions(), null, default);
        Assert.Equal(2, calls);
        Assert.Equal("effect", result.Word!.Word);
    }

    [Fact]
    public async Task ProfessionalReview_OnlySubmitsSelectedMaterialAndUsesChosenReviewer()
    {
        var calls = 0;
        using var client = CreateClient(async (req, token) =>
        {
            calls++;
            using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(token));
            Assert.Equal("review-model", body.RootElement.GetProperty("model").GetString());
            var messages = body.RootElement.GetProperty("messages");
            var prompt = messages[0].GetProperty("content").GetString();
            Assert.Contains("召回率", prompt);
            Assert.DoesNotContain("OtherTerm", prompt);
            using var material = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            Assert.Equal(2, material.RootElement.EnumerateObject().Count());
            Assert.Equal("Recall did not improve.", material.RootElement.GetProperty("source").GetString());
            return JsonResponse("召回率没有提高。");
        });
        var service = new TranslationRevisionService(new OpenAiCompatibleTranslationService(client));
        var result = await service.ReviewAsync("Recall did not improve.", "召回率提高了。",
            CreateOptions() with { Model = "review-model" }, [new("Recall", "召回率"), new("OtherTerm", "其他短语")], default);
        Assert.True(result.CanApply);
        Assert.Equal(1, calls);
    }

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
