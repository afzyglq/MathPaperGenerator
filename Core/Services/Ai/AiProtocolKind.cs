namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 接口协议形态，决定"请求怎么发"：URL 形态、鉴权头、请求体骨架、流式事件结构。
/// 这是三层正交维度中的<b>协议层</b>（另两层是厂商层的 <see cref="ThinkingSpec"/> 与模型层的 <see cref="ModelInfo"/>）。
/// </summary>
public enum AiProtocolKind
{
    /// <summary>OpenAI 兼容的 /chat/completions。覆盖绝大多数国内外厂商，是默认形态。</summary>
    OpenAiCompat = 0,

    /// <summary>Anthropic 原生 /v1/messages（x-api-key 鉴权、system 为顶层字段、thinking_delta 事件）。</summary>
    AnthropicMessages = 1,

    /// <summary>Google Gemini 原生 :streamGenerateContent（x-goog-api-key 鉴权、parts 上以 thought 标记思考段）。</summary>
    GeminiGenerateContent = 2,
}

/// <summary>鉴权头形式。</summary>
public enum AiAuthStyle
{
    /// <summary>Authorization: Bearer &lt;key&gt;</summary>
    Bearer = 0,

    /// <summary>x-api-key: &lt;key&gt;</summary>
    XApiKey = 1,

    /// <summary>
    /// x-goog-api-key: &lt;key&gt;。
    /// 刻意不使用 ?key= 查询参数形式——查询参数会进入 URL，进而可能被写入日志、代理记录与错误上报。
    /// </summary>
    XGoogApiKey = 2,
}

/// <summary>
/// 协议的静态能力查询。集中放在这里，避免在业务代码里散落 <c>if (kind == AiProtocolKind.Xxx)</c>。
/// </summary>
public static class AiProtocolCapabilities
{
    /// <summary>OpenAI 兼容协议的配置字符串 Id。</summary>
    public const string OpenAiCompatId = "openai-compat";

    /// <summary>Anthropic 原生协议的配置字符串 Id。</summary>
    public const string AnthropicId = "anthropic";

    /// <summary>Gemini 原生协议的配置字符串 Id。</summary>
    public const string GeminiId = "gemini";

    /// <summary>把协议序列化为配置文件中使用的稳定字符串 Id。</summary>
    public static string ToId(this AiProtocolKind kind) => kind switch
    {
        AiProtocolKind.AnthropicMessages => AnthropicId,
        AiProtocolKind.GeminiGenerateContent => GeminiId,
        _ => OpenAiCompatId,
    };

    /// <summary>
    /// 尝试把配置字符串解析为协议。
    /// 无法识别时返回 <c>false</c> 而不抛异常——调用方（用户自定义 JSON 的校验）需要据此丢弃非法条目。
    /// </summary>
    public static bool TryParseProtocol(string? id, out AiProtocolKind kind)
    {
        switch (id?.Trim().ToLowerInvariant())
        {
            case OpenAiCompatId:
            case "openai":
            case "compatible":
                kind = AiProtocolKind.OpenAiCompat;
                return true;
            case AnthropicId:
            case "anthropic-messages":
            case "claude":
                kind = AiProtocolKind.AnthropicMessages;
                return true;
            case GeminiId:
            case "google":
            case "gemini-generate-content":
                kind = AiProtocolKind.GeminiGenerateContent;
                return true;
            default:
                kind = AiProtocolKind.OpenAiCompat;
                return false;
        }
    }

    /// <summary>宽松解析：无法识别时回退为 OpenAI 兼容形态（用于读取历史配置，保证不因脏数据崩溃）。</summary>
    public static AiProtocolKind ParseProtocol(string? id)
        => TryParseProtocol(id, out var kind) ? kind : AiProtocolKind.OpenAiCompat;

    /// <summary>该协议使用的鉴权头形式。</summary>
    public static AiAuthStyle AuthOf(AiProtocolKind kind) => kind switch
    {
        AiProtocolKind.AnthropicMessages => AiAuthStyle.XApiKey,
        AiProtocolKind.GeminiGenerateContent => AiAuthStyle.XGoogApiKey,
        _ => AiAuthStyle.Bearer,
    };

    /// <summary>
    /// 该协议形态下"列出模型"接口是否属于标准约定。
    /// 注意：这里只表示协议本身定义了该能力，<b>厂商是否真的提供</b>取决于厂商
    /// （例如火山方舟的模型列表需 AK/SK 签名，用 API Key 调不通），因此调用方必须准备好回退路径。
    /// </summary>
    public static bool HasModelListConvention(AiProtocolKind kind) => kind switch
    {
        AiProtocolKind.AnthropicMessages => true,   // GET /v1/models
        AiProtocolKind.GeminiGenerateContent => true, // GET /v1beta/models
        _ => true,                                   // GET {base}/models
    };
}
