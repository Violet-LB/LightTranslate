using System.Text.Json;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;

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
                    content = SelectSystemPrompt(mode)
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

        ApplyOptionalParameters(request, options);

        if (maxTokens is not null)
        {
            request["max_tokens"] = maxTokens.Value;
        }

        return JsonSerializer.Serialize(request);
    }

    // LaTeX 转写不复用 CreateJson：它的原文可能为空（只发截图的公式卡片），
    // 而 CreateJson 的 ThrowIfNullOrWhiteSpace 会直接抛。
    public static string CreateLatexJson(
        LatexConversionRequest latexRequest,
        TranslationServiceOptions options,
        bool stream)
    {
        ArgumentNullException.ThrowIfNull(latexRequest);
        ArgumentNullException.ThrowIfNull(options);
        if (latexRequest.IsEmpty)
        {
            throw new ArgumentException(
                "LaTeX 请求必须包含文字或截图。",
                nameof(latexRequest));
        }

        var request = new Dictionary<string, object?>
        {
            ["model"] = options.Model,
            ["messages"] = new object[]
            {
                new
                {
                    role = "system",
                    content = TranslationPrompts.LatexSystemPrompt
                },
                new
                {
                    role = "user",
                    content = BuildLatexUserContent(latexRequest)
                }
            },
            ["stream"] = stream,
            ["temperature"] = options.Temperature
        };

        // 不加 response_format：要的是 Markdown 正文，不是 JSON。
        ApplyOptionalParameters(request, options);
        return JsonSerializer.Serialize(request);
    }

    // 枚举上的三元会在新增枚举值时静默走错分支，这里保持穷尽并显式抛错。
    private static string SelectSystemPrompt(TranslationMode mode) =>
        mode switch
        {
            TranslationMode.Word =>
                TranslationPrompts.WordSystemPrompt,
            TranslationMode.Paragraph =>
                TranslationPrompts.ParagraphSystemPrompt,
            _ => throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "不支持的翻译模式。")
        };

    // base64 必须在这里同步算完：卡片上的截图字节可能在请求在途时被清零，
    // 惰性编码会读到一块全零数组。
    //
    // 有截图时图像排在文字前面：截图才是原文，而 OCR 文字放在前面会让模型
    // 锚定在识别错误上——「Gi = fo(xi)」会原样变成「$G_i = f_o(x_i)$」。
    // 文字只有像正常英文散文时才一并送出，否则整段丢掉，用固定提示语代替。
    private static object BuildLatexUserContent(
        LatexConversionRequest latexRequest)
    {
        if (!latexRequest.HasImage)
        {
            return latexRequest.Text;
        }

        var image = new
        {
            type = "image_url",
            image_url = new
            {
                url = "data:image/png;base64,"
                    + Convert.ToBase64String(latexRequest.Png.Span)
            }
        };
        var text = new
        {
            type = "text",
            text = latexRequest.HasText &&
                LatexTextTrustPolicy.ContainsProseWord(latexRequest.Text)
                    ? latexRequest.Text
                    : TranslationPrompts.LatexImageOnlyUserHint
        };

        return new object[] { image, text };
    }

    private static void ApplyOptionalParameters(
        Dictionary<string, object?> request,
        TranslationServiceOptions options)
    {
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
    }
}
