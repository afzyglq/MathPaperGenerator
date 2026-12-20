namespace MathPaperGenerator.Services.Ai;

/// <summary>思考形态目录项：Id + 界面文案 + 形态定义。</summary>
/// <param name="Id">稳定 Id（配置文件里存这个值）</param>
/// <param name="DisplayName">界面显示名</param>
/// <param name="Description">界面说明</param>
/// <param name="Spec">形态定义</param>
public sealed record ThinkingSpecEntry(string Id, string DisplayName, string Description, ThinkingSpec Spec);

/// <summary>
/// 内置思考形态目录——厂商差异的集中落点，对应 opencode 的
/// <c>ProviderTransform.variants()</c> 与 <c>CUSTOM_LOADERS</c>。
/// <para>
/// 各条目的参数写法均按厂商官方文档核实，<b>命名按形态而非按厂商</b>，
/// 因此新增一家厂商通常只需在 <see cref="AiProviderRegistry"/> 里引用一个已有 Id，不必改代码。
/// </para>
/// </summary>
public static class AiThinkingSpecs
{
    /// <summary>不注入任何思考参数。</summary>
    public const string NoneId = "none";

    /// <summary>thinking:{type} + reasoning_effort —— DeepSeek。</summary>
    public const string ThinkingTypeEffortId = "thinking-type-effort";

    /// <summary>thinking:{type} 无强度档位 —— 智谱 GLM。</summary>
    public const string ThinkingTypeId = "thinking-type";

    /// <summary>thinking:{type}（含 auto 三态）—— 豆包 / 火山方舟。</summary>
    public const string ThinkingTypeAutoId = "thinking-type-auto";

    /// <summary>enable_thinking + thinking_budget —— 通义千问(DashScope 兼容)、SiliconFlow。</summary>
    public const string EnableThinkingBudgetId = "enable-thinking-budget";

    /// <summary>仅 reasoning_effort，无开关 —— OpenAI 系列。</summary>
    public const string OpenAiEffortId = "openai-effort";

    /// <summary>reasoning:{enabled/effort/max_tokens} 统一对象 —— OpenRouter。</summary>
    public const string OpenRouterReasoningId = "openrouter-reasoning";

    /// <summary>无需参数，思考由模型自身决定（响应带 reasoning_content）—— Kimi、MiniMax。</summary>
    public const string ModelDrivenId = "model-driven";

    /// <summary>Anthropic 原生 thinking:{type,budget_tokens}。</summary>
    public const string AnthropicNativeId = "anthropic-native";

    /// <summary>Gemini 原生 thinkingConfig。</summary>
    public const string GeminiNativeId = "gemini-native";

    private static readonly Dictionary<string, ThinkingSpecEntry> Map = BuildMap();

    /// <summary>全部形态（供"添加厂商"对话框生成下拉选项，新增形态无需改 UI 代码）。</summary>
    public static IReadOnlyList<ThinkingSpecEntry> All { get; } = Map.Values.ToList();

    /// <summary>按 Id 查找；未找到返回 null。</summary>
    public static ThinkingSpecEntry? Find(string? id)
        => !string.IsNullOrWhiteSpace(id) && Map.TryGetValue(id.Trim(), out var entry) ? entry : null;

    /// <summary>按 Id 取形态定义；未找到返回"不注入参数"的形态，保证调用方无需判空。</summary>
    public static ThinkingSpec GetOrDefault(string? id)
        => Find(id)?.Spec ?? Map[NoneId].Spec;

    private static Dictionary<string, ThinkingSpecEntry> BuildMap()
    {
        var entries = new[]
        {
            new ThinkingSpecEntry(
                NoneId,
                "标准 OpenAI 协议",
                "不附加任何思考参数，请求体只包含标准字段",
                new ThinkingSpec { Kind = ThinkingParamKind.None }),

            new ThinkingSpecEntry(
                ThinkingTypeEffortId,
                "DeepSeek 风格",
                "thinking:{type:enabled|disabled} + reasoning_effort(low/medium/high/max)",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.ThinkingType,
                    Strength = ThinkingStrengthKind.Effort,
                    EffortOrder = new[] { "low", "medium", "high", "max" },
                    EffortDefault = "high",
                    ReasoningDeltaFields = new[] { "reasoning_content" },
                }),

            new ThinkingSpecEntry(
                ThinkingTypeId,
                "智谱 GLM 风格",
                "thinking:{type:enabled|disabled}，无强度档位",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.ThinkingType,
                    Strength = ThinkingStrengthKind.None,
                    ReasoningDeltaFields = new[] { "reasoning_content" },
                    Note = "GLM-5.3 等型号强制思考、不可关闭；GLM-4.6 为混合思考（自动开启）",
                }),

