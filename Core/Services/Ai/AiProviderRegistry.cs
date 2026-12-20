using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MathPaperGenerator.Services.Ai;

/// <summary>加载用户自定义厂商配置时发现的问题（供界面提示，不影响程序运行）。</summary>
/// <param name="ProviderId">出问题的条目 Id（可能为空）</param>
/// <param name="Reason">中文原因</param>
public sealed record ProviderConfigIssue(string ProviderId, string Reason);

/// <summary>
/// 厂商注册表：内置定义 + 用户 JSON 覆盖合并 + 端点归属推断。
/// <para>
/// 对应 opencode 的 <c>provider.ts</c> 注册表与 <c>Provider.Info.source</c> 语义：
/// 内置条目为默认值，用户可在
/// <c>%LOCALAPPDATA%\MathPaperGenerator\ai_providers.json</c> 里覆盖或新增厂商，
/// <b>调参无需重新编译发版</b>。
/// </para>
/// <para>
/// 健壮性约定：单个条目非法只丢弃该条目并记录原因，
/// 绝不让一条坏数据导致整个注册表不可用。
/// </para>
/// </summary>
public static class AiProviderRegistry
{
    /// <summary>Id 允许的字符集：小写字母数字开头，可含 . _ -</summary>
    private static readonly Regex IdPattern = new(@"^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions UserJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    private static readonly object Gate = new();
    private static IReadOnlyList<AiProviderDescriptor>? _merged;
    private static IReadOnlyList<ProviderConfigIssue> _issues = Array.Empty<ProviderConfigIssue>();

    /// <summary>用户自定义厂商配置文件路径。</summary>
    public static string UserConfigPath { get; } = Path.Combine(
        AppPaths.LocalApplicationData,
        "MathPaperGenerator",
        "ai_providers.json");

    /// <summary>加载用户配置时发现的问题（空表示无问题）。</summary>
    public static IReadOnlyList<ProviderConfigIssue> LastLoadIssues
    {
        get { EnsureLoaded(); return _issues; }
    }

    /// <summary>合并后的完整厂商列表（内置 + 用户覆盖/新增）。</summary>
    public static IReadOnlyList<AiProviderDescriptor> All
    {
        get { EnsureLoaded(); return _merged!; }
    }

    /// <summary>仅内置厂商列表。</summary>
    public static IReadOnlyList<AiProviderDescriptor> BuiltIn { get; } = BuildBuiltIn();

    /// <summary>按 Id 查找厂商（不区分大小写）；未找到返回 null。</summary>
    public static AiProviderDescriptor? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        EnsureLoaded();

        foreach (var p in _merged!)
        {
            if (string.Equals(p.Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
                return p;
        }
        return null;
    }

    /// <summary>
    /// 按端点推断所属厂商（用于读取没有记录厂商 Id 的历史配置）。
    /// <para>
    /// 三级匹配，从精确到宽松：
    /// <list type="number">
    /// <item>完整端点一致——同一主机下可能同时存在兼容端点与原生端点
    /// （例如 Gemini 的 /v1beta/openai/chat/completions 与 /v1beta/models），
    /// 只有整串比较才能区分；</item>
    /// <item>主机名一致；</item>
    /// <item>别名子串匹配——兜底，可能误判，所以放在最后。</item>
    /// </list>
    /// </para>
    /// </summary>
    public static AiProviderDescriptor? FindByEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return null;
        EnsureLoaded();

        var normalized = AiConfigMigration.NormalizeEndpoint(endpoint);

        // 第一轮：完整端点一致
        foreach (var p in _merged!)
        {
            if (string.IsNullOrWhiteSpace(p.Endpoint)) continue;
            if (string.Equals(AiConfigMigration.NormalizeEndpoint(p.Endpoint), normalized,
                    StringComparison.OrdinalIgnoreCase))
            {
                return p;
            }
        }

        // 第二轮：主机名一致
        if (Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
        {
            foreach (var p in _merged!)
            {
                if (string.IsNullOrWhiteSpace(p.Endpoint)) continue;
                if (!Uri.TryCreate(p.Endpoint, UriKind.Absolute, out var self)) continue;
                if (string.Equals(self.Host, uri.Host, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
        }

        // 第三轮：别名子串匹配
        foreach (var p in _merged!)
        {
            if (p.MatchesEndpoint(endpoint))
                return p;
        }

        return null;
    }

    /// <summary>清空缓存，下次访问时重新从磁盘加载用户配置。</summary>
    public static void Reload()
    {
        lock (Gate)
        {
            _merged = null;
            _issues = Array.Empty<ProviderConfigIssue>();
        }
    }

    private static void EnsureLoaded()
    {
        if (_merged != null) return;

        lock (Gate)
        {
            if (_merged != null) return;
            var issues = new List<ProviderConfigIssue>();
            _merged = Merge(BuiltIn, LoadUserOverrides(issues), issues);
            _issues = issues;
        }
    }

    /// <summary>读取并校验用户自定义配置文件；文件不存在或整体损坏时返回空列表。</summary>
    private static List<AiProviderDescriptor> LoadUserOverrides(List<ProviderConfigIssue> issues)
    {
        var result = new List<AiProviderDescriptor>();

        try
        {
            if (!File.Exists(UserConfigPath))
                return result;

            var json = File.ReadAllText(UserConfigPath);
            if (string.IsNullOrWhiteSpace(json))
                return result;

            var wrapper = JsonSerializer.Deserialize<UserProviderConfigFile>(json, UserJsonOptions);
            if (wrapper?.Providers == null)
                return result;

            foreach (var raw in wrapper.Providers)
            {
                if (TryValidateUserEntry(raw, issues))
                    result.Add(raw);
            }
        }
        catch (Exception ex)
        {
            // 整个文件解析失败：不影响内置厂商可用性，只记录原因
            issues.Add(new ProviderConfigIssue("", $"用户厂商配置读取失败：{ex.Message}"));
        }

        return result;
    }

    /// <summary>逐条校验用户提供的厂商定义；非法即丢弃并记录原因。</summary>
    private static bool TryValidateUserEntry(AiProviderDescriptor entry, List<ProviderConfigIssue> issues)
    {
        var id = entry.Id?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(id))
        {
            issues.Add(new ProviderConfigIssue("", "缺少 id 字段，已忽略该条目"));
            return false;
        }

        if (!IdPattern.IsMatch(id))
        {
            issues.Add(new ProviderConfigIssue(id, "id 只能使用小写字母、数字与 . _ - ，且需以字母或数字开头，已忽略"));
            return false;
        }

        entry.Id = id;

        if (!string.IsNullOrWhiteSpace(entry.Protocol) &&
            !AiProtocolCapabilities.TryParseProtocol(entry.Protocol, out _))
        {
            issues.Add(new ProviderConfigIssue(id, $"protocol 取值 \"{entry.Protocol}\" 无法识别，已忽略该条目"));
            return false;
        }

        if (!string.IsNullOrWhiteSpace(entry.ThinkingSpecId) &&
            AiThinkingSpecs.Find(entry.ThinkingSpecId) == null)
        {
            issues.Add(new ProviderConfigIssue(id, $"thinkingSpecId 取值 \"{entry.ThinkingSpecId}\" 不存在，已忽略该条目"));
            return false;
        }

        if (!string.IsNullOrWhiteSpace(entry.Endpoint) &&
            !EndpointSecurity.TryValidate(entry.Endpoint, out var endpointError))
        {
            issues.Add(new ProviderConfigIssue(id, $"endpoint 不合法：{endpointError}，已忽略该条目"));
            return false;
        }

        if (!string.IsNullOrWhiteSpace(entry.ModelListUrl) &&
            !EndpointSecurity.TryValidate(entry.ModelListUrl, out var listError))
        {
            issues.Add(new ProviderConfigIssue(id, $"modelListUrl 不合法：{listError}，已忽略该条目"));
            return false;
        }

        // 新增厂商（内置没有同 Id 条目）必须有端点，否则配置出来也无法使用
        var isOverride = BuiltIn.Any(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
        if (!isOverride && string.IsNullOrWhiteSpace(entry.Endpoint))
        {
            issues.Add(new ProviderConfigIssue(id, "新增厂商必须提供 endpoint，已忽略该条目"));
            return false;
        }

        // 修正枚举值合法性
        entry.Protocol = entry.ProtocolKind.ToId();
        return true;
    }

    /// <summary>把用户条目合并进内置列表：同 Id 覆盖（未填字段沿用内置），新 Id 追加。</summary>
    private static IReadOnlyList<AiProviderDescriptor> Merge(
        IReadOnlyList<AiProviderDescriptor> builtIn,
        List<AiProviderDescriptor> overrides,
        List<ProviderConfigIssue> issues)
    {
        var merged = new List<AiProviderDescriptor>(builtIn.Count + overrides.Count);
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var b in builtIn)
        {
            index[b.Id] = merged.Count;
            merged.Add(b);
        }

        foreach (var user in overrides)
        {
            if (index.TryGetValue(user.Id, out var pos))
            {
                merged[pos] = MergeOne(merged[pos], user);
            }
            else
            {
                user.Source = AiProviderSource.Custom;
                index[user.Id] = merged.Count;
                merged.Add(user);
            }
        }

        return merged;
    }

    /// <summary>把用户条目覆盖到内置条目上：用户填了（非 null、列表非空）就用用户的，否则沿用内置。</summary>
    private static AiProviderDescriptor MergeOne(AiProviderDescriptor origin, AiProviderDescriptor user)
    {
        return new AiProviderDescriptor
        {
            Id = origin.Id,
            Source = AiProviderSource.UserConfig,
            Name = Pick(user.Name, origin.Name),
            Protocol = Pick(user.Protocol, origin.Protocol),
            Endpoint = Pick(user.Endpoint, origin.Endpoint),
            ThinkingSpecId = Pick(user.ThinkingSpecId, origin.ThinkingSpecId),
            ApiKeyUrl = Pick(user.ApiKeyUrl, origin.ApiKeyUrl),
            Description = Pick(user.Description, origin.Description),
            DefaultModel = Pick(user.DefaultModel, origin.DefaultModel),
            ModelListUrl = Pick(user.ModelListUrl, origin.ModelListUrl),
            SuggestedModels = user.SuggestedModels.Count > 0 ? user.SuggestedModels : origin.SuggestedModels,
            Aliases = user.Aliases.Count > 0 ? user.Aliases : origin.Aliases,
            // 布尔型无法区分"未提供"与"显式 false"，采用"用户为 true 即覆盖"的保守策略
            SupportsModelList = user.SupportsModelList || origin.SupportsModelList,
        };
    }

    private static string? Pick(string? user, string? origin)
        => string.IsNullOrWhiteSpace(user) ? origin : user;

    /// <summary>用户配置文件的外层结构（用对象包裹而非裸数组，便于后续增加字段）。</summary>
    private sealed class UserProviderConfigFile
    {
        public List<AiProviderDescriptor>? Providers { get; set; }
    }

    /// <summary>
    /// 内置厂商定义。端点与参数写法均按厂商官方文档核实；
    /// <see cref="AiProviderDescriptor.SuggestedModels"/> 仅作为实时探测失败时的回退清单，
    /// 会在界面上明确标注为"来自内置目录，非实时"。
    /// </summary>
    private static IReadOnlyList<AiProviderDescriptor> BuildBuiltIn() => new List<AiProviderDescriptor>
    {
        new()
        {
            Id = "deepseek",
            Name = "DeepSeek",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://api.deepseek.com/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.ThinkingTypeEffortId,
            ApiKeyUrl = "https://platform.deepseek.com/api_keys",
            Description = "国产旗舰，性价比高。支持 thinking 开关与 reasoning_effort 强度档位",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "deepseek-chat", "deepseek-reasoner" },
            Aliases = new List<string> { "api.deepseek.com", "deepseek.com" },
        },
        new()
        {
            Id = "qwen",
            Name = "通义千问 (Qwen)",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.EnableThinkingBudgetId,
            ApiKeyUrl = "https://bailian.console.aliyun.com/?apiKey=1",
            Description = "阿里云百炼 OpenAI 兼容模式。用 enable_thinking 开关 + thinking_budget 预算控制思考",
            // 官方「OpenAI 兼容-Chat」文档只覆盖 chat/completions，未提及 /models；
            // 因此标记为可尝试，失败会自动回退到内置清单。
            SupportsModelList = true,
            SuggestedModels = new List<string> { "qwen-max", "qwen-plus", "qwen-turbo" },
            Aliases = new List<string> { "dashscope.aliyuncs.com", "dashscope", "maas.aliyuncs.com" },
        },
        new()
        {
            Id = "doubao",
            Name = "豆包 (火山方舟)",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://ark.cn-beijing.volces.com/api/v3/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.ThinkingTypeAutoId,
            ApiKeyUrl = "https://console.volcengine.com/ark/region:ark+cn-beijing/apikey",
            Description = "字节跳动火山方舟。thinking 支持 开启/关闭/自动 三态；模型需填具体的接入点 ID",
            // 方舟的模型清单属于需 AK/SK 签名的 OpenAPI（ListModelActivations），
            // 无法用 API Key 调用，因此直接走内置清单 + 手填，不做无谓的网络往返。
            SupportsModelList = false,
            SuggestedModels = new List<string>(),
            Aliases = new List<string> { "volces.com", "ark.cn-beijing", "volcengine" },
        },
        new()
        {
            Id = "kimi",
            Name = "Kimi (月之暗面)",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://api.moonshot.cn/v1/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.ModelDrivenId,
            ApiKeyUrl = "https://platform.moonshot.cn/console/api-keys",
            Description = "长文本能力强。官方建议调用前先查询模型清单，可直接拉到上下文长度与思考能力标记",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "moonshot-v1-8k", "moonshot-v1-32k", "moonshot-v1-128k" },
            Aliases = new List<string> { "api.moonshot.cn", "moonshot" },
        },
        new()
        {
            Id = "glm",
            Name = "智谱 GLM",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://open.bigmodel.cn/api/paas/v4/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.ThinkingTypeId,
            ApiKeyUrl = "https://open.bigmodel.cn/usercenter/apikeys",
            Description = "国产旗舰。thinking:{type} 开关；部分型号（如 GLM-5.3）强制思考不可关闭",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "glm-4-plus", "glm-4-flash" },
            Aliases = new List<string> { "bigmodel.cn", "zhipu" },
        },
        new()
        {
            Id = "minimax",
            Name = "MiniMax",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://api.minimaxi.com/v1/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.ModelDrivenId,
            ApiKeyUrl = "https://platform.minimaxi.com/user-center/basic-information/interface-key",
            Description = "多模态大模型。思考能力随所选模型而定",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "MiniMax-Text-01" },
            Aliases = new List<string> { "minimaxi.com", "minimax" },
        },
        new()
        {
            Id = "openai",
            Name = "OpenAI",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://api.openai.com/v1/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.OpenAiEffortId,
            ApiKeyUrl = "https://platform.openai.com/api-keys",
            Description = "行业标杆。推理强度用 reasoning_effort；对话接口通常不返回推理内容",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "gpt-4o", "gpt-4o-mini", "gpt-4.1" },
            Aliases = new List<string> { "api.openai.com", "openai.com" },
        },
        new()
        {
            Id = "openrouter",
            Name = "OpenRouter",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://openrouter.ai/api/v1/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.OpenRouterReasoningId,
            ApiKeyUrl = "https://openrouter.ai/keys",
            Description = "聚合平台，一个密钥调用上百种模型。用统一的 reasoning 对象抹平各家推理参数差异",
            SupportsModelList = true,
            SuggestedModels = new List<string>(),
            Aliases = new List<string> { "openrouter.ai", "openrouter" },
        },
        new()
        {
            Id = "siliconflow",
            Name = "SiliconFlow",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://api.siliconflow.cn/v1/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.EnableThinkingBudgetId,
            ApiKeyUrl = "https://cloud.siliconflow.cn/account/ak",
            Description = "开源模型聚合平台。思考参数与通义千问一致（enable_thinking + thinking_budget）",
            SupportsModelList = true,
            SuggestedModels = new List<string>(),
            Aliases = new List<string> { "siliconflow" },
        },
        new()
        {
            Id = "anthropic",
            Name = "Anthropic Claude（原生）",
            Protocol = AiProtocolCapabilities.AnthropicId,
            Endpoint = "https://api.anthropic.com/v1/messages",
            ThinkingSpecId = AiThinkingSpecs.AnthropicNativeId,
            ApiKeyUrl = "https://console.anthropic.com/settings/keys",
            Description = "Anthropic 官方原生接口。用 thinking.budget_tokens 控制思考预算，max_tokens 会自动收敛到预算之上",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "claude-sonnet-4-20250514", "claude-3-5-sonnet-latest" },
            Aliases = new List<string> { "api.anthropic.com", "anthropic" },
        },
        new()
        {
            Id = "anthropic-compat",
            Name = "Anthropic Claude（兼容层）",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://api.anthropic.com/v1/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.NoneId,
            ApiKeyUrl = "https://console.anthropic.com/settings/keys",
            Description = "Anthropic 的 OpenAI 兼容端点。原生接口不可用时的备选方案",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "claude-sonnet-4-20250514", "claude-3-5-sonnet-latest" },
            Aliases = new List<string>(),
        },
        new()
        {
            Id = "gemini",
            Name = "Google Gemini（原生）",
            Protocol = AiProtocolCapabilities.GeminiId,
            Endpoint = "https://generativelanguage.googleapis.com/v1beta/models",
            ThinkingSpecId = AiThinkingSpecs.GeminiNativeId,
            ApiKeyUrl = "https://aistudio.google.com/apikey",
            Description = "Google 官方原生接口。思考预算与思考等级按模型代际自动选择",
            SupportsModelList = true,
            SuggestedModels = new List<string> { "gemini-2.5-flash", "gemini-2.5-pro" },
            Aliases = new List<string> { "generativelanguage.googleapis.com" },
        },
        new()
        {
            Id = "gemini-compat",
            Name = "Google Gemini（兼容层）",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
            ThinkingSpecId = AiThinkingSpecs.NoneId,
            ApiKeyUrl = "https://aistudio.google.com/apikey",
            Description = "Google Gemini 的 OpenAI 兼容端点。原生接口不可用时的备选方案",
            SupportsModelList = false,
            SuggestedModels = new List<string> { "gemini-2.5-flash", "gemini-2.5-pro" },
            Aliases = new List<string>(),
        },
        new()
        {
            Id = "custom",
            Name = "自定义",
            Protocol = AiProtocolCapabilities.OpenAiCompatId,
            Endpoint = "",
            ThinkingSpecId = AiThinkingSpecs.NoneId,
            ApiKeyUrl = "",
            Description = "完全手动填写任意 OpenAI 兼容端点（也支持本地 Ollama / llama.cpp 等内网服务）",
            SupportsModelList = true,
            SuggestedModels = new List<string>(),
            Aliases = new List<string>(),
        },
    };
}
