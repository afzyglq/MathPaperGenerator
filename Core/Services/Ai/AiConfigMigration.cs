using System.Text.Json.Serialization;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 旧版配置里的"一个模型 = 一条配置"条目。
/// <para>
/// 仅用于读取历史 <c>ai_settings.json</c>，<b>不再写入</b>。
/// 字段名必须与旧文件保持一致，否则老用户配置读不出来。
/// </para>
/// </summary>
public class LegacyAiModel
{
    /// <summary>唯一标识。</summary>
    public string Id { get; set; } = "";

    /// <summary>显示名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>OpenAI 兼容的 /chat/completions 端点。</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>API Key（落盘时为 DPAPI 密文）。</summary>
    [JsonConverter(typeof(ProtectedStringConverter))]
    public string ApiKey { get; set; } = "";

    /// <summary>模型 ID。</summary>
    public string Model { get; set; } = "";

    /// <summary>旧版思考风格标识："deepseek" 或 ""。</summary>
    public string ThinkingStyle { get; set; } = "";

    /// <summary>说明文字。</summary>
    public string Description { get; set; } = "";
}

/// <summary>旧版配置文件结构（仅用于迁移读取）。</summary>
public class LegacyAiSettingsFile
{
    /// <summary>旧版模型列表。</summary>
    public List<LegacyAiModel>? Models { get; set; }

    /// <summary>旧版选中的模型 Id。</summary>
    public string? SelectedModelId { get; set; }
}

/// <summary>
/// 配置结构迁移：把旧版"一个模型一条配置（各带一份密钥）"
/// 升格为"一个厂商一条配置（一份密钥）+ 其下模型子项"。
/// <para>
/// 设计要点：
/// <list type="bullet">
/// <item>分组键为「推断出的厂商 Id + 归一化端点 + 密钥」。
/// 把密钥计入分组键，是为了避免同一端点下存在两个不同账号时丢掉其中一份密钥（数据不可恢复）。</item>
/// <item>迁移出来的模型一律记入厂商的"手工模型"清单，
/// 保证升级后用户原来的模型一个都不会消失，即使之后重新拉取在线清单也不会被覆盖。</item>
/// <item>纯函数、不碰文件，便于单元测试覆盖各种历史形态。</item>
/// </list>
/// </para>
/// </summary>
public static class AiConfigMigration
{
    /// <summary>旧版中表示"DeepSeek 风格思考参数"的标识。</summary>
    public const string LegacyDeepSeekStyle = "deepseek";

    /// <summary>
    /// 执行迁移。传入空列表时返回空配置（不抛异常）。
    /// </summary>
    /// <param name="legacyModels">旧版模型列表</param>
    /// <param name="legacySelectedModelId">旧版选中的模型 Id</param>
    public static AiSettings FromLegacy(
        IReadOnlyList<LegacyAiModel>? legacyModels,
        string? legacySelectedModelId)
    {
        var settings = new AiSettings();
        if (legacyModels == null || legacyModels.Count == 0)
            return settings;

        var groups = new List<Group>();
        var index = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);

        foreach (var model in legacyModels)
        {
            if (model == null) continue;

            var endpoint = NormalizeEndpoint(model.Endpoint);
            var registry = AiProviderRegistry.FindByEndpoint(endpoint);
            var registryId = registry?.Id ?? "";
            var groupKey = $"{registryId}|{endpoint}|{model.ApiKey}";

            if (!index.TryGetValue(groupKey, out var group))
            {
                group = new Group
                {
                    Registry = registry,
                    RegistryId = registryId,
                    Endpoint = endpoint,
                    ApiKey = model.ApiKey,
                };
                index[groupKey] = group;
                groups.Add(group);
            }

            if (string.IsNullOrWhiteSpace(group.Name))
                group.Name = model.Name;

            if (string.IsNullOrWhiteSpace(group.Description))
                group.Description = model.Description;

            // 同厂商多条配置时，思考风格以出现过的"最强"形态为准（deepseek 优先）
            if (group.ThinkingStyle.Length == 0 ||
                model.ThinkingStyle == LegacyDeepSeekStyle)
            {
                group.ThinkingStyle = model.ThinkingStyle;
            }

            if (group.ProviderId.Length == 0 && !string.IsNullOrWhiteSpace(model.Id))
                group.ProviderId = model.Id;

            if (!string.IsNullOrWhiteSpace(model.Model))
                group.Models.Add(model.Model);

            group.LegacyModels.Add(model);
        }

