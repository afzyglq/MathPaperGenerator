using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// Anthropic 原生 Messages 协议适配（POST /v1/messages）。
/// <para>
/// 与 OpenAI 系的差异点：
/// <list type="bullet">
/// <item>鉴权用 <c>x-api-key</c> 头而不是 Bearer，且必须带 <c>anthropic-version</c>；</item>
/// <item><c>system</c> 是顶层字段，messages 里不接受 system 角色；</item>
/// <item><c>max_tokens</c> 必填，且必须严格大于思考预算；</item>
/// <item>流式事件靠 <c>event:</c> 区分，思考内容在 <c>thinking_delta</c> 里；</item>
/// <item>开启思考时 temperature 受限，因此一律不下发。</item>
/// </list>
/// </para>
/// </summary>
public sealed class AnthropicProtocol : IChatProtocol
{
    /// <summary>Anthropic 要求的 API 版本头。</summary>
    public const string ApiVersion = "2023-06-01";

    /// <summary>思考预算之外为最终答案预留的输出额度。</summary>
    private const int OutputHeadroom = 4096;

    /// <summary>未指定时的默认输出上限。</summary>
    private const int DefaultMaxTokens = 8192;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <inheritdoc />
    public AiProtocolKind Kind => AiProtocolKind.AnthropicMessages;

    /// <inheritdoc />
    public HttpRequestMessage BuildChatRequest(ChatRequestContext context)
    {
        if (context.Endpoint == null)
            throw new InvalidOperationException("未配置 API 端点");

        var body = new Dictionary<string, object?>();

        // system 必须提到顶层，否则 Anthropic 会因非法的 system 角色报错
        var system = string.Join("\n\n", context.Messages
            .Where(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Content)
            .Where(c => !string.IsNullOrWhiteSpace(c)));

        var messages = context.Messages
            .Where(m => !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
            .Select(m => new Dictionary<string, object?>
            {
                ["role"] = string.Equals(m.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                    ? "assistant"
                    : "user",
                ["content"] = m.Content,
            })
            .ToList();

        body["model"] = context.Model;
        body["messages"] = messages;
        body["stream"] = true;

        if (system.Length > 0)
            body["system"] = system;

        // 思考预算
        int? budget = null;
        if (context.Thinking.IsThinkingOn && context.ThinkingSpec.Kind == ThinkingParamKind.AnthropicNative)
        {
            budget = ResolveBudget(context);
            body["thinking"] = new Dictionary<string, object?>
            {
                ["type"] = "enabled",
                ["budget_tokens"] = budget.Value,
            };
        }

        // max_tokens 必填；开启思考时必须严格大于预算，否则答案没有输出额度
        body["max_tokens"] = ResolveMaxTokens(context, budget);

        // 开启思考时 Anthropic 要求 temperature 为 1 或省略，这里直接不下发
        if (budget == null && context.Temperature is double temperature)
            body["temperature"] = temperature;

        var json = JsonSerializer.Serialize(body, JsonOptions);

        var request = new HttpRequestMessage(HttpMethod.Post, context.Endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        request.Headers.TryAddWithoutValidation("x-api-key", context.ApiKey);
        request.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
        return request;
    }

    /// <summary>把思考预算收敛到厂商允许的区间内。</summary>
    private static int ResolveBudget(ChatRequestContext context)
    {
        var spec = context.ThinkingSpec;
        var min = spec.BudgetMin ?? 1024;
        var max = spec.BudgetMax ?? 32000;
        var value = context.Thinking.BudgetTokens ?? spec.BudgetDefault ?? min;

        return Math.Clamp(value, min, max);
    }

    /// <summary>计算 max_tokens，保证其严格大于思考预算。</summary>
    public static int ResolveMaxTokens(ChatRequestContext context, int? budget)
    {
        var requested = context.MaxOutputTokens is int value and > 0 ? value : DefaultMaxTokens;

        if (budget is not int thinkingBudget)
            return requested;

        return Math.Max(requested, thinkingBudget + OutputHeadroom);
    }

    /// <inheritdoc />
    public HttpRequestMessage? BuildModelListRequest(ProviderCredentials credentials)
    {
        var url = !string.IsNullOrWhiteSpace(credentials.ModelListUrl)
            ? credentials.ModelListUrl!
            : DeriveModelListUrl(credentials.Endpoint);

        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;

        // 安全边界同样生效
        if (!EndpointSecurity.IsSecure(uri)) return null;

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(credentials.ApiKey))
            request.Headers.TryAddWithoutValidation("x-api-key", credentials.ApiKey);

        request.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
        return request;
    }

    /// <summary>由 <c>/v1/messages</c> 推导出 <c>/v1/models</c>。</summary>
    public static string? DeriveModelListUrl(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return null;
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri)) return null;

        var path = uri.AbsolutePath.TrimEnd('/');
        var lastSlash = path.LastIndexOf('/');
        var basePath = lastSlash > 0 ? path[..lastSlash] : path;

        var builder = new UriBuilder(uri)
        {
            Path = basePath + "/models",
            Query = "",
            Fragment = "",
        };

        return builder.Uri.ToString();
    }

