using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MathPaperGenerator.Services.Ai;

namespace MathPaperGenerator.Services;

/// <summary>
/// API Key 的 JSON 转换器：落盘前用 Windows DPAPI（当前用户作用域）加密，
/// 读取时自动解密。兼容旧版明文配置（无前缀则按明文处理），
/// 以便升级后用户无需重新填写。
/// 加密失败时抛出异常让上层放弃本次落盘——绝不能把明文写进磁盘，
/// 也不能静默写空值把手里的密钥抹掉。
/// </summary>
internal sealed class ProtectedStringConverter : JsonConverter<string>
{
    private const string EncPrefix = "dpapi:";

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString() ?? "";
        if (!value.StartsWith(EncPrefix, StringComparison.Ordinal))
            return value; // 旧版明文配置，直接沿用

        try
        {
            var encrypted = Convert.FromBase64String(value[EncPrefix.Length..]);
            var plain = AiSecretProtection.Require().Unprotect(encrypted);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            // 换了用户/机器导致无法解密：返回空，让用户重新填写，避免抛异常中断加载
            return "";
        }
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (string.IsNullOrEmpty(value))
        {
            writer.WriteStringValue("");
            return;
        }

        try
        {
            var encrypted = AiSecretProtection.Require().Protect(
                Encoding.UTF8.GetBytes(value));
            writer.WriteStringValue(EncPrefix + Convert.ToBase64String(encrypted));
        }
        catch (Exception ex)
        {
            // 加密失败时绝不能写入空值——那会把手里的 API Key 静默抹掉，
            // 表现为"下次启动 AI 用不了、提示未填写 API Key"。
            // 这里抛出异常，让 AiSettingsService.Save() 整体放弃本次落盘，
            // 磁盘上原有的（可用）配置保持不变。
            throw new InvalidOperationException(
                "无法加密 API Key（DPAPI 不可用），已放弃本次配置写入以保护现有密钥", ex);
        }
    }
}

/// <summary>
/// 已保存的服务商配置：<b>一条配置 = 一个服务商</b>，包含接口地址、协议与<b>一份</b>密钥；
/// 其下挂多个模型，密钥只需填一次。
/// <para>
/// 与旧版（一个模型一条配置、各自带密钥）的区别，是本次重构的核心：
/// 对齐 opencode 的"厂商凭据 + 模型清单"模型。
/// </para>
/// </summary>
public class SavedProvider
{
    /// <summary>唯一标识（GUID，无连字符）。</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>显示名称（用户可改）。</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// 关联的内置厂商注册表条目 Id（如 deepseek / qwen / custom）。
    /// 为空表示是用户新增的自定义厂商。用于取默认协议、思考形态与建议模型清单。
    /// </summary>
    public string RegistryId { get; set; } = "";

    /// <summary>协议形态 Id：openai-compat / anthropic / gemini。</summary>
    public string Protocol { get; set; } = AiProtocolCapabilities.OpenAiCompatId;

    /// <summary>聊天端点（完整 URL）。</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>API Key（落盘时由 <see cref="ProtectedStringConverter"/> 用 DPAPI 加密）。</summary>
    [JsonConverter(typeof(ProtectedStringConverter))]
    public string ApiKey { get; set; } = "";

    /// <summary>思考形态 Id（见 <see cref="AiThinkingSpecs"/>）。</summary>
    public string ThinkingSpecId { get; set; } = AiThinkingSpecs.NoneId;

    /// <summary>说明文字。</summary>
    public string? Description { get; set; }

    /// <summary>
    /// 已勾选启用的模型 Id，顺序即界面顺序。只有这里列出的模型才会出现在对话页的模型下拉中。
    /// </summary>
    public List<string> EnabledModels { get; set; } = new();

    /// <summary>
    /// 用户手工添加的模型（携带手填的能力信息）。
    /// 独立于 <see cref="Discovered"/> 存放，保证刷新在线清单时不会把手填模型冲掉。
    /// </summary>
    public List<ModelInfo> ManualModels { get; set; } = new();

    /// <summary>最近一次模型清单探测/目录回退的结果缓存。</summary>
    public ModelListCache? Discovered { get; set; }

    /// <summary>解析后的协议枚举。</summary>
    [JsonIgnore]
    public AiProtocolKind ProtocolKind => AiProtocolCapabilities.ParseProtocol(Protocol);

    /// <summary>用于展示的名称（缺失时退回注册表名称或"未命名服务商"）。</summary>
    [JsonIgnore]
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name
        : AiProviderRegistry.Find(RegistryId)?.DisplayName ?? "未命名服务商";
}

/// <summary>所有已保存的服务商 + 当前选择。</summary>
public class AiSettings
{
    /// <summary>已保存的服务商列表。</summary>
    public List<SavedProvider> Providers { get; set; } = new();

    /// <summary>当前选中的服务商 Id（null 表示未选中）。</summary>
    public string? SelectedProviderId { get; set; }