        foreach (var group in groups)
        {
            if (group.Models.Count == 0 && string.IsNullOrWhiteSpace(group.Endpoint))
                continue; // 完全没有可用信息的条目直接跳过

            settings.Providers.Add(BuildProvider(group));
        }

        // 旧版选中的模型 → 新版（厂商, 模型）二元选择
        if (!string.IsNullOrWhiteSpace(legacySelectedModelId))
        {
            foreach (var group in groups)
            {
                if (!group.LegacyModels.Any(m =>
                        string.Equals(m.Id, legacySelectedModelId, StringComparison.Ordinal)))
                {
                    continue;
                }

                var provider = settings.Providers.FirstOrDefault(p => p.Id == group.ProviderId);
                if (provider == null) continue;

                settings.SelectedProviderId = provider.Id;
                settings.SelectedModelId = ResolveSelectedModel(group, legacySelectedModelId);
                break;
            }
        }

        return settings;
    }

    /// <summary>取出旧选中条目对应的模型 Id。</summary>
    private static string? ResolveSelectedModel(Group group, string legacySelectedModelId)
    {
        foreach (var model in group.LegacyModels)
        {
            if (string.Equals(model.Id, legacySelectedModelId, StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(model.Model))
            {
                return model.Model;
            }
        }
        return group.Models.Count > 0 ? group.Models[0] : null;
    }

    /// <summary>把分组结果组装为一条厂商配置。</summary>
    private static SavedProvider BuildProvider(Group group)
    {
        var registry = group.Registry;

        return new SavedProvider
        {
            Id = group.ProviderId.Length > 0 ? group.ProviderId : Guid.NewGuid().ToString("N"),
            Name = FirstNonEmpty(group.Name, registry?.DisplayName, "未命名厂商")!,
            RegistryId = group.RegistryId,
            Protocol = FirstNonEmpty(registry?.Protocol, AiProtocolCapabilities.OpenAiCompatId)!,
            Endpoint = FirstNonEmpty(group.Endpoint, registry?.Endpoint, "")!,
            ApiKey = group.ApiKey,
            ThinkingSpecId = ResolveThinkingSpecId(group.ThinkingStyle, registry),
            Description = FirstNonEmpty(registry?.Description, group.Description, "")!,
            EnabledModels = Distinct(group.Models),
            ManualModels = group.Models
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .Select(id => new ModelInfo
                {
                    Id = id,
                    Source = ModelListSource.Manual,
                    IsUserAdded = true,
                })
                .ToList(),
        };
    }

    /// <summary>
    /// 决定厂商的思考形态：
    /// 旧版显式标了 "deepseek" 就用 DeepSeek 形态；否则按端点推断出的厂商默认形态走；
    /// 推断不出厂商时保持"不注入参数"，避免向不认识这些字段的中转服务发送思考参数。
    /// </summary>
    private static string ResolveThinkingSpecId(string? legacyThinkingStyle, AiProviderDescriptor? registry)
    {
        if (string.Equals(legacyThinkingStyle, LegacyDeepSeekStyle, StringComparison.OrdinalIgnoreCase))
            return AiThinkingSpecs.ThinkingTypeEffortId;

        if (registry != null && !string.IsNullOrWhiteSpace(registry.ThinkingSpecId))
            return registry.ThinkingSpecId!;

        return AiThinkingSpecs.NoneId;
    }

    /// <summary>归一化端点：去首尾空白与结尾斜杠，便于把历史配置归到同一厂商。</summary>
    public static string NormalizeEndpoint(string? endpoint)
        => string.IsNullOrWhiteSpace(endpoint) ? "" : endpoint.Trim().TrimEnd('/');

    private static List<string> Distinct(IEnumerable<string> values)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var v in values)
        {
            if (string.IsNullOrWhiteSpace(v)) continue;
            if (seen.Add(v)) result.Add(v);
        }

        return result;
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c)) return c;
        }
        return null;
    }

    /// <summary>迁移过程中的临时分组。</summary>
    private sealed class Group
    {
        public AiProviderDescriptor? Registry { get; init; }
        public string RegistryId { get; init; } = "";
        public string Endpoint { get; init; } = "";
        public string ApiKey { get; init; } = "";
        public string ProviderId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string ThinkingStyle { get; set; } = "";
        public List<string> Models { get; } = new();
        public List<LegacyAiModel> LegacyModels { get; } = new();
    }
}
