using System.Text;
using System.Text.Json;

namespace LightTranslate.Infrastructure.Translation;

public sealed record SseContentResult(
    string Content,
    bool Completed,
    string? Model,
    string? FinishReason = null);

public static class SseContentReader
{
    public static async Task<SseContentResult> ReadAsync(
        Stream stream,
        IProgress<string>? progress,
        CancellationToken cancellationToken,
        TimeSpan? idleTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);
        var content = new StringBuilder();
        var dataLines = new List<string>();
        var completed = false;
        string? model = null;
        string? finishReason = null;
        using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            readCancellation.CancelAfter(idleTimeout ?? TimeSpan.FromSeconds(30));
            string? line;
            try
            {
                line = await reader.ReadLineAsync(readCancellation.Token);
            }
            catch (OperationCanceledException exception)
                when (!cancellationToken.IsCancellationRequested)
            {
                throw new LightTranslate.Core.Translation.TranslationException(
                    LightTranslate.Core.Translation.TranslationFailureKind.Timeout,
                    "服务长时间没有响应，请重试。",
                    exception,
                    content.ToString());
            }
            if (line is null)
            {
                ProcessEvent(
                    dataLines,
                    content,
                    progress,
                    ref completed,
                    ref model,
                    ref finishReason);
                break;
            }

            if (line.Length == 0)
            {
                ProcessEvent(
                    dataLines,
                    content,
                    progress,
                    ref completed,
                    ref model,
                    ref finishReason);
                dataLines.Clear();
                if (completed)
                {
                    break;
                }

                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                dataLines.Add(line[5..].TrimStart());
            }
        }

        return new SseContentResult(content.ToString(), completed, model, finishReason);
    }

    private static void ProcessEvent(
        IReadOnlyList<string> dataLines,
        StringBuilder content,
        IProgress<string>? progress,
        ref bool completed,
        ref string? model,
        ref string? finishReason)
    {
        if (dataLines.Count == 0)
        {
            return;
        }

        var payload = string.Join("\n", dataLines);
        if (string.Equals(payload.Trim(), "[DONE]", StringComparison.Ordinal))
        {
            completed = true;
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("SSE 数据不是有效对象。");
            }
            if (root.TryGetProperty("error", out _))
            {
                throw new InvalidDataException("服务在流式响应中返回错误。");
            }
            if (model is null &&
                root.TryGetProperty("model", out var modelElement) &&
                modelElement.ValueKind == JsonValueKind.String)
            {
                model = modelElement.GetString();
            }

            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return;
            }

            var choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("SSE 选项不是有效对象。");
            }
            if (choice.TryGetProperty("finish_reason", out var reason) &&
                reason.ValueKind == JsonValueKind.String)
            {
                finishReason = reason.GetString();
                completed = !string.IsNullOrEmpty(finishReason);
            }
            if (!choice.TryGetProperty("delta", out var delta) ||
                delta.ValueKind != JsonValueKind.Object ||
                !delta.TryGetProperty("content", out var contentElement) ||
                contentElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var part = contentElement.GetString();
            if (string.IsNullOrEmpty(part))
            {
                return;
            }

            content.Append(part);
            progress?.Report(content.ToString());
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("SSE 数据不是有效 JSON。", exception);
        }
    }
}
