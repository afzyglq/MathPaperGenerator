using System.Text.Json.Serialization;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 思考参数的<b>注入形态</b>（厂商层）。描述"这个厂商用哪种字段结构表达思考开关/强度"。
/// 新增一家厂商通常只需在注册表里指向一个已有的 Kind，无需改代码。
/// </summary>
public enum ThinkingParamKind
{
    /// <summary>不注入任何思考参数（模型自己决定，或该厂商没有此能力）。</summary>
    None = 0,

    /// <summary>thinking:{type:"enabled"/"disabled"} —— DeepSeek、智谱 GLM、豆包（豆包还额外支持 auto）。</summary>
    ThinkingType = 1,

    /// <summary>enable_thinking: true/false 放在请求体顶层 —— 通义千问(DashScope 兼容模式)、SiliconFlow 等。</summary>
    EnableThinking = 2,

    /// <summary>reasoning:{enabled/effort/max_tokens} 统一对象 —— OpenRouter。</summary>
    ReasoningObject = 3,

    /// <summary>只有 reasoning_effort、没有开关（模型是否思考由模型自身决定）—— OpenAI 系列。</summary>
    EffortOnly = 4,

    /// <summary>Anthropic 原生 thinking:{type:"enabled", budget_tokens:N}。由 Anthropic 协议适配器处理。</summary>
    AnthropicNative = 5,

    /// <summary>Gemini 原生 generationConfig.thinkingConfig{thinkingBudget|thinkingLevel, includeThoughts}。由 Gemini 协议适配器处理。</summary>
    GeminiNative = 6,
}

/// <summary>思考强度的表达方式。</summary>
public enum ThinkingStrengthKind
{
    /// <summary>没有强度概念，只有开关（如智谱 GLM）。</summary>
    None = 0,

    /// <summary>档位字符串（low / medium / high / max / minimal / xhigh ...），取值来自厂商约定或模型能力。</summary>
    Effort = 1,

    /// <summary>token 预算数值（如通义千问 thinking_budget: 1~32768）。</summary>
    BudgetTokens = 2,
}

/// <summary>思考开关的三态。豆包支持 Auto，其余厂商多为二态。</summary>
public enum ThinkingMode
{
    /// <summary>明确关闭（仅当厂商支持关闭时才可选；部分模型强制思考，UI 需隐藏开关）。</summary>
    Disabled = 0,

    /// <summary>明确开启。</summary>
    Enabled = 1,

    /// <summary>交给模型自行决定（豆包 thinking:{type:"auto"}）。</summary>
    Auto = 2,
}

/// <summary>本次请求的思考设置（用户当次选择，已按模型能力收敛）。</summary>
/// <param name="Mode">开关状态</param>
/// <param name="Level">档位取值（<see cref="ThinkingStrengthKind.Effort"/> 时有效，厂商原生字符串）</param>
/// <param name="BudgetTokens">预算取值（<see cref="ThinkingStrengthKind.BudgetTokens"/> 时有效）</param>
public sealed record ThinkingRequest(ThinkingMode Mode, string? Level = null, int? BudgetTokens = null)
{
    /// <summary>关闭思考。</summary>
    public static ThinkingRequest Off { get; } = new(ThinkingMode.Disabled);

    /// <summary>是否处于"会输出思考过程"的状态。</summary>
    public bool IsThinkingOn => Mode != ThinkingMode.Disabled;
}

/// <summary>
/// 思考形态的声明式描述——厂商差异的<b>唯一载体</b>，对应 opencode 的
/// <c>ProviderTransform.variants()</c> + <c>CUSTOM_LOADERS</c> 的组合角色。
/// 只描述数据，不写继承体系（各厂商差异太大，继承难以优雅表达）。
/// </summary>
public sealed record ThinkingSpec
{
    /// <summary>注入形态。</summary>
    public ThinkingParamKind Kind { get; init; } = ThinkingParamKind.None;

    /// <summary>强度表达方式。</summary>
    public ThinkingStrengthKind Strength { get; init; } = ThinkingStrengthKind.None;

    /// <summary>
    /// 档位取值，按从低到高排列，直接作为 UI 下拉的选项顺序。
    /// 使用厂商原生字符串而非归一化枚举，省掉一层易错的映射表。
    /// </summary>
    public string[] EffortOrder { get; init; } = Array.Empty<string>();

    /// <summary>档位默认值（用户未选择时使用）。</summary>
    public string? EffortDefault { get; init; }

    /// <summary>预算型强度的最小值。</summary>
    public int? BudgetMin { get; init; }

    /// <summary>预算型强度的最大值。</summary>
    public int? BudgetMax { get; init; }

    /// <summary>预算型强度的默认值。</summary>
    public int? BudgetDefault { get; init; }

    /// <summary>
    /// 响应侧"思考过程"的候选字段名，按顺序尝试。
    /// 绝大多数厂商为 reasoning_content；OpenRouter 还可能是 reasoning 或 reasoning_details。
    /// </summary>
    public string[] ReasoningDeltaFields { get; init; } = new[] { "reasoning_content" };

    /// <summary>关闭思考时的取值（thinking:{type:?"disabled"}）。</summary>
    public string DisabledValue { get; init; } = "disabled";

    /// <summary>开启思考时的取值。</summary>
    public string EnabledValue { get; init; } = "enabled";