            new ThinkingSpecEntry(
                ThinkingTypeAutoId,
                "豆包风格",
                "thinking:{type:enabled|disabled|auto}，支持\"自动\"三态",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.ThinkingType,
                    Strength = ThinkingStrengthKind.None,
                    ReasoningDeltaFields = new[] { "reasoning_content" },
                    AutoValue = "auto",
                    Note = "复杂问题建议开启，简单问题可用\"自动\"或关闭以减少等待",
                }),

            new ThinkingSpecEntry(
                EnableThinkingBudgetId,
                "enable_thinking + 预算",
                "enable_thinking:true|false + thinking_budget(1~32768)",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.EnableThinking,
                    Strength = ThinkingStrengthKind.BudgetTokens,
                    BudgetMin = 1,
                    BudgetMax = 32768,
                    BudgetDefault = 4000,
                    ReasoningDeltaFields = new[] { "reasoning_content" },
                    Note = "该系列使用 token 预算而非强度档位；开启思考会显著增加耗时与花费",
                }),

            new ThinkingSpecEntry(
                OpenAiEffortId,
                "OpenAI 风格（仅强度）",
                "仅下发 reasoning_effort(minimal/low/medium/high)，开关由模型自身决定",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.EffortOnly,
                    Strength = ThinkingStrengthKind.Effort,
                    EffortOrder = new[] { "minimal", "low", "medium", "high" },
                    EffortDefault = "medium",
                    ReasoningDeltaFields = new[] { "reasoning_content", "reasoning" },
                    Note = "OpenAI 的对话接口通常不返回推理内容，界面只会显示最终答案，属正常现象",
                }),

            new ThinkingSpecEntry(
                OpenRouterReasoningId,
                "OpenRouter 统一推理",
                "reasoning:{enabled, effort|max_tokens} 统一抹平各厂商差异",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.ReasoningObject,
                    Strength = ThinkingStrengthKind.Effort,
                    EffortOrder = new[] { "none", "minimal", "low", "medium", "high", "xhigh", "max" },
                    EffortDefault = "medium",
                    ReasoningDeltaFields = new[] { "reasoning", "reasoning_content", "reasoning_details" },
                }),

            new ThinkingSpecEntry(
                ModelDrivenId,
                "由模型自身决定",
                "不下发任何思考参数，思考能力由所选模型决定（响应可能带 reasoning_content）",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.None,
                    Strength = ThinkingStrengthKind.None,
                    ReasoningDeltaFields = new[] { "reasoning_content" },
                    Note = "思考与否取决于所选模型（如带 thinking 后缀的型号），无法通过参数开关",
                }),

            new ThinkingSpecEntry(
                AnthropicNativeId,
                "Anthropic 原生思考",
                "thinking:{type:enabled, budget_tokens:N}，需满足 max_tokens > 预算",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.AnthropicNative,
                    Strength = ThinkingStrengthKind.BudgetTokens,
                    BudgetMin = 1024,
                    BudgetMax = 32000,
                    BudgetDefault = 16000,
                    ReasoningDeltaFields = Array.Empty<string>(),
                    Note = "思考预算会占用输出额度；较新的 Claude 型号已调整该接口，失败时会自动提示",
                }),

            new ThinkingSpecEntry(
                GeminiNativeId,
                "Gemini 原生思考",
                "generationConfig.thinkingConfig（thinkingBudget 或 thinkingLevel）",
                new ThinkingSpec
                {
                    Kind = ThinkingParamKind.GeminiNative,
                    Strength = ThinkingStrengthKind.BudgetTokens,
                    BudgetMin = 0,
                    BudgetMax = 32768,
                    BudgetDefault = 8192,
                    ReasoningDeltaFields = Array.Empty<string>(),
                    Note = "2.5 系列使用思考预算，3.0 及以上使用思考等级，二者互斥",
                }),
        };

        return entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
    }
}
