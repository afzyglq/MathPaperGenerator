using System.Net.Http;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 一次聊天请求的全部输入。由上层（AiService）把厂商配置、模型能力与用户当次选择合并好后传入，
/// 协议适配器只负责"按自己的协议形态把它发出"。
/// </summary>
public sealed record ChatRequestContext
{
    /// <summary>协议形态（决定用哪个适配器）。</summary>
    public AiProtocolKind ProtocolKind { get; init; } = AiProtocolKind.OpenAiCompat;

    /// <summary>对话历史。</summary>
    public IReadOnlyList<ChatMessage> Messages { get; init; } = Array.Empty<ChatMessage>();

    /// <summary>聊天端点（已通过安全校验）。</summary>
    public Uri? Endpoint { get; init; }

    /// <summary>API Key。</summary>
    public string ApiKey { get; init; } = "";

    /// <summary>模型 Id。</summary>
    public string Model { get; init; } = "";

    /// <summary>思考形态（厂商层差异的唯一载体）。</summary>
    public ThinkingSpec ThinkingSpec { get; init; } = new();

    /// <summary>思考形态 Id（仅用于日志与排查）。</summary>
    public string ThinkingSpecId { get; init; } = AiThinkingSpecs.NoneId;

    /// <summary>本次请求的思考设置。</summary>
    public ThinkingRequest Thinking { get; init; } = ThinkingRequest.Off;

    /// <summary>采样温度；null 表示不下发（用厂商默认）。</summary>
    public double? Temperature { get; init; }

    /// <summary>最大输出 tokens；null 表示不下发。</summary>
    public int? MaxOutputTokens { get; init; }
}

/// <summary>模型清单请求所需的凭据。</summary>
public sealed class ProviderCredentials
{
    /// <summary>厂商配置里的聊天端点。</summary>
    public string Endpoint { get; init; } = "";

    /// <summary>API Key。</summary>
    public string ApiKey { get; init; } = "";

    /// <summary>厂商自定义的列模型地址（可选，优先于按协议推导）。</summary>
    public string? ModelListUrl { get; init; }
}

/// <summary>单个 SSE 事件的解析结果。</summary>
/// <param name="ReasoningDelta">思考过程增量（无则 null）</param>
/// <param name="ContentDelta">正文增量（无则 null）</param>
/// <param name="IsDone">是否收到流结束标记</param>
/// <param name="Error">协议级错误信息（无则 null）</param>
public readonly record struct StreamEventResult(
    string? ReasoningDelta,
    string? ContentDelta,
    bool IsDone,
    string? Error)
{
    /// <summary>该事件无需处理（心跳、空增量、未知类型等）。</summary>
    public static readonly StreamEventResult Ignored = new(null, null, false, null);

    /// <summary>流结束标记。</summary>
    public static readonly StreamEventResult Done = new(null, null, true, null);

    /// <summary>构造一个正文增量结果。</summary>
    public static StreamEventResult Content(string delta) => new(null, delta, false, null);

    /// <summary>构造一个思考增量结果。</summary>
    public static StreamEventResult Reasoning(string delta) => new(delta, null, false, null);

    /// <summary>构造一个错误结果。</summary>
    public static StreamEventResult ErrorOf(string message) => new(null, null, false, message);
}

/// <summary>
/// 协议适配接口：把三类协议差异（聊天请求、模型清单、流式事件）收敛到一个实现里。
/// <para>
/// 新增厂商通常不需要实现本接口——只要它在形态上属于已有三种协议之一，
/// 差异通过 <see cref="ThinkingSpec"/> 数据表达即可。
/// </para>
/// </summary>
public interface IChatProtocol
{
    /// <summary>本实现对应的协议形态。</summary>
    AiProtocolKind Kind { get; }

    /// <summary>构造聊天请求（URL、鉴权头、请求体骨架与思考参数注入）。</summary>
    HttpRequestMessage BuildChatRequest(ChatRequestContext context);

    /// <summary>
    /// 构造"列出模型"请求；该协议形态没有对应约定时返回 null。
    /// </summary>
    HttpRequestMessage? BuildModelListRequest(ProviderCredentials credentials);

    /// <summary>解析"列出模型"的响应体为模型清单；无法解析时返回空列表。</summary>
    IReadOnlyList<ModelInfo> ParseModelListResponse(string json);

    /// <summary>
    /// 解析单个 SSE 事件。无法识别的事件应返回 <see cref="StreamEventResult.Ignored"/>。
    /// </summary>
    /// <param name="eventName">SSE 的 event: 字段值（可能为空）</param>
    /// <param name="data">SSE 的 data: 字段值</param>
    /// <param name="spec">
    /// 本次请求的思考形态——各厂商"思考过程"在响应里的字段名不同
    /// （reasoning_content / reasoning / reasoning_details），由它提供候选顺序。
    /// </param>
    StreamEventResult ParseStreamEvent(string? eventName, string data, ThinkingSpec spec);
}