    /// <summary>自动态取值；为空表示该厂商不支持"自动"三态。</summary>
    public string? AutoValue { get; init; }

    /// <summary>
    /// 额外固定参数（原样并入请求体），用于承载个别厂商的附加开关，
    /// 例如智谱的 clear_thinking。这是"不改代码即可适配厂商怪癖"的逃生口。
    /// </summary>
    public IReadOnlyDictionary<string, object?>? ExtraParams { get; init; }

    /// <summary>
    /// 界面上显示给用户的预期说明。用于传达"这不是故障"的事实，
    /// 例如 OpenAI 的 chat/completions 通常不返回推理内容。
    /// </summary>
    public string? Note { get; init; }

    /// <summary>是否支持"自动"三态。</summary>
    [JsonIgnore]
    public bool SupportsAuto => !string.IsNullOrEmpty(AutoValue);

    /// <summary>是否需要显示思考相关的界面控件。</summary>
    [JsonIgnore]
    public bool IsEnabled => Kind != ThinkingParamKind.None;

    /// <summary>档位顺序中的默认档位（找不到时取最后一档，即最强）。</summary>
    public string ResolveDefaultLevel()
    {
        if (!string.IsNullOrEmpty(EffortDefault))
            return EffortDefault;
        return EffortOrder.Length > 0 ? EffortOrder[^1] : "high";
    }

    /// <summary>
    /// 把思考参数写入请求体（OpenAI 系形态专用）。
    /// <para>
    /// 对于 <see cref="ThinkingParamKind.AnthropicNative"/> 与 <see cref="ThinkingParamKind.GeminiNative"/>，
    /// 请求体结构与 OpenAI 完全不同，本方法不做任何事，由对应协议适配器自行处理。
    /// </para>
    /// </summary>
    public void ApplyTo(IDictionary<string, object?> body, ThinkingRequest request)
    {
        if (body == null || !IsEnabled) return;

        // 额外固定参数先写入，允许下面的标准注入覆盖它
        if (ExtraParams != null)
        {
            foreach (var kv in ExtraParams)
                body[kv.Key] = kv.Value;
        }

        switch (Kind)
        {
            case ThinkingParamKind.ThinkingType:
                body["thinking"] = new Dictionary<string, object?>
                {
                    ["type"] = ResolveTypeValue(request.Mode),
                };
                break;

            case ThinkingParamKind.EnableThinking:
                body["enable_thinking"] = request.IsThinkingOn;
                // 预算型形态（如通义千问）需要一并下发思考预算；关闭思考时预算无意义
                if (request.IsThinkingOn &&
                    Strength == ThinkingStrengthKind.BudgetTokens &&
                    request.BudgetTokens is int enableBudget)
                {
                    body["thinking_budget"] = enableBudget;
                }
                break;

            case ThinkingParamKind.ReasoningObject:
            {
                var reasoning = new Dictionary<string, object?>
                {
                    ["enabled"] = request.IsThinkingOn,
                };
                if (request.IsThinkingOn)
                {
                    // effort 与 max_tokens 二者只能选其一：调用方给了预算就用预算，否则用档位
                    if (request.BudgetTokens is int budget)
                        reasoning["max_tokens"] = budget;
                    else if (Strength != ThinkingStrengthKind.None)
                        reasoning["effort"] = request.Level ?? ResolveDefaultLevel();
                }
                body["reasoning"] = reasoning;
                break;
            }

            case ThinkingParamKind.EffortOnly:
                // 没有开关，只有档位；关闭时不下发任何字段（由模型决定）
                if (request.IsThinkingOn && Strength == ThinkingStrengthKind.Effort)
                    body["reasoning_effort"] = request.Level ?? ResolveDefaultLevel();
                break;

            case ThinkingParamKind.None:
            case ThinkingParamKind.AnthropicNative:
            case ThinkingParamKind.GeminiNative:
            default:
                break;
        }

        // 档位型但形态是 thinking:{type} 的厂商（如 DeepSeek）需要额外下发 reasoning_effort
        if (Kind == ThinkingParamKind.ThinkingType &&
            Strength == ThinkingStrengthKind.Effort &&
            request.IsThinkingOn)
        {
            body["reasoning_effort"] = request.Level ?? ResolveDefaultLevel();
        }
    }

    /// <summary>把三态开关映射为该厂商的开关取值字符串。</summary>
    public string ResolveTypeValue(ThinkingMode mode) => mode switch
    {
        ThinkingMode.Auto => SupportsAuto ? AutoValue! : EnabledValue,
        ThinkingMode.Enabled => EnabledValue,
        _ => DisabledValue,
    };
}

/// <summary>
/// 档位取值的显示名。界面保持中文风格，同时不改变下发给厂商的原生取值。
/// </summary>
public static class ThinkingLevelDisplay
{
    /// <summary>把厂商原生档位字符串转成中文显示名；未知取值原样返回。</summary>
    public static string NameOf(string? level) => level?.Trim().ToLowerInvariant() switch
    {
        "none" => "关闭",
        "minimal" => "最低",
        "low" => "低",
        "medium" => "中",
        "high" => "高",
        "xhigh" => "极高",
        "max" => "最高",
        null or "" => "",
        _ => level!,
    };
}
