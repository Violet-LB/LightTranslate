using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;

namespace LightTranslate.Infrastructure.Translation;

public sealed class OpenAiCompatibleTranslationService : ITranslationService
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
        ValidateOptions(options);

        try
        {
            // 穷尽 switch：新增翻译模式时这里会显式抛错，而不是静默走段落分支。
            return mode switch
            {
                TranslationMode.Word => await TranslateWordAsync(
                    text,
                    options,
                    cancellationToken),
                TranslationMode.Paragraph => await TranslateParagraphAsync(
                    text,
                    options,
                    progress,
                    cancellationToken),
                _ => throw new ArgumentOutOfRangeException(
                    nameof(mode),
                    mode,
                    "不支持的翻译模式。")
            };
        }
        catch (TranslationException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failure(
                TranslationFailureKind.Timeout,
                "翻译超时，请重试。");
        }
        catch (HttpRequestException exception)
        {
            throw MapHttpRequestException(exception);
        }
        catch (IOException exception)
        {
            throw Failure(
                TranslationFailureKind.StreamInterrupted,
                "翻译连接中断，请重试。",
                exception);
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

    public async Task<string> ConvertToLatexAsync(
        LatexConversionRequest request,
        TranslationServiceOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateOptions(options);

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
                cancellationToken);
            await EnsureSuccessAsync(
                response,
                cancellationToken,
                request.HasImage
                    ? "视觉模型拒绝了请求，请检查当前模型是否支持图片输入。"
                    : null);
            var payload = await response.Content.ReadAsStringAsync(
                cancellationToken);
            var completion = ParseCompletion(payload);
            var latex = LatexResponsePolicy.Normalize(
                completion.Content);
            if (!LatexResponsePolicy.IsUsable(latex))
            {
                throw Failure(
                    TranslationFailureKind.EmptyResponse,
                    "服务返回空内容。");
            }

            return latex;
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

        try
        {
            using var response = await SendAsync(
                "Return only OK.",
                TranslationMode.Paragraph,
                options,
                stream: false,
                requestJsonMode: false,
                maxTokens: 8,
                cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var payload = await response.Content.ReadAsStringAsync(
                cancellationToken);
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
        await using var stream = await response.Content.ReadAsStreamAsync(
            cancellationToken);
        var result = await SseContentReader.ReadAsync(
            stream,
            progress,
            cancellationToken);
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

        return TranslationResult.Paragraph(result.Content.Trim());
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
                    out var definition))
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
        if (!choice.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.String)
        {
            return new CompletionContent(null, model);
        }

        return new CompletionContent(content.GetString(), model);
    }

    private static void ValidateOptions(TranslationServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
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
        Exception? innerException = null) =>
        new(kind, message, innerException);

    private sealed record CompletionContent(string? Content, string? Model);
}
