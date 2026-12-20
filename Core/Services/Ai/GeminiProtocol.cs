using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// Gemini 原生 generateContent 协议适配（:streamGenerateContent?alt=sse）。
/// <para>
/// 与 OpenAI 系的差异点：
/// <list type="bullet">
/// <item>鉴权用 <c>x-goog-api-key</c> 头。刻意<b>不用</b> <c>?key=</c> 查询参数，
/// 避免密钥进入 URL、日志与代理记录；</item>
/// <item>请求体是 <c>contents[].parts[]</c>，角色用 <c>model</c> 而不是 assistant；</item>
/// <item>系统提示放 <c>systemInstruction</c>；</item>
/// <item>思考参数在 <c>generationConfig.thinkingConfig</c>，
/// 且 <c>thinkingBudget</c>（2.5 系列）与 <c>thinkingLevel</c>（3.0 及以上）<b>互斥</b>；</item>
/// <item>流式响应中每个 part 上的 <c>thought: true</c> 标记该段属于思考过程。</item>
/// </list>
/// </para>
/// </summary>
public sealed class GeminiProtocol : IChatProtocol
{
    /// <summary>未指定时的默认输出上限。</summary>
    private const int DefaultMaxOutputTokens = 8192;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <inheritdoc />
    public AiProtocolKind Kind => AiProtocolKind.GeminiGenerateContent;

    /// <inheritdoc />
    public HttpRequestMessage BuildChatRequest(ChatRequestContext context)
    {
        if (context.Endpoint == null)
            throw new InvalidOperationException("未配置 API 端点");

        var uri = BuildStreamUri(context.Endpoint, context.Model);

        var contents = new List<Dictionary<string, object?>>();
        var systemParts = new List<Dictionary<string, object?>>();

        foreach (var message in context.Messages)
        {
            if (string.Equals(message.Role, "system", StringComparison.OrdinalIgnoreCase))
            {
                systemParts.Add(new Dictionary<string, object?> { ["text"] = message.Content });
                continue;
            }

            // Gemini 用 "model" 表示助手消息
            contents.Add(new Dictionary<string, object?>
            {
                ["role"] = string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                    ? "model"
                    : "user",
                ["parts"] = new List<Dictionary<string, object?>>
                {
                    new() { ["text"] = message.Content },
                },
            });
        }

        var generationConfig = new Dictionary<string, object?>
        {
            ["maxOutputTokens"] = context.MaxOutputTokens is int value and > 0
                ? value
                : DefaultMaxOutputTokens,
        };

        if (context.Temperature is double temperature)
            generationConfig["temperature"] = temperature;

        var thinkingConfig = BuildThinkingConfig(context);
        if (thinkingConfig != null)
            generationConfig["thinkingConfig"] = thinkingConfig;

        var body = new Dictionary<string, object?>
        {
            ["contents"] = contents,
            ["generationConfig"] = generationConfig,
        };

        if (systemParts.Count > 0)
            body["systemInstruction"] = new Dictionary<string, object?> { ["parts"] = systemParts };

        var json = JsonSerializer.Serialize(body, JsonOptions);

        var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        request.Headers.TryAddWithoutValidation("x-goog-api-key", context.ApiKey);
        return request;
    }

    /// <summary>
    /// 拼出流式生成地址：<c>{endpoint}/models/{model}:streamGenerateContent?alt=sse</c>。
    /// </summary>
    public static Uri BuildStreamUri(Uri endpoint, string model)
    {
        var path = endpoint.AbsolutePath.TrimEnd('/');

        // 端点里可能已经带了动作后缀（:generateContent 等），先去掉
        var colon = path.LastIndexOf(':');
        if (colon > 0) path = path[..colon];

        if (!path.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            path += "/models";

        var builder = new UriBuilder(endpoint)
        {
            Path = $"{path}/{model}:streamGenerateContent",
            Query = "alt=sse",
            Fragment = "",
        };

        return builder.Uri;
    }

    /// <summary>
    /// 构造思考配置。关键点：<c>thinkingBudget</c> 与 <c>thinkingLevel</c> 不能同时出现，
    /// 按模型代际二选一，否则接口会直接报错。
    /// </summary>
    private static Dictionary<string, object?>? BuildThinkingConfig(ChatRequestContext context)
    {
        // 该厂商的思考形态不是 Gemini 原生形态时，不注入任何思考配置
        if (context.ThinkingSpec.Kind != ThinkingParamKind.GeminiNative)
            return null;

        if (UsesThinkingLevel(context.Model))
        {
            var level = context.Thinking.IsThinkingOn ? MapToLevel(context.Thinking.Level) : "minimal";

            return new Dictionary<string, object?>
            {
                ["thinkingLevel"] = level,
                ["includeThoughts"] = true,
            };
        }

        // 2.5 系列用预算，预算为 0 即关闭思考
        var budget = context.Thinking.IsThinkingOn ? ResolveBudget(context) : 0;

        return new Dictionary<string, object?>
        {
            ["thinkingBudget"] = budget,
            ["includeThoughts"] = true,
        };
    }

    /// <summary>判断该模型使用"思考等级"还是"思考预算"。Gemini 3.0 起改为等级。</summary>
    public static bool UsesThinkingLevel(string? modelId)
    {
        var id = modelId?.ToLowerInvariant() ?? "";
        return id.Contains("gemini-3") || id.Contains("gemini-4") || id.Contains("gemini-5");
    }

    /// <summary>把统一档位映射为 Gemini 的思考等级。</summary>
    public static string MapToLevel(string? level) => level?.ToLowerInvariant() switch
    {
        "minimal" => "minimal",
        "low" => "low",
        "medium" => "medium",
        "high" => "high",
        "xhigh" => "high",
        "max" => "high",
        _ => "medium",
    };

    private static int ResolveBudget(ChatRequestContext context)
    {
        var spec = context.ThinkingSpec;
        var min = spec.BudgetMin ?? 0;
        var max = spec.BudgetMax ?? 32768;
        var value = context.Thinking.BudgetTokens ?? spec.BudgetDefault ?? min;

        return Math.Clamp(value, min, max);
    }

    /// <inheritdoc />
    public HttpRequestMessage? BuildModelListRequest(ProviderCredentials credentials)
    {
        var url = !string.IsNullOrWhiteSpace(credentials.ModelListUrl)
            ? credentials.ModelListUrl!
            : DeriveModelListUrl(credentials.Endpoint);

        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (!EndpointSecurity.IsSecure(uri)) return null;

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(credentials.ApiKey))
            request.Headers.TryAddWithoutValidation("x-goog-api-key", credentials.ApiKey);

        return request;
    }

