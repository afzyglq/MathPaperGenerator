using System.Text.Json.Serialization;

namespace MathPaperGenerator.Services.Ai;

/// <summary>模型清单的来源。界面需要据此标注"实时 / 内置目录 / 手动"，让用户知道清单的可信度。</summary>
public enum ModelListSource
{
    /// <summary>未知。</summary>
    Unknown = 0,

    /// <summary>实时探测：向该厂商的接口查询到的当前可调用模型。</summary>
    Live = 1,

    /// <summary>程序内置快照（离线可用）。</summary>
    BuiltInCatalog = 2,

    /// <summary>在线目录（models.dev 等）刷新得到。</summary>
    OnlineCatalog = 3,

    /// <summary>用户手工填写。</summary>
    Manual = 4,
}

/// <summary>思考预算型强度的取值区间（对应 models.dev 的 reasoning_options: budget_tokens）。</summary>
public sealed class ReasoningBudgetRange
{
    /// <summary>最小值。</summary>
    public int Min { get; set; }

    /// <summary>最大值。</summary>
    public int Max { get; set; }

    /// <summary>默认值（可选）。</summary>
    public int? Default { get; set; }
}

/// <summary>
/// 模型能力描述。字段命名对齐 models.dev，便于在线目录直接映射。
/// 用作运行时合并结果（注册表内置 + 实时探测 + 在线目录三者取并集）。
/// </summary>
public sealed class ModelInfo
{
    /// <summary>模型 Id（下发给厂商的 model 字段值）。</summary>
    public string Id { get; set; } = "";

    /// <summary>显示名（可选）。</summary>
    public string? DisplayName { get; set; }

    /// <summary>模型归属方（来自 /v1/models 的 owned_by），可用于过滤与展示。</summary>
    public string? OwnedBy { get; set; }

    /// <summary>是否支持思考/推理。null = 未知（不要据此隐藏界面控件）。</summary>
    public bool? SupportsReasoning { get; set; }

    /// <summary>是否支持 temperature 参数。null = 未知。false 时不应下发 temperature。</summary>
    public bool? SupportsTemperature { get; set; }

    /// <summary>上下文窗口（tokens）。</summary>
    public int? ContextLength { get; set; }

    /// <summary>最大输出 tokens。</summary>
    public int? MaxOutputTokens { get; set; }

    /// <summary>
    /// 支持的强度档位（厂商原生取值，从低到高）。
    /// 优先来自 models.dev 的 reasoning_options: { type = "effort", values = [...] }，
    /// 也用于覆盖厂商默认档位表。
    /// </summary>
    public List<string>? ReasoningEfforts { get; set; }

    /// <summary>
    /// 支持的思考预算区间，来自 models.dev 的 reasoning_options: { type = "budget_tokens" }。
    /// </summary>
    public ReasoningBudgetRange? ReasoningBudget { get; set; }

    /// <summary>该条目的来源。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ModelListSource Source { get; set; } = ModelListSource.Unknown;

    /// <summary>是否为用户手工添加（手工条目不参与"非对话模型"过滤）。</summary>
    public bool IsUserAdded { get; set; }

    /// <summary>界面展示用标签。</summary>
    [JsonIgnore]
    public string DisplayLabel => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName!;

    /// <summary>创建一条手工添加的模型条目。</summary>
    public static ModelInfo Manual(string id) => new()
    {
        Id = id,
        Source = ModelListSource.Manual,
        IsUserAdded = true,
    };
}

/// <summary>
/// 某个厂商的模型清单缓存（随配置持久化，避免每次进配置界面都打网络）。
/// </summary>
public sealed class ModelListCache
{
    /// <summary>清单来源。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ModelListSource Source { get; set; } = ModelListSource.Unknown;

    /// <summary>抓取时间（UTC）。用于 TTL 判断。</summary>
    public DateTime FetchedAtUtc { get; set; }

    /// <summary>抓取失败原因（成功时为空）。界面据此提示"已回退到内置目录"。</summary>
    public string? FailureReason { get; set; }

    /// <summary>模型清单。</summary>
    public List<ModelInfo> Models { get; set; } = new();

    /// <summary>缓存是否仍在有效期内。</summary>
    public bool IsFresh(TimeSpan ttl) => DateTime.UtcNow - FetchedAtUtc < ttl;

    /// <summary>抓取时间是否有效（老配置可能缺失该字段）。</summary>
    [JsonIgnore]
    public bool HasTimestamp => FetchedAtUtc != default;
}