    /// <inheritdoc />
    /// <remarks>Anthropic 的清单信封与 OpenAI 一致，复用共享解析。</remarks>
    public IReadOnlyList<ModelInfo> ParseModelListResponse(string json)
        => ModelListParser.ParseDataEnvelope(json);

    /// <inheritdoc />
    public StreamEventResult ParseStreamEvent(string? eventName, string data, ThinkingSpec spec)
    {
        if (string.IsNullOrWhiteSpace(data)) return StreamEventResult.Ignored;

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

            // data 里的 type 字段最权威，缺失时退回 SSE 的 event: 名
            var type = GetString(root, "type") ?? eventName ?? "";

            switch (type)
            {
                case "message_stop":
                    return StreamEventResult.Done;

                case "error":
                    return StreamEventResult.ErrorOf(ReadErrorMessage(root));

                case "content_block_delta":
                {
                    if (!root.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
                        return StreamEventResult.Ignored;

                    var deltaType = GetString(delta, "type");

                    if (deltaType == "thinking_delta")
                    {
                        var thinking = TryGetDeltaText(delta, "thinking");
                        return string.IsNullOrEmpty(thinking)
                            ? StreamEventResult.Ignored
                            : StreamEventResult.Reasoning(thinking!);
                    }

                    if (deltaType == "text_delta")
                    {
                        var text = TryGetDeltaText(delta, "text");
                        return string.IsNullOrEmpty(text)
                            ? StreamEventResult.Ignored
                            : StreamEventResult.Content(text!);
                    }

                    // signature_delta 等无需展示
                    return StreamEventResult.Ignored;
                }

                case "content_block_start":
                {
                    // 少数网关会把首段文本直接放在 content_block 里
                    if (!root.TryGetProperty("content_block", out var block) ||
                        block.ValueKind != JsonValueKind.Object)
                    {
                        return StreamEventResult.Ignored;
                    }

                    if (GetString(block, "type") != "text")
                        return StreamEventResult.Ignored;

                    var text = TryGetDeltaText(block, "text");
                    return string.IsNullOrEmpty(text)
                        ? StreamEventResult.Ignored
                        : StreamEventResult.Content(text!);
                }

                default:
                    return StreamEventResult.Ignored;
            }
        }
    }

    private static string ReadErrorMessage(JsonElement root)
    {
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var message = GetString(error, "message");
            if (!string.IsNullOrEmpty(message)) return message!;
        }

        return "Anthropic 接口返回了错误";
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

    /// <summary>取结构性字段（事件类型、错误信息等）的文本。</summary>
    private static string? GetString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) return null;

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
