using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MathPaperGenerator.Services.Ai;

/// <summary>目录查询结果：清单 + 来源标记（界面据此标注"实时 / 内置目录 / 在线目录"）。</summary>
/// <param name="Models">模型清单</param>
/// <param name="Source">清单来源</param>
public readonly record struct CatalogLookup(IReadOnlyList<ModelInfo> Models, ModelListSource Source);

/// <summary>
/// 模型能力目录。对应 opencode 的 models.dev 三级回退加载：
/// <b>本地在线缓存 → 打包内置快照 → 远程刷新</b>。
/// <para>
/// 前两级是同步、离线、必然可用的；第三级（<see cref="RefreshOnlineAsync"/>）是显式的网络增强，
/// 失败或超时一律静默降级，绝不影响配置与聊天。
/// </para>
/// </summary>
public static class AiModelCatalog
{
    /// <summary>在线目录数据源（models.dev）。</summary>
    public const string OnlineSourceUrl = "https://models.dev/api.json";

    /// <summary>在线目录的最长有效时间（放宽到 7 天以省流量）。</summary>
    public static readonly TimeSpan OnlineTtl = TimeSpan.FromDays(7);

    /// <summary>在线数据体积上限，超过则放弃（防止异常响应拖垮内存）。</summary>
    private const long MaxOnlineBytes = 32L * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    private static Dictionary<string, List<ModelInfo>>? _builtIn;
    private static Dictionary<string, List<ModelInfo>>? _online;
    private static DateTime _onlineFetchedAtUtc;
    private static bool _onlineLoaded;

    /// <summary>在线缓存的落盘路径。</summary>
    public static string CachePath { get; } = Path.Combine(
        AppPaths.LocalApplicationData,
        "MathPaperGenerator",
        "model_catalog.json");

    /// <summary>最近一次在线刷新的时间（UTC）；从未刷新过则为 null。</summary>
    public static DateTime? LastOnlineRefreshUtc
    {
        get { EnsureOnlineLoaded(); return _onlineFetchedAtUtc == default ? null : _onlineFetchedAtUtc; }
    }

    /// <summary>在线目录是否已过期、值得重新拉取。</summary>
    public static bool IsRefreshDue
    {
        get
        {
            EnsureOnlineLoaded();
            return _onlineFetchedAtUtc == default || DateTime.UtcNow - _onlineFetchedAtUtc > OnlineTtl;
        }
    }

    /// <summary>
    /// 取某个厂商的目录模型清单。同步、离线、永不抛异常。
    /// </summary>
    /// <param name="registryId">厂商注册表 Id</param>
    public static CatalogLookup GetModels(string? registryId)
    {
        if (string.IsNullOrWhiteSpace(registryId))
            return new CatalogLookup(Array.Empty<ModelInfo>(), ModelListSource.Unknown);

        EnsureOnlineLoaded();

        lock (Gate)
        {
            // 第一级：在线缓存（本地文件）
            if (_online != null && _online.TryGetValue(registryId, out var online) && online.Count > 0)
                return new CatalogLookup(online, ModelListSource.OnlineCatalog);

            // 第二级：内置快照
            var builtIn = BuiltInModels();
            if (builtIn.TryGetValue(registryId, out var snapshot) && snapshot.Count > 0)
                return new CatalogLookup(snapshot, ModelListSource.BuiltInCatalog);
        }

        return new CatalogLookup(Array.Empty<ModelInfo>(), ModelListSource.Unknown);
    }

    /// <summary>
    /// 从 models.dev 刷新在线目录，只保留我们认得的厂商，写入本地缓存。
    /// </summary>
    /// <returns>是否刷新成功（失败/超时/体积超限一律返回 false，不抛异常）</returns>
    public static async Task<bool> RefreshOnlineAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await Client
                .GetAsync(OnlineSourceUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode) return false;

            if (response.Content.Headers.ContentLength is long length && length > MaxOnlineBytes)
                return false;

            var json = await ReadCappedAsync(response, ct).ConfigureAwait(false);
            if (json == null) return false;

            var parsed = ParseModelsDev(json);
            if (parsed.Count == 0) return false;

            lock (Gate)
            {
                _online = parsed;
                _onlineFetchedAtUtc = DateTime.UtcNow;
                _onlineLoaded = true;
            }

