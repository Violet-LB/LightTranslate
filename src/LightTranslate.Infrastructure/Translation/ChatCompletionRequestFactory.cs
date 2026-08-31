using System.Text.Json;
using LightTranslate.Core.Text;

namespace LightTranslate.Infrastructure.Translation;

public static class ChatCompletionRequestFactory
{
    public static string CreateJson(
        string text,
        TranslationMode mode,
        TranslationServiceOptions options,
        bool stream,
        bool requestJsonMode = true,
        int? maxTokens = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(options);

        var request = new Dictionary<string, object?>
        {
            ["model"] = options.Model,
            ["messages"] = new object[]
            {
                new
                {
                    role = "system",
                    content = mode == TranslationMode.Word
                        ? TranslationPrompts.WordSystemPrompt
                        : TranslationPrompts.ParagraphSystemPrompt
                },
                new { role = "user", content = text }
            },
            ["stream"] = stream,
            ["temperature"] = options.Temperature
        };

        if (mode == TranslationMode.Word && requestJsonMode)
        {
            request["response_format"] = new { type = "json_object" };
        }

        if (options.ThinkingMode != ThinkingMode.ProviderDefault)
        {
            request["thinking"] = new
            {
                type = options.ThinkingMode == ThinkingMode.Enabled
                    ? "enabled"
                    : "disabled"
            };
        }

        if (options.ReasoningEffort !=
            ReasoningEffortLevel.ProviderDefault)
        {
            request["reasoning_effort"] =
                options.ReasoningEffort switch
                {
                    ReasoningEffortLevel.None => "none",
                    ReasoningEffortLevel.Minimal => "minimal",
                    ReasoningEffortLevel.Low => "low",
                    ReasoningEffortLevel.Medium => "medium",
                    ReasoningEffortLevel.High => "high",
                    ReasoningEffortLevel.XHigh => "xhigh",
                    ReasoningEffortLevel.Max => "max",
                    _ => throw new ArgumentOutOfRangeException(
                        nameof(options),
                        options.ReasoningEffort,
                        "Unsupported reasoning effort.")
                };
        }

        if (maxTokens is not null)
        {
            request["max_tokens"] = maxTokens.Value;
        }

        return JsonSerializer.Serialize(request);
    }
}
