using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// OpenAI 兼容协议适配（POST /chat/completions）。
/// 覆盖绝大多数国内外厂商：DeepSeek、通义千问、智谱 GLM、豆包、Kimi、MiniMax、
/// OpenAI、OpenRouter、SiliconFlow，以及任意自建兼容端点。
/// </summary>
public sealed class OpenAiCompatProtocol : IChatProtocol
{
    /// <summary>思路：厂商配置漏标字段时的兜底候选（按常见程度排序）。</summary>
    private static readonly string[] FallbackReasoningFields =
    {
        "reasoning_content",
        "reasoning",
        "reasoning_details",
    };

    /// <inheritdoc />
    public AiProtocolKind Kind => AiProtocolKind.OpenAiCompat;

    /// <inheritdoc />
    public HttpRequestMessage BuildChatRequest(ChatRequestContext context)
    {
        if (context.Endpoint == null)
            throw new InvalidOperationException("未配置 API 端点");

        var body = ChatBodyBuilder.BuildOpenAiCompatible(context);

        var json = JsonSerializer.Serialize(body, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });

        var request = new HttpRequestMessage(HttpMethod.Post, context.Endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ApiKey);
        return request;
    }

    /// <inheritdoc />
    public HttpRequestMessage? BuildModelListRequest(ProviderCredentials credentials)
    {
        var url = !string.IsNullOrWhiteSpace(credentials.ModelListUrl)
            ? credentials.ModelListUrl!
            : DeriveModelListUrl(credentials.Endpoint);

        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;

        // 安全边界对模型清单请求同样生效，避免密钥被发往明文公网地址
        if (!EndpointSecurity.IsSecure(uri)) return null;

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(credentials.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.ApiKey);

        return request;
    }

    /// <summary>
    /// 由聊天端点推导"列出模型"地址：去掉结尾的 <c>/chat/completions</c> 后接 <c>/models</c>。
    /// 例如 <c>https://api.deepseek.com/chat/completions</c> → <c>https://api.deepseek.com/models</c>。
    /// </summary>
    public static string? DeriveModelListUrl(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return null;
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri)) return null;

        var path = uri.AbsolutePath;
        const string suffix = "/chat/completions";

        string basePath;
        if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            basePath = path[..^suffix.Length];
        }
        else
        {
            var lastSlash = path.LastIndexOf('/');
            basePath = lastSlash > 0 ? path[..lastSlash] : path;
        }

        var builder = new UriBuilder(uri)
        {
            Path = basePath + "/models",
            Query = "",
            Fragment = "",
        };

        return builder.Uri.ToString();
    }

    /// <inheritdoc />
    /// <remarks>清单信封格式与 Anthropic 一致，解析逻辑放在共享的 <see cref="ModelListParser"/> 中。</remarks>
    public IReadOnlyList<ModelInfo> ParseModelListResponse(string json)
        => ModelListParser.ParseDataEnvelope(json);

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
            return StreamEventResult.Ignored; // 无法解析的行直接跳过
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.TryGetProperty("error", out var error))
            {
                return StreamEventResult.ErrorOf(ReadErrorMessage(error));
            }

            // 部分厂商会在流末尾发送 choices 为空的数据块（例如只携带 usage），跳过
            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return StreamEventResult.Ignored;
            }

            var choice = choices[0];
            if (!choice.TryGetProperty("delta", out var delta) ||
                delta.ValueKind != JsonValueKind.Object)
            {
                return StreamEventResult.Ignored;
            }

            var reasoning = ExtractReasoning(delta, spec);
            var content = TryGetDeltaText(delta, "content");

            if (reasoning == null && content == null)
                return StreamEventResult.Ignored;

            return new StreamEventResult(reasoning, content, false, null);
        }
    }

    /// <summary>
    /// 抽出思考过程增量。先按厂商配置声明的字段顺序尝试，再退回常见字段名——
    /// 这样即使厂商配置漏标，也能显示思考过程。
    /// </summary>
    private static string? ExtractReasoning(JsonElement delta, ThinkingSpec spec)
    {
        foreach (var field in spec.ReasoningDeltaFields)
        {
            if (!delta.TryGetProperty(field, out var element)) continue;
            var text = ReadReasoningElement(element);
            if (!string.IsNullOrEmpty(text)) return text;
        }

        foreach (var field in FallbackReasoningFields)
        {
            if (!delta.TryGetProperty(field, out var element)) continue;
            var text = ReadReasoningElement(element);
            if (!string.IsNullOrEmpty(text)) return text;
        }

        return null;
    }

    /// <summary>思考字段可能是字符串，也可能是结构化数组（OpenRouter 的 reasoning_details）。</summary>
    private static string? ReadReasoningElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Array => ReadReasoningDetails(element),
        _ => null,
    };

    /// <summary>
    /// 解析 reasoning_details 数组：只取其中文本型片段的 text 字段。
    /// 加密型（reasoning.encrypted）与摘要型没有明文 text，自然被跳过。
    /// </summary>
    private static string? ReadReasoningDetails(JsonElement array)
    {
        StringBuilder? builder = null;

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) continue;

            var value = text.GetString();
            if (string.IsNullOrEmpty(value)) continue;

            builder ??= new StringBuilder();
            builder.Append(value);
        }

        return builder?.ToString();
    }

    private static string ReadErrorMessage(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String)
            return error.GetString() ?? "未知错误";

        if (error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            return message.GetString() ?? "未知错误";

        return error.ToString();
    }

    /// <summary>
    /// 取出增量文本。
    /// <para>
    /// <b>只忽略真正的空串，绝不过滤纯空白。</b>模型是逐 token 流式输出的，
    /// 换行经常单独作为一个增量（内容恰好是 "\n"）下发；
    /// 若把纯空白当空内容丢掉，相邻两行就会被粘在一起，
    /// 表现为脚本里出现 "tick1label"、"S D-AA" 这类被合并的伪指令。
    /// </para>
    /// </summary>
    private static string? TryGetDeltaText(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) return null;

        var text = value.GetString();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