            SaveOnlineCache();
            return true;
        }
        catch
        {
            // 网络失败、超时、格式异常都静默降级到内置快照
            return false;
        }
    }

    /// <summary>读取响应体，超过体积上限时返回 null。</summary>
    private static async Task<string?> ReadCappedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read <= 0) break;

            total += read;
            if (total > MaxOnlineBytes) return null;

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // ---------------- 内置快照 ----------------

    private static Dictionary<string, List<ModelInfo>> BuiltInModels()
    {
        if (_builtIn != null) return _builtIn;

        lock (Gate)
        {
            if (_builtIn != null) return _builtIn;

            try
            {
                var json = ReadEmbeddedSnapshot();
                _builtIn = json == null ? new() : ParseSnapshot(json);
            }
            catch
            {
                // 快照损坏时退化为"没有内置清单"，用户仍可手填模型
                _builtIn = new();
            }

            return _builtIn;
        }
    }

    private static string? ReadEmbeddedSnapshot()
    {
        var assembly = Assembly.GetExecutingAssembly();

        // 资源名与根命名空间、目录结构有关，这里按后缀匹配以避免硬编码踩坑
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("models_snapshot.json", StringComparison.OrdinalIgnoreCase));

        if (name == null) return null;

        using var stream = assembly.GetManifestResourceStream(name);
        if (stream == null) return null;

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>解析内置快照 JSON；内容损坏时返回空清单而不是抛异常。</summary>
    internal static Dictionary<string, List<ModelInfo>> ParseSnapshot(string json)
    {
        var result = new Dictionary<string, List<ModelInfo>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            // 快照被改坏时退化为"没有内置清单"，用户仍可手填模型
            return result;
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("providers", out var providers) ||
                providers.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var provider in providers.EnumerateObject())
            {
                if (provider.Value.ValueKind != JsonValueKind.Array) continue;

                var models = new List<ModelInfo>();
                foreach (var item in provider.Value.EnumerateArray())
                {
                    var model = ReadSnapshotModel(item);
                    if (model != null) models.Add(model);
                }

                if (models.Count > 0)
                    result[provider.Name] = models;
            }

            return result;
        }
    }

    private static ModelInfo? ReadSnapshotModel(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;

        var id = GetString(item, "id");
        if (string.IsNullOrWhiteSpace(id)) return null;

        var info = new ModelInfo
        {
            Id = id!,
            DisplayName = GetString(item, "name"),
            SupportsReasoning = GetBool(item, "reasoning"),
            SupportsTemperature = GetBool(item, "temperature"),
            ContextLength = GetInt(item, "context"),
            MaxOutputTokens = GetInt(item, "maxOutput"),
            Source = ModelListSource.BuiltInCatalog,
        };

        var efforts = GetStringArray(item, "efforts");
        if (efforts.Count > 0) info.ReasoningEfforts = efforts;

        var budgetMin = GetInt(item, "budgetMin");
        var budgetMax = GetInt(item, "budgetMax");
        if (budgetMin.HasValue || budgetMax.HasValue)
        {
            info.ReasoningBudget = new ReasoningBudgetRange
            {
                Min = budgetMin ?? 0,
                Max = budgetMax ?? 0,
                Default = GetInt(item, "budgetDefault"),
            };
        }

        return info;
    }

    // ---------------- models.dev 在线数据 ----------------

    /// <summary>
    /// 本项目的厂商 Id 与 models.dev 的厂商 Id 对应关系。
    /// 同一家在不同时期可能用不同 Id，因此每个都给出候选列表，命中第一个即用。
    /// </summary>
    private static readonly Dictionary<string, string[]> ModelsDevProviderIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deepseek"] = new[] { "deepseek" },
        ["qwen"] = new[] { "alibaba", "dashscope", "qwen" },
        ["doubao"] = new[] { "volcengine", "doubao", "bytedance" },
        ["kimi"] = new[] { "moonshotai", "moonshot" },
        ["glm"] = new[] { "zhipuai", "z-ai", "zhipu", "bigmodel" },
        ["minimax"] = new[] { "minimax" },
        ["openai"] = new[] { "openai" },
        ["openrouter"] = new[] { "openrouter" },
        ["siliconflow"] = new[] { "siliconflow" },
        ["anthropic"] = new[] { "anthropic" },
        ["gemini"] = new[] { "google" },
    };

    /// <summary>解析 models.dev 的 api.json，只抽取我们认得的厂商。</summary>
    internal static Dictionary<string, List<ModelInfo>> ParseModelsDev(string json)
    {
        var result = new Dictionary<string, List<ModelInfo>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return result;

        foreach (var (registryId, candidates) in ModelsDevProviderIds)
        {
            foreach (var candidate in candidates)
            {
                if (!document.RootElement.TryGetProperty(candidate, out var provider)) continue;
                if (provider.ValueKind != JsonValueKind.Object) continue;
                if (!provider.TryGetProperty("models", out var models) ||
                    models.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var list = new List<ModelInfo>();
                foreach (var model in models.EnumerateObject())
                {
                    var info = ReadModelsDevModel(model.Name, model.Value);
                    if (info != null) list.Add(info);
                }

                if (list.Count > 0)
                {
                    result[registryId] = list;
                    break; // 命中候选即停止
                }
            }
        }

        return result;
    }

    private static ModelInfo? ReadModelsDevModel(string fallbackId, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;

        var id = GetString(item, "id");
        if (string.IsNullOrWhiteSpace(id)) id = fallbackId;
        if (string.IsNullOrWhiteSpace(id)) return null;

        var info = new ModelInfo
        {
            Id = id!,
            DisplayName = GetString(item, "name"),
            SupportsReasoning = GetBool(item, "reasoning"),
            SupportsTemperature = GetBool(item, "temperature"),
            Source = ModelListSource.OnlineCatalog,
        };

        // limit.context / limit.output
        if (item.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Object)
        {
            info.ContextLength = GetInt(limit, "context");
            info.MaxOutputTokens = GetInt(limit, "output");
        }

        ReadReasoningOptions(item, info);
        return info;
    }

    /// <summary>读取 reasoning_options：既有 effort 型（档位表），也有 budget_tokens 型（预算区间）。</summary>
    private static void ReadReasoningOptions(JsonElement item, ModelInfo info)
    {
        if (!item.TryGetProperty("reasoning_options", out var options)) return;

        // 可能是单个对象，也可能是数组
        if (options.ValueKind == JsonValueKind.Object)
        {
            ApplyReasoningOption(options, info);
            return;
        }

        if (options.ValueKind != JsonValueKind.Array) return;

        foreach (var option in options.EnumerateArray())
            ApplyReasoningOption(option, info);
    }

    private static void ApplyReasoningOption(JsonElement option, ModelInfo info)
    {
        if (option.ValueKind != JsonValueKind.Object) return;

        var type = GetString(option, "type");
        if (string.IsNullOrWhiteSpace(type)) return;

        if (type.Equals("effort", StringComparison.OrdinalIgnoreCase))
        {
            var values = GetStringArray(option, "values");
            if (values.Count > 0) info.ReasoningEfforts = values;
            info.SupportsReasoning ??= true;
        }
        else if (type.Equals("budget_tokens", StringComparison.OrdinalIgnoreCase))
        {
            var min = GetInt(option, "min") ?? 0;
            var max = GetInt(option, "max") ?? 0;
            info.ReasoningBudget = new ReasoningBudgetRange { Min = min, Max = max };
            info.SupportsReasoning ??= true;
        }
    }

    // ---------------- 在线缓存落盘 ----------------

    private static void EnsureOnlineLoaded()
    {
        if (_onlineLoaded) return;

        lock (Gate)
        {
            if (_onlineLoaded) return;

            _onlineLoaded = true;

            try
            {
                if (!File.Exists(CachePath)) return;

                var json = File.ReadAllText(CachePath);
                var cache = JsonSerializer.Deserialize<OnlineCacheFile>(json);
                if (cache?.Providers == null) return;

                _online = new Dictionary<string, List<ModelInfo>>(cache.Providers, StringComparer.OrdinalIgnoreCase);
                _onlineFetchedAtUtc = cache.FetchedAtUtc;

                // 统一标记来源，避免把历史文件里的旧来源标签带出来
                foreach (var list in _online.Values)
                {
                    foreach (var model in list)
                        model.Source = ModelListSource.OnlineCatalog;
                }
            }
            catch
            {
                // 缓存损坏等同于没有缓存
                _online = null;
            }
        }
    }

    private static void SaveOnlineCache()
    {
        try
        {
            Dictionary<string, List<ModelInfo>> snapshot;
            DateTime fetchedAt;

            lock (Gate)
            {
                if (_online == null) return;
                snapshot = _online;
                fetchedAt = _onlineFetchedAtUtc;
            }

            var cache = new OnlineCacheFile { FetchedAtUtc = fetchedAt, Providers = snapshot };
            var json = JsonSerializer.Serialize(cache, new JsonSerializerOptions { WriteIndented = false });

            var dir = Path.GetDirectoryName(CachePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            File.WriteAllText(CachePath, json, new UTF8Encoding(false));
        }
        catch
        {
            // 缓存写不进去只影响下次启动的离线可用性，不影响本次使用
        }
    }

    /// <summary>在线缓存的落盘结构。</summary>
    private sealed class OnlineCacheFile
    {
        public DateTime FetchedAtUtc { get; set; }
        public Dictionary<string, List<ModelInfo>> Providers { get; set; } = new();
    }

    // ---------------- JSON 读取小工具 ----------------

    private static string? GetString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
            return null;

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static bool? GetBool(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static int? GetInt(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            _ => null,
        };
    }

    private static List<string> GetStringArray(JsonElement element, string property)
    {
        var result = new List<string>();
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;

            var text = item.GetString();
            if (!string.IsNullOrWhiteSpace(text)) result.Add(text!);
        }

        return result;
    }
}
