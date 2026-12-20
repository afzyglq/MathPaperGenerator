using System.Text.Json.Serialization;

namespace MathPaperGenerator.Services.Ai;

/// <summary>厂商定义的来源。对应 opencode 的 <c>Provider.Info.source</c>。</summary>
public enum AiProviderSource
{
    /// <summary>程序内置定义。</summary>
    BuiltIn = 0,

    /// <summary>用户用本地 JSON 覆盖了某个内置条目。</summary>
    UserConfig = 1,

    /// <summary>用户用本地 JSON 新增的厂商（内置注册表里没有）。</summary>
    Custom = 2,
}

/// <summary>
/// 厂商描述。内置注册表与用户 JSON 覆盖共用同一结构：
/// 内置条目填满全部字段；用户条目只需填想改的字段，未填（null）的沿用内置值。
/// 由 <c>AiProviderRegistry</c> 负责合并与校验。
/// </summary>
public sealed class AiProviderDescriptor
{
    /// <summary>稳定标识（如 deepseek / qwen / openrouter），用于关联配置与思考形态。小写。</summary>
    public string Id { get; set; } = "";

    /// <summary>显示名（如 "DeepSeek"）。</summary>
    public string? Name { get; set; }

    /// <summary>协议形态的配置 Id（openai-compat / anthropic / gemini）。为空时按端点推断。</summary>
    public string? Protocol { get; set; }

    /// <summary>默认聊天端点（完整的 chat/completions 或 messages 或 generateContent URL）。</summary>
    public string? Endpoint { get; set; }

    /// <summary>关联的思考形态 Id（见 <c>AiThinkingSpecs</c>）。为空时按端点推断，最终回退到 none。</summary>
    public string? ThinkingSpecId { get; set; }

    /// <summary>获取 API Key 的官网链接（展示给用户）。</summary>
    public string? ApiKeyUrl { get; set; }

    /// <summary>说明文字。</summary>
    public string? Description { get; set; }

    /// <summary>
    /// 内置建议模型清单。用于实时探测失败时的回退（例如火山方舟的模型列表需 AK/SK 签名，用 API Key 拉不到）。
    /// 允许为空——此时只能由用户手填模型 ID。
    /// </summary>
    public List<string> SuggestedModels { get; set; } = new();

    /// <summary>用户打开厂商时优先选中的模型 Id（可选）。</summary>
    public string? DefaultModel { get; set; }

    /// <summary>
    /// 是否已知支持"列出模型"接口。
    /// true = 优先尝试实时拉取；false = 直接走内置建议清单，不做无谓的网络往返。
    /// </summary>
    public bool SupportsModelList { get; set; }

    /// <summary>
    /// "列出模型"接口地址；为空时由协议适配器按聊天端点推导（OpenAI 兼容通常是 {base}/models）。
    /// </summary>
    public string? ModelListUrl { get; set; }

    /// <summary>
    /// 端点匹配别名（域名或路径片段，如 "api.deepseek.com"、"dashscope"、"openrouter"）。
    /// 用于：老配置按端点反推厂商定义、以及协议/思考形态的推断。
    /// </summary>
    public List<string> Aliases { get; set; } = new();

    /// <summary>来源标记。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AiProviderSource Source { get; set; } = AiProviderSource.BuiltIn;

    /// <summary>解析后的协议枚举（由 <see cref="Protocol"/> 字符串转换）。</summary>
    [JsonIgnore]
    public AiProtocolKind ProtocolKind => AiProtocolCapabilities.ParseProtocol(Protocol);

    /// <summary>用于界面展示的名称（缺失时退回 Id）。</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name!;

    /// <summary>
    /// 判断某个端点是否归属本厂商：依次比对别名、默认端点的主机名。
    /// 用于读取没有记录厂商 Id 的历史配置时做归属推断。
    /// </summary>
    public bool MatchesEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return false;

        var value = endpoint.Trim();

        foreach (var alias in Aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias) &&
                value.Contains(alias, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (string.IsNullOrWhiteSpace(Endpoint))
            return false;

        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var self))
            return false;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var other))
            return false;

        return string.Equals(self.Host, other.Host, StringComparison.OrdinalIgnoreCase);
    }
}