    /// <summary>当前选中的模型 Id。</summary>
    public string? SelectedModelId { get; set; }
}

/// <summary>
/// AI 配置持久化服务：加载/保存到应用数据目录下的 <c>ai_settings.json</c>。
/// 单实例模式，全局共享一份配置。
///
/// <para><b>位置改由 <see cref="AppPaths"/> 决定，不再自己拼路径</b>。此前这里写死了
/// <c>Environment.SpecialFolder.LocalApplicationData</c>：桌面端正确，但**Android 上这个 API 的语义不成立** ✗
/// （应用没有"用户目录"的概念，该走 <c>Context.FilesDir</c>）。
/// 更麻烦的是它被算在 <c>static readonly</c> 字段里 —— **类型初始化时求值一次** ✗，
/// 于是即使手机端在启动时配置了 <see cref="AppPaths"/> 也不会生效。
/// 改成属性之后取值随 AppPaths 变化 ✓；桌面端不配置 AppPaths 时取值与从前**完全一致** ✓（默认仍是 LocalApplicationData）。</para>
///
/// <para>写入采用"临时文件 + 原子替换 + 保留 .bak 备份"，避免写到一半断电把配置写坏；
/// 读取时若发现旧版结构会自动迁移（详见 <see cref="AiConfigMigration"/>）。</para>
/// </summary>
public static class AiSettingsService
{
    private static string SettingsDirectory => AppPaths.AppDataRoot;

    private static string SettingsFilePath => Path.Combine(SettingsDirectory, "ai_settings.json");

    private static string TempFilePath => SettingsFilePath + ".tmp";

    private static string BackupFilePath => SettingsFilePath + ".bak";

    private static readonly JsonSerializerOptions _jsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>内存中的配置实例（首次访问时从文件加载）。</summary>
    private static AiSettings? _current;

    /// <summary>配置文件路径（供界面提示与备份定位）。</summary>
    public static string SettingsPath => SettingsFilePath;

    /// <summary>
    /// 迁移前的原始配置留存路径。
    /// <para>
    /// 与 <c>.bak</c> 的区别：<c>.bak</c> 每次保存都会被覆盖（它是为"写坏了能退回上一步"而设），
    /// 而结构迁移是<b>单向</b>的——一旦迁移完成，旧结构就再也不会被写回。
    /// 因此这里额外留一份永不被覆盖的副本，作为升级后万一发现数据不对时的手工恢复依据。
    /// </para>
    /// </summary>
    public static string LegacyBackupPath => Path.Combine(SettingsDirectory, "ai_settings.legacy.json");

    /// <summary>最近一次加载是否发生了旧配置迁移。</summary>
    public static bool LastLoadMigratedLegacyConfig { get; private set; }

    /// <summary>当前配置（加载后缓存，修改后需调用 Save 持久化）。</summary>
    public static AiSettings Current
    {
        get
        {
            if (_current == null)
                _current = Load();
            return _current;
        }
    }

