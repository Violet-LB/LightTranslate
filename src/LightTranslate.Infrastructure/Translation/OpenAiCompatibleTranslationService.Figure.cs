using System.IO;
using System.Text.Json;
using LightTranslate.Core.Translation;

namespace LightTranslate.Infrastructure.Translation;

public interface IFigureCompletion
{
    Task<string> ExplainFigureAsync(string text, byte[] png, TranslationServiceOptions options, CancellationToken token);
}

public sealed partial class OpenAiCompatibleTranslationService
{
    // 图片不放入通用翻译配置，避免之后的划词、批量翻译或重试意外复用。
    public async Task<string> ExplainFigureAsync(string text, byte[] png, TranslationServiceOptions options,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateOptions(options);
        if (png.Length is < 8 or > 12 * 1024 * 1024 || png[0] != 0x89 || !png.AsSpan(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8))
            throw new InvalidDataException("图片格式不支持或超过 12 MB，请缩小选区或使用原文讲解。");
        using var timeout = CreateRequestCancellation(options, token);
        try
        {
            var payload = ChatCompletionRequestFactory.CreateFigureJson(text, png, options);
            using var reply = await SendBodyAsync(payload, options, false, timeout.Token);
            await EnsureSuccessAsync(reply, timeout.Token, "服务未接受图片。可取消附图，或在设置中选择支持图片的模型。");
            var result = ParseCompletion(await reply.Content.ReadAsStringAsync(timeout.Token));
            if (string.IsNullOrWhiteSpace(result.Content))
                throw Failure(TranslationFailureKind.EmptyResponse, "读图服务没有返回讲解。");
            return result.Content;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw Failure(TranslationFailureKind.Timeout, "读图服务响应超时，请重试。");
        }
        catch (HttpRequestException error) { throw MapHttpRequestException(error); }
        catch (JsonException error)
        {
            throw Failure(TranslationFailureKind.InvalidResponse, "读图回复格式无法识别。", error);
        }
    }
}
