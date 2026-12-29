using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using LightTranslate.Core.Text;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Translation;

namespace LightTranslate.Infrastructure.Translation;

public sealed partial class OpenAiCompatibleTranslationService : ITranslationService, IFigureCompletion
{
    private readonly HttpClient _httpClient;

    public OpenAiCompatibleTranslationService(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(
            nameof(httpClient));
    }

    public async Task<TranslationResult> TranslateAsync(
        string text,
        TranslationMode mode,
        TranslationServiceOptions options,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (options.ProtectInlineContent && options.SystemPromptOverride is null &&
            mode == TranslationMode.Paragraph && text.IndexOfAny(['$', '\\', '`']) >= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var safe = ProtectedDocumentText.Prepare(text);
            if (safe.IsProtected)
            {
                if (safe.Value.Trim() == "[[QY0]]") return TranslationResult.Paragraph(text.Trim());
                var prompt = ChatCompletionRequestFactory.SelectSystemPrompt(mode, options, safe.Value);
                TranslationResult proposal;
                try
                {
                    proposal = await TranslateAsync(safe.Value, mode, options with
                    {
                        ProtectInlineContent = false,
                        SkipMathRepair = true,
                        SystemPromptOverride = prompt + ProtectedDocumentText.Instruction
                    }, null, cancellationToken);
                }
                catch (TranslationException ex) when (!string.IsNullOrEmpty(ex.PartialText))
                {
                    // 半截响应无法确定公式位置，不能让占位符流入笔记和剪贴板。
                    throw new TranslationException(ex.Kind, ex.UserMessage, ex);
                }
                if (!safe.TryRestore(proposal.Text, out var restored))
                    throw new TranslationException(TranslationFailureKind.InvalidResponse,
                        "模型未完整保留公式或代码，原文未改动。请重试或缩小选区。");
                return TranslationResult.Paragraph(restored);
            }
        }
        ValidateOptions(options);
        // 中译英始终返回可阅读的译文，单个词也不进入英汉词典分支。
        if (options.Direction == TranslationDirection.ChineseToEnglish &&
            mode == TranslationMode.Word)
        {
            mode = TranslationMode.Paragraph;
        }
        using var timeout = CreateRequestCancellation(options, cancellationToken);
        var partialText = string.Empty;
        var capturedProgress = new CallbackProgress(value =>
        {
            partialText = value;
            progress?.Report(value);
        });

        try
        {
            // 穷尽 switch：新增翻译模式时这里会显式抛错，而不是静默走段落分支。
            return mode switch
            {
                TranslationMode.Word => await TranslateWordAsync(
                    text,
                    options,
                    timeout.Token),
                TranslationMode.Paragraph => await TranslateParagraphAsync(
                    text,
                    options,
                    capturedProgress,
                    timeout.Token),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(mode),
                    mode,
                    "不支持的翻译模式。")
            };
        }
        catch (TranslationException exception)
        {
            if (string.IsNullOrEmpty(partialText) ||
                !string.IsNullOrEmpty(exception.PartialText))
            {
                throw;
            }
            throw new TranslationException(
                exception.Kind, exception.UserMessage, exception, partialText);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure(
                TranslationFailureKind.Timeout,
                "翻译超时，请重试。",
                partialText: partialText);
        }
        catch (HttpRequestException exception)
        {
            var failure = MapHttpRequestException(exception);
            throw new TranslationException(
                failure.Kind, failure.UserMessage, exception, partialText);
        }
        catch (IOException exception)
        {
            throw Failure(
                TranslationFailureKind.StreamInterrupted,
                "翻译连接中断，请重试。",
                exception,
                partialText);
        }
        catch (InvalidDataException exception)
        {
            // InvalidDataException derives from SystemException and therefore
            // does not match the IOException clause above, so a malformed SSE
            // chunk used to escape this mapping entirely, losing the
            // InvalidResponse kind and showing the generic failure text.
            throw Failure(
                TranslationFailureKind.InvalidResponse,
                "服务返回了无法识别的内容，请重试。",
                exception,
                partialText);
        }
        catch (JsonException exception)
        {
            throw Failure(
                TranslationFailureKind.InvalidResponse,
                "服务返回了无法识别的内容，请重试。",
                exception,
                partialText);
        }
    }

    public async Task<string> ConvertToLatexAsync(
        LatexConversionRequest request,
        TranslationServiceOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateOptions(options);
        using var timeout = CreateRequestCancellation(options, cancellationToken);

        try
        {
            var body = ChatCompletionRequestFactory.CreateLatexJson(
                request,
                options,
                stream: false);
            using var response = await SendBodyAsync(
                body,
                options,
                stream: false,
                timeout.Token);
            await EnsureSuccessAsync(
                response,
                timeout.Token,
                request.HasImage
                    ? "视觉模型拒绝了请求，请检查当前模型是否支持图片输入。"
                    : null);
            var payload = await response.Content.ReadAsStringAsync(
                timeout.Token);
            var completion = ParseCompletion(payload);
            var latex = LatexResponsePolicy.Normalize(
                completion.Content);
            if (!LatexResponsePolicy.IsUsable(latex))
            {
                throw Failure(
                    TranslationFailureKind.EmptyResponse,
                    "服务返回空内容。");
            }

            return !request.HasImage && MathOutputQuality.SourceNeedsReview(request.Text) &&
                !MathOutputQuality.HasReviewMarker(latex)
                ? latex + "\n\n[需核对：仅有复制文字，原图上下标或修饰符可能缺失]"
                : latex;
        }
        catch (TranslationException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure(
                TranslationFailureKind.Timeout,
                "转换超时，请重试。");
        }
        catch (HttpRequestException exception)
        {
            throw MapHttpRequestException(exception);
        }
        catch (IOException exception)
        {
            throw Failure(
                TranslationFailureKind.StreamInterrupted,
                "转换连接中断，请重试。",
                exception);
        }
        catch (JsonException exception)
        {
            throw Failure(
                TranslationFailureKind.InvalidResponse,
                "服务返回了无法识别的内容，请重试。",
                exception);
        }
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        TranslationServiceOptions options,
        CancellationToken cancellationToken)
    {
        ValidateOptions(options);
        using var timeout = CreateRequestCancellation(options, cancellationToken);

        try
        {
            using var response = await SendAsync(
                "Return only OK.",
                TranslationMode.Paragraph,
                options,
                stream: false,
                requestJsonMode: false,
                maxTokens: 8,
                timeout.Token);
            await EnsureSuccessAsync(response, timeout.Token);
            var payload = await response.Content.ReadAsStringAsync(
                timeout.Token);
            var completion = ParseCompletion(payload);
            if (string.IsNullOrWhiteSpace(completion.Content))
            {
                throw Failure(
                    TranslationFailureKind.EmptyResponse,
                    "服务返回空内容。");
            }

            return new ConnectionTestResult(
                string.IsNullOrWhiteSpace(completion.Model)
                    ? options.Model
                    : completion.Model);
        }
        catch (TranslationException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure(
                TranslationFailureKind.Timeout,
                "连接测试超时，请重试。");
        }
        catch (HttpRequestException exception)
        {
            throw MapHttpRequestException(exception);
        }
        catch (JsonException exception)
        {
            throw Failure(
                TranslationFailureKind.InvalidResponse,
                "服务返回了无法识别的内容。",
                exception);
        }
    }

    private async Task<TranslationResult> TranslateParagraphAsync(
        string text,
        TranslationServiceOptions options,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            text,
            TranslationMode.Paragraph,
            options,
            stream: true,
            requestJsonMode: false,
            maxTokens: null,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        // 一些兼容服务忽略 stream，直接返回完整 JSON；无需再发一次付费请求。
        if (string.Equals(response.Content.Headers.ContentType?.MediaType,
                "application/json", StringComparison.OrdinalIgnoreCase))
        {
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            var completion = ParseCompletion(payload);
            if (string.IsNullOrWhiteSpace(completion.Content))
            {
                throw Failure(TranslationFailureKind.EmptyResponse, "服务返回空内容。");
            }
            return await FinalizeParagraphAsync(text, completion.Content.Trim(),
                options, progress, cancellationToken);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(
            cancellationToken);
        var result = await SseContentReader.ReadAsync(
            stream,
            progress,
            cancellationToken,
            options.StreamIdleTimeout);
        if (result.FinishReason is not (null or "stop"))
        {
            throw Failure(TranslationFailureKind.StreamInterrupted,
                "服务未完整生成译文，请缩小选区后重试。");
        }
        if (!result.Completed)
        {
            throw Failure(
                TranslationFailureKind.StreamInterrupted,
                "翻译连接中断，请重试。");
        }

        if (string.IsNullOrWhiteSpace(result.Content))
        {
            throw Failure(
                TranslationFailureKind.EmptyResponse,
                "服务返回空内容。");
        }

        return await FinalizeParagraphAsync(text, result.Content.Trim(),
            options, progress, cancellationToken);
    }

    private async Task<TranslationResult> FinalizeParagraphAsync(
        string source,
        string translation,
        TranslationServiceOptions options,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (options.SkipMathRepair) return TranslationResult.Paragraph(translation);
        var sourceDamaged = MathOutputQuality.SourceNeedsReview(source);
        if (!MathOutputQuality.NeedsRepair(source, translation))
        {
            return TranslationResult.Paragraph(translation,
                sourceDamaged || MathOutputQuality.HasReviewMarker(translation));
        }

        // 仅在格式检查失败时追加一次文字请求，使用本次翻译相同的模型、凭据和截止时间。
        // 不发送截图，不递归重试；失败也不能丢掉已经完成的译文。
        progress?.Report(translation);
        try
        {
            using var repairTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            repairTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await SendBodyAsync(
                ChatCompletionRequestFactory.CreateMathRepairJson(source, translation, options),
                options, stream: false, repairTimeout.Token);
            await EnsureSuccessAsync(response, repairTimeout.Token);
            var payload = await response.Content.ReadAsStringAsync(repairTimeout.Token);
            var repaired = LatexResponsePolicy.Normalize(ParseCompletion(payload).Content);
            if (!MathOutputQuality.NeedsRepair(source, repaired) &&
                MathOutputQuality.PreservesProse(translation, repaired))
            {
                return TranslationResult.Paragraph(repaired,
                    sourceDamaged || MathOutputQuality.HasBrokenLayout(translation) ||
                    MathOutputQuality.HasReviewMarker(repaired));
            }
        }
        catch (Exception exception) when (exception is TranslationException or
            HttpRequestException or IOException or JsonException)
        {
            // 保留第一次结果，在卡片上显示公式待核对；不把排版失败伪装成成功。
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 排版限时，不拖住已经完成的翻译。
        }
        return TranslationResult.Paragraph(translation, mathNeedsReview: true);
    }

    private async Task<TranslationResult> TranslateWordAsync(
        string text,
        TranslationServiceOptions options,
        CancellationToken cancellationToken)
    {
        TranslationException? lastFailure = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await SendAsync(
                text,
                TranslationMode.Word,
                options,
                stream: false,
                requestJsonMode: attempt == 0,
                maxTokens: null,
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.BadRequest &&
                attempt == 0)
            {
                continue;
            }

            await EnsureSuccessAsync(response, cancellationToken);
            var payload = await response.Content.ReadAsStringAsync(
                cancellationToken);
            var completion = ParseCompletion(payload);
            if (WordResponseParser.TryParse(
                    completion.Content,
                    out var definition) &&
                definition!.Word.Replace('’', '\'').Equals(text.Trim().Replace('’', '\''),
                    StringComparison.OrdinalIgnoreCase))
            {
                return TranslationResult.Dictionary(definition!);
            }

            lastFailure = string.IsNullOrWhiteSpace(completion.Content)
                ? Failure(
                    TranslationFailureKind.EmptyResponse,
                    "服务返回空内容。")
                : Failure(
                    TranslationFailureKind.InvalidResponse,
                    "服务未返回有效的单词释义，请重试。");
        }

        throw lastFailure ?? Failure(
            TranslationFailureKind.InvalidResponse,
            "服务未返回有效的单词释义，请重试。");
    }

    private async Task<HttpResponseMessage> SendAsync(
        string text,
        TranslationMode mode,
        TranslationServiceOptions options,
        bool stream,
        bool requestJsonMode,
        int? maxTokens,
        CancellationToken cancellationToken)
    {
        var body = ChatCompletionRequestFactory.CreateJson(
            text,
            mode,
            options,
            stream,
            requestJsonMode,
            maxTokens);
        return await SendBodyAsync(
            body,
            options,
            stream,
            cancellationToken);
    }

    private async Task<HttpResponseMessage> SendBodyAsync(
        string body,
        TranslationServiceOptions options,
        bool stream,
        CancellationToken cancellationToken)
    {
        var endpoint = ApiEndpointBuilder.Build(options.BaseUrl);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            options.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(
            stream ? "text/event-stream" : "application/json"));
        request.Content = new StringContent(
            body,
            Encoding.UTF8,
            "application/json");
        return await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        string? rejectionMessage = null)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var billingFailure =
            body.Contains("insufficient", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("billing", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("余额", StringComparison.Ordinal);

        if (billingFailure)
        {
            throw Failure(
                TranslationFailureKind.Billing,
                "余额不足或计费失败，请检查服务账户。");
        }

        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                Failure(
                    TranslationFailureKind.Unauthorized,
                    "API Key 无效或无权限。"),
            HttpStatusCode.TooManyRequests =>
                Failure(
                    TranslationFailureKind.RateLimited,
                    "请求过于频繁，请稍后重试。"),
            >= HttpStatusCode.InternalServerError =>
                Failure(
                    TranslationFailureKind.ServiceUnavailable,
                    "翻译服务暂时不可用，请稍后重试。"),
            _ => Failure(
                TranslationFailureKind.InvalidResponse,
                rejectionMessage ?? "翻译服务拒绝了请求，请检查设置。")
        };
    }

    private static CompletionContent ParseCompletion(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("服务响应不是有效对象。");
        }
        var model = root.TryGetProperty("model", out var modelElement) &&
                    modelElement.ValueKind == JsonValueKind.String
            ? modelElement.GetString()
            : null;
        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return new CompletionContent(null, model);
        }

        var choice = choices[0];
        if (choice.ValueKind != JsonValueKind.Object ||
            !choice.TryGetProperty("message", out var message) ||
            message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.String)
        {
            return new CompletionContent(null, model);
        }

        var finishReason = choice.TryGetProperty("finish_reason", out var reason) &&
            reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
        if (finishReason is not (null or "stop"))
        {
            throw Failure(TranslationFailureKind.StreamInterrupted,
                "服务未完整生成内容，请缩小选区后重试。",
                partialText: content.GetString());
        }
        return new CompletionContent(content.GetString(), model);
    }

    private static void ValidateOptions(TranslationServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.RequestTimeout <= TimeSpan.Zero ||
            options.StreamIdleTimeout <= TimeSpan.Zero ||
            options.RequestTimeout.TotalMilliseconds > uint.MaxValue - 1 ||
            options.StreamIdleTimeout.TotalMilliseconds > uint.MaxValue - 1)
        {
            throw Failure(TranslationFailureKind.InvalidConfiguration,
                "请求超时时间必须为有效的正数。");
        }
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw Failure(
                TranslationFailureKind.NotConfigured,
                "尚未配置 API Key。");
        }

        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw Failure(
                TranslationFailureKind.InvalidConfiguration,
                "模型名称不能为空。");
        }

        try
        {
            _ = ApiEndpointBuilder.Build(options.BaseUrl);
        }
        catch (ArgumentException exception)
        {
            throw Failure(
                TranslationFailureKind.InvalidConfiguration,
                exception.Message,
                exception);
        }
    }

    private static TranslationException MapHttpRequestException(
        HttpRequestException exception)
    {
        if (exception.InnerException is AuthenticationException)
        {
            return Failure(
                TranslationFailureKind.TlsFailure,
                "安全连接失败，请检查系统时间和服务地址。",
                exception);
        }

        if (exception.InnerException is SocketException)
        {
            return Failure(
                TranslationFailureKind.NetworkUnavailable,
                "网络不可用，请检查网络连接。",
                exception);
        }

        return Failure(
            TranslationFailureKind.NetworkUnavailable,
            "无法连接翻译服务，请检查网络和服务地址。",
            exception);
    }

    private static TranslationException Failure(
        TranslationFailureKind kind,
        string message,
        Exception? innerException = null,
        string? partialText = null) =>
        new(kind, message, innerException, partialText);

    private static CancellationTokenSource CreateRequestCancellation(
        TranslationServiceOptions options,
        CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(options.RequestTimeout);
        return source;
    }

    private sealed class CallbackProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed record CompletionContent(string? Content, string? Model);
}