    /// <summary>从文件加载配置；文件不存在或损坏时返回空配置。</summary>
    public static AiSettings Load()
    {
        LastLoadMigratedLegacyConfig = false;

        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var settings = JsonSerializer.Deserialize<AiSettings>(json, _jsonOpts);
                if (settings != null)
                {
                    // 新版结构为空但文件里存在旧版字段 → 执行一次性迁移
                    if (settings.Providers.Count == 0)
                    {
                        var migrated = TryMigrateLegacy(json);
                        if (migrated != null)
                        {
                            _current = migrated;
                            LastLoadMigratedLegacyConfig = true;

                            // 先把旧结构原样留存一份（不会被之后的保存覆盖），再落盘迁移结果
                            PreserveLegacyFile(json);

                            // 迁移结果立即落盘（原子替换 + 自动备份）。
                            // 即使写入失败，内存里的迁移结果依然可用，且原文件保持不变，
                            // 下次启动会重新尝试迁移，不会丢数据。
                            Save();
                            return _current;
                        }
                    }

                    _current = settings;
                    return settings;
                }
            }
        }
        catch { /* 损坏时返回空配置，不抛异常 */ }

        _current = new AiSettings();
        return _current;
    }

    /// <summary>尝试把旧的"模型列表"结构迁移为"厂商列表"结构；无可迁移数据时返回 null。</summary>
    private static AiSettings? TryMigrateLegacy(string json)
    {
        try
        {
            var legacy = JsonSerializer.Deserialize<LegacyAiSettingsFile>(json, _jsonOpts);
            if (legacy?.Models == null || legacy.Models.Count == 0)
                return null;

            return AiConfigMigration.FromLegacy(legacy.Models, legacy.SelectedModelId);
        }
        catch
        {
            // 迁移失败不能让用户配置不可用，退回空配置由用户重新添加
            return null;
        }
    }

    /// <summary>
    /// 把迁移前的原始配置另存一份，且只在首次迁移时留存（已存在则不覆盖），
    /// 保证它不会被之后的任何一次保存冲掉。
    /// </summary>
    private static void PreserveLegacyFile(string json)
    {
        try
        {
            if (File.Exists(LegacyBackupPath)) return;

            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(LegacyBackupPath, json, new UTF8Encoding(false));
        }
        catch { /* 留存失败不影响迁移本身 */ }
    }

    /// <summary>保存配置到文件（原子写入，成功后自动保留 .bak 备份）。</summary>
    /// <returns>是否写入成功</returns>
    public static bool Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);

            var json = JsonSerializer.Serialize(Current, _jsonOpts);

            // 先写临时文件：序列化失败（例如 DPAPI 加密不可用）时不会碰真实文件
            File.WriteAllText(TempFilePath, json, new UTF8Encoding(false));

            if (File.Exists(SettingsFilePath))
            {
                // 原子替换，并顺带把原文件留成 .bak
                File.Replace(TempFilePath, SettingsFilePath, BackupFilePath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(TempFilePath, SettingsFilePath);
            }

            return true;
        }
        catch
        {
            // 保存失败不抛异常，避免影响主流程；同时清掉可能残留的临时文件
            TryDeleteTemp();
            return false;
        }
    }

    private static void TryDeleteTemp()
    {
        try
        {
            if (File.Exists(TempFilePath)) File.Delete(TempFilePath);
        }
        catch { /* 清理失败无需处理 */ }
    }

    /// <summary>
    /// 新增或更新服务商（按 Id 匹配）。
    /// 已存在时<b>整体替换</b>而非逐字段拷贝——旧实现逐个字段手工复制，
    /// 每次给模型增加字段都极易漏拷，这里从根上消除该类缺陷。
    /// </summary>
    public static void UpsertProvider(SavedProvider provider)
    {
        if (provider == null) return;

        var index = Current.Providers.FindIndex(p => p.Id == provider.Id);
        if (index >= 0)
            Current.Providers[index] = provider;
        else
            Current.Providers.Add(provider);

        Save();
    }

    /// <summary>按 Id 删除服务商；若删除的是当前选中项，一并清空选择。</summary>
    public static bool DeleteProvider(string id)
    {
        var provider = GetProvider(id);
        if (provider == null) return false;

        Current.Providers.Remove(provider);

        if (Current.SelectedProviderId == id)
        {
            Current.SelectedProviderId = null;
            Current.SelectedModelId = null;
        }

        Save();
        return true;
    }

    /// <summary>按 Id 获取服务商；找不到返回 null。</summary>
    public static SavedProvider? GetProvider(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return Current.Providers.FirstOrDefault(p => p.Id == id);
    }

    /// <summary>设置当前选中的服务商与模型并持久化。</summary>
    public static void SetSelection(string? providerId, string? modelId)
    {
        Current.SelectedProviderId = providerId;
        Current.SelectedModelId = modelId;
        Save();
    }

    /// <summary>
    /// 取某个服务商下"全部可选模型" = 清单缓存结果 ∪ 手工模型（同 Id 时手工优先，
    /// 因为用户手填的能力信息更可信）。
    /// </summary>
    public static IReadOnlyList<ModelInfo> GetSelectableModels(SavedProvider? provider)
    {
        var result = new List<ModelInfo>();
        if (provider == null) return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var manual in provider.ManualModels)
        {
            if (string.IsNullOrWhiteSpace(manual.Id)) continue;
            if (seen.Add(manual.Id)) result.Add(manual);
        }

        if (provider.Discovered?.Models != null)
        {
            foreach (var model in provider.Discovered.Models)
            {
                if (string.IsNullOrWhiteSpace(model.Id)) continue;
                if (seen.Add(model.Id)) result.Add(model);
            }
        }

        return result;
    }

    /// <summary>
    /// 取某个服务商下"已勾选启用"的模型，保持 <see cref="SavedProvider.EnabledModels"/> 的顺序。
    /// 这些才是对话页模型下拉里展示的条目。
    /// </summary>
    public static IReadOnlyList<ModelInfo> GetEnabledModels(SavedProvider? provider)
    {
        var result = new List<ModelInfo>();
        if (provider == null || provider.EnabledModels.Count == 0) return result;

        var selectable = GetSelectableModels(provider)
            .ToDictionary(m => m.Id, StringComparer.Ordinal);

        foreach (var id in provider.EnabledModels)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;

            // 清单里找不到时也要能列出（用户可能删过缓存），用最小信息兜底
            result.Add(selectable.TryGetValue(id, out var info) ? info : ModelInfo.Manual(id));
        }

        return result;
    }

    /// <summary>按 Id 取某个服务商下已启用的模型；未启用或不存在时返回 null。</summary>
    public static ModelInfo? GetEnabledModel(SavedProvider? provider, string? modelId)
    {
        if (provider == null || string.IsNullOrWhiteSpace(modelId)) return null;

        return GetEnabledModels(provider)
            .FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.Ordinal));
    }
}
