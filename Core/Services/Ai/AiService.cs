using MathPaperGenerator.Services.Ai;

namespace MathPaperGenerator.Services;

/// <summary>对话消息（OpenAI 兼容格式）。</summary>
public class ChatMessage
{
    [System.Text.Json.Serialization.JsonPropertyName("role")]
    public string Role { get; set; } = "";

    [System.Text.Json.Serialization.JsonPropertyName("content")]
    public string Content { get; set; } = "";
}

/// <summary>AI 回复结果（含可选的思考过程）。</summary>
public class ChatResult
{
    /// <summary>最终答案。</summary>
    public string Content { get; set; } = "";

    /// <summary>思考过程（reasoning_content），无则为空。</summary>
    public string Reasoning { get; set; } = "";
}

/// <summary>
/// AI 服务门面。对上层保持稳定的调用契约（<see cref="ChatAsync"/> 签名不变），
/// 内部把具体的协议差异、参数合并与流式解析交给 <see cref="ChatPipeline"/>。
/// <para>
/// 之所以保留这个门面，是为了让唯一调用点（AI 助手窗口）不必关心协议细节；
/// 同时端点安全校验、密钥非空校验与调试日志开关的对外行为保持不变。
/// </para>
/// </summary>
public class AiService
{
    private readonly ChatPipeline _pipeline = new();

    /// <summary>API Key。</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>聊天端点（完整 URL）。</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>模型 Id。</summary>
    public string Model { get; set; } = "";

    /// <summary>协议形态（由所选服务商决定）。</summary>
    public AiProtocolKind Protocol { get; set; } = AiProtocolKind.OpenAiCompat;

    /// <summary>思考形态 Id（由所选服务商决定），见 <see cref="AiThinkingSpecs"/>。</summary>
    public string ThinkingSpecId { get; set; } = AiThinkingSpecs.NoneId;

    /// <summary>本次请求的思考设置（用户当次选择，已按模型能力收敛）。</summary>
    public ThinkingRequest Thinking { get; set; } = ThinkingRequest.Off;

    /// <summary>
    /// 所选模型是否支持 temperature（来自模型清单的能力位）。
    /// null = 未知，此时按模型家族给经验值。
    /// </summary>
    public bool? SupportsTemperature { get; set; }

    /// <summary>最大输出 tokens；null 表示不下发（用服务端默认值，不限制输出长度）。</summary>
    public int? MaxOutputTokens { get; set; }

    /// <summary>
    /// 调试日志开关。仅记录请求摘要（模型、状态码、长度、耗时），
    /// 不会记录 API Key 或完整响应体。
    /// </summary>
    public static bool DebugLogEnabled
    {
        get => AiDebugLog.Enabled;
        set => AiDebugLog.Enabled = value;
    }

    /// <summary>
    /// 发起对话请求（SSE 流式）：每收到一段增量文本立即通过回调通知调用方，
    /// 便于 UI 实时追加显示；全部接收完毕后返回完整结果（含可选思考过程）。
    /// </summary>
    /// <param name="messages">对话历史</param>
    /// <param name="onReasoningDelta">思考过程增量回调（模型无思考输出时不触发）</param>
    /// <param name="onContentDelta">正文增量回调</param>
    /// <param name="onNotice">
    /// 非致命提示回调（如"该模型不接受思考参数，已自动降级"）。
    /// 这些情况不会让请求失败，但会改变行为，必须让用户看得见。
    /// </param>
    /// <param name="ct">取消令牌</param>
    public async Task<ChatResult> ChatAsync(
        List<ChatMessage> messages,
        Action<string>? onReasoningDelta = null,
        Action<string>? onContentDelta = null,
        Action<string>? onNotice = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
            throw new InvalidOperationException("未配置 API Key");
        if (string.IsNullOrWhiteSpace(Endpoint))
            throw new InvalidOperationException("未配置 API 端点");
        if (string.IsNullOrWhiteSpace(Model))
            throw new InvalidOperationException("未配置模型ID");

        // 端点校验：必须是 HTTPS，否则密钥会明文上网。
        // 仅允许本机 / 内网地址使用 HTTP（本地代理、Ollama 等内网推理服务）。
        // 校验逻辑集中在 EndpointSecurity，供聊天、模型清单、用户自定义厂商三处复用。
        if (!EndpointSecurity.TryValidate(Endpoint, out var endpointError))
            throw new InvalidOperationException(endpointError);

        if (!Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var endpointUri))
            throw new InvalidOperationException(EndpointSecurity.InvalidEndpointMessage);

        var thinking = Thinking;
        var spec = AiThinkingSpecs.GetOrDefault(ThinkingSpecId);

        var context = new ChatRequestContext
        {
            ProtocolKind = Protocol,
            Messages = messages ?? new List<ChatMessage>(),
            Endpoint = endpointUri,
            ApiKey = ApiKey,
            Model = Model,
            ThinkingSpec = spec,
            ThinkingSpecId = ThinkingSpecId,
            Thinking = thinking,
            Temperature = TemperaturePolicy.Resolve(Model, SupportsTemperature, thinking.IsThinkingOn),
            MaxOutputTokens = MaxOutputTokens,
        };

        return await _pipeline.SendAsync(context, onReasoningDelta, onContentDelta, onNotice, ct)
            .ConfigureAwait(false);
    }
}