    /// <summary>推导模型清单地址（<c>.../v1beta/models</c>）。</summary>
    public static string? DeriveModelListUrl(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return null;
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri)) return null;

        var path = uri.AbsolutePath.TrimEnd('/');
        var colon = path.LastIndexOf(':');
        if (colon > 0) path = path[..colon];

        if (!path.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            path += "/models";

        var builder = new UriBuilder(uri)
        {
            Path = path,
            Query = "",
            Fragment = "",
        };

        return builder.Uri.ToString();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Gemini 的清单结构与其他家不同：<c>{ models: [ { name: "models/xxx",
    /// displayName, inputTokenLimit, supportedGenerationMethods } ] }</c>，
    /// 且需要剔除只能做向量化的模型。
    /// </remarks>
    public IReadOnlyList<ModelInfo> ParseModelListResponse(string json)
    {
        var result = new List<ModelInfo>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return result;
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("models", out var models) ||
                models.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var item in models.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                var rawName = GetString(item, "name");
                if (string.IsNullOrWhiteSpace(rawName)) continue;

                var id = rawName!.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? rawName["models/".Length..]
                    : rawName;

                // 只保留支持对话生成的模型
                if (!SupportsGenerateContent(item)) continue;

                result.Add(new ModelInfo
                {
                    Id = id,
                    DisplayName = GetString(item, "displayName"),
                    ContextLength = GetInt(item, "inputTokenLimit"),
                    MaxOutputTokens = GetInt(item, "outputTokenLimit"),
                    Source = ModelListSource.Live,
                });
            }
        }

        return result;
    }

    /// <summary>清单里未给出能力列表时不武断排除。</summary>
    private static bool SupportsGenerateContent(JsonElement item)
    {
        if (!item.TryGetProperty("supportedGenerationMethods", out var methods) ||
            methods.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        foreach (var method in methods.EnumerateArray())
        {
            if (method.ValueKind == JsonValueKind.String &&
                method.GetString() == "generateContent")
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public StreamEventResult ParseStreamEvent(string? eventName, string data, ThinkingSpec spec)
    {
        if (string.IsNullOrWhiteSpace(data)) return StreamEventResult.Ignored;
        if (data == "[DONE]") return StreamEventResult.Done;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            return StreamEventResult.Ignored;
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.TryGetProperty("error", out var error))
                return StreamEventResult.ErrorOf(ReadErrorMessage(error));

            if (!root.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() == 0)
            {
                return StreamEventResult.Ignored;
            }

            var candidate = candidates[0];
            if (!candidate.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.Object)
            {
                return StreamEventResult.Ignored;
            }

            if (!content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                return StreamEventResult.Ignored;

            StringBuilder? reasoning = null;
            StringBuilder? text = null;

            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object) continue;

                var value = TryGetDeltaText(part, "text");
                if (string.IsNullOrEmpty(value)) continue;

                // part 上的 thought 标记表示这段属于思考过程
                var isThought = part.TryGetProperty("thought", out var thought) &&
                                thought.ValueKind == JsonValueKind.True;

                if (isThought)
                    (reasoning ??= new StringBuilder()).Append(value);
                else
                    (text ??= new StringBuilder()).Append(value);
            }

            if (reasoning == null && text == null)
                return StreamEventResult.Ignored;

            return new StreamEventResult(reasoning?.ToString(), text?.ToString(), false, null);
        }
    }

    private static string ReadErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String)
            return error.GetString() ?? "Gemini 接口返回了错误";

        if (error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            return message.GetString() ?? "Gemini 接口返回了错误";

        return "Gemini 接口返回了错误";
    }

    /// <summary>
    /// 取出增量文本。<b>只忽略真正的空串，绝不过滤纯空白</b>——
    /// 流式输出中换行常常单独成一个增量，丢掉它会把相邻两行粘在一起。
    /// </summary>
    private static string? TryGetDeltaText(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) return null;

        var text = value.GetString();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>取结构性字段（名称、展示名等）的文本。</summary>
    private static string? GetString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) return null;

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static int? GetInt(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            _ => null,
        };
    }
}
