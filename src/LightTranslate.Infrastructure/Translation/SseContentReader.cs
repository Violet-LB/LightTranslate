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

        // 保活注释、空事件和 usage 统计不代表模型仍在生成。按有效输出间隔计算空闲时间。
        var interval = idleTimeout ?? TimeSpan.FromSeconds(30);
        readCancellation.CancelAfter(interval);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? line;
            try
            {
                readCancellation.Token.ThrowIfCancellationRequested();
                line = await reader.ReadLineAsync(readCancellation.Token).ConfigureAwait(false);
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
                var advanced = ProcessEvent(
                    dataLines,
                    content,
                    progress,
                    ref completed,
                    ref model,
                    ref finishReason);
                dataLines.Clear();
                if (advanced && !completed) readCancellation.CancelAfter(interval);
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

    private static bool ProcessEvent(
        IReadOnlyList<string> dataLines,
        StringBuilder content,
        IProgress<string>? progress,
        ref bool completed,
        ref string? model,
        ref string? finishReason)
    {
        if (dataLines.Count == 0)
        {
            return false;
        }

        var payload = string.Join("\n", dataLines);
        if (string.Equals(payload.Trim(), "[DONE]", StringComparison.Ordinal))
        {
            completed = true;
            return false;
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
                return false;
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
            if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                return false;

            // 推理片段仅用于判断服务是否仍有进展，绝不合入译文、进度或日志。
            bool HasText(string name) => delta.TryGetProperty(name, out var field) &&
                field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString());
            if (delta.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String &&
                text.GetString() is { Length: > 0 } part)
            {
                content.Append(part);
                progress?.Report(content.ToString());
                if (!string.IsNullOrWhiteSpace(part)) return true;
            }
            return HasText("reasoning_content") || HasText("reasoning");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("SSE 数据不是有效 JSON。", exception);
        }
    }
}
