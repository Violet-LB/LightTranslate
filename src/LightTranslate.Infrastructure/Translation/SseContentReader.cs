using System.Text;
using System.Text.Json;

namespace LightTranslate.Infrastructure.Translation;

public sealed record SseContentResult(
    string Content,
    bool Completed,
    string? Model);

public static class SseContentReader
{
    public static async Task<SseContentResult> ReadAsync(
        Stream stream,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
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

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                ProcessEvent(
                    dataLines,
                    content,
                    progress,
                    ref completed,
                    ref model);
                break;
            }

            if (line.Length == 0)
            {
                ProcessEvent(
                    dataLines,
                    content,
                    progress,
                    ref completed,
                    ref model);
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

        return new SseContentResult(content.ToString(), completed, model);
    }

    private static void ProcessEvent(
        IReadOnlyList<string> dataLines,
        StringBuilder content,
        IProgress<string>? progress,
        ref bool completed,
        ref string? model)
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
            if (!choice.TryGetProperty("delta", out var delta) ||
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
