using System.IO;
using System.Net.Http;
using System.Text;

namespace MathPaperGenerator.Services.Ai;

/// <summary>一次模型清单获取的结果。</summary>
/// <param name="Source">清单最终来源</param>
/// <param name="Models">模型清单（未做非对话模型过滤，过滤属于展示层的事）</param>
/// <param name="Note">给用户看的说明（例如"实时获取失败，已改用内置目录"）；无则为 null</param>
/// <param name="FromCache">是否直接使用了缓存（未发起网络请求）</param>
public sealed record ModelDiscoveryResult(
    ModelListSource Source,
    IReadOnlyList<ModelInfo> Models,
    string? Note = null,
    bool FromCache = false);

/// <summary>
/// 模型清单发现：优先向服务商实时查询，查不到自动回退到内置/在线目录。
/// <para>
/// 对应 opencode 的"连接厂商后即可在列表里看到该厂商全部可调用模型"。
/// </para>
/// <para>
/// 三条不可动摇的约定：
/// <list type="bullet">
/// <item><b>网络是增强而非依赖</b>：任何失败都必须能回退，且不影响配置与聊天；</item>
/// <item><b>始终允许手填</b>：即使一条都拉不到，用户也能自己输入模型 Id；</item>
/// <item><b>来源必须标注</b>：实时 / 内置目录 / 手动，界面要让用户知道清单的可信度。</item>
/// </list>
/// </para>
/// </summary>
public sealed class AiModelDiscovery
{
    /// <summary>清单缓存有效期（避免每次打开配置界面都打网络）。</summary>
    public static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    /// <summary>模型清单接口体积上限。</summary>
    private const long MaxResponseBytes = 4L * 1024 * 1024;

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// 获取某个服务商的模型清单。
    /// 会就地更新 <paramref name="provider"/> 的 <see cref="SavedProvider.Discovered"/> 缓存，
    /// 调用方负责在之后持久化配置。
    /// </summary>
    /// <param name="provider">服务商配置</param>
    /// <param name="forceRefresh">true = 忽略缓存强制重新探测</param>
    /// <param name="ct">取消令牌</param>
    public static async Task<ModelDiscoveryResult> DiscoverAsync(
        SavedProvider provider,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        if (provider == null)
            return new ModelDiscoveryResult(ModelListSource.Unknown, Array.Empty<ModelInfo>(), "服务商配置为空");

        // 缓存命中：24 小时内的结果直接用，避免无谓的网络往返
        if (!forceRefresh &&
            provider.Discovered is { } cache &&
            cache.Models.Count > 0 &&
            cache.HasTimestamp &&
            cache.IsFresh(CacheTtl))
        {
            return new ModelDiscoveryResult(cache.Source, cache.Models, cache.FailureReason, FromCache: true);
        }

        var failure = await TryFetchLiveAsync(provider, ct).ConfigureAwait(false);

        if (failure.Models.Count > 0)
        {
            SaveCache(provider, failure.Models, ModelListSource.Live, null);
            return new ModelDiscoveryResult(ModelListSource.Live, failure.Models);
        }

        // 回退：内置快照 / 在线目录
        var lookup = AiModelCatalog.GetModels(provider.RegistryId);
        var note = BuildFallbackNote(failure.Reason, lookup.Source);

        if (lookup.Models.Count > 0)
        {
            SaveCache(provider, lookup.Models, lookup.Source, note);
            return new ModelDiscoveryResult(lookup.Source, lookup.Models, note);
        }

        // 连目录里也没有：保留已有缓存，提示用户手填
        var emptyNote = string.IsNullOrWhiteSpace(failure.Reason)
            ? "该服务商未提供模型清单，请手工填写模型 ID"
            : $"{failure.Reason}；且内置目录里没有该服务商的清单，请手工填写模型 ID";

        if (provider.Discovered != null && provider.Discovered.Models.Count > 0)
            return new ModelDiscoveryResult(provider.Discovered.Source, provider.Discovered.Models, emptyNote);

        SaveCache(provider, Array.Empty<ModelInfo>(), ModelListSource.Unknown, emptyNote);
        return new ModelDiscoveryResult(ModelListSource.Unknown, Array.Empty<ModelInfo>(), emptyNote);
    }

    /// <summary>实时探测；失败时返回空清单与中文原因。</summary>
    private static async Task<(IReadOnlyList<ModelInfo> Models, string? Reason)> TryFetchLiveAsync(
        SavedProvider provider,
        CancellationToken ct)
    {
        try
        {
            var protocol = ChatProtocolFactory.Resolve(provider.ProtocolKind);

            using var request = protocol.BuildModelListRequest(new ProviderCredentials
            {
                Endpoint = provider.Endpoint,
                ApiKey = provider.ApiKey,
                ModelListUrl = AiProviderRegistry.Find(provider.RegistryId)?.ModelListUrl,
            });

            // 协议不提供列模型接口，或端点未通过安全校验
            if (request == null)
                return (Array.Empty<ModelInfo>(), "该服务商未提供可用的模型清单接口");

            using var response = await Client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return (Array.Empty<ModelInfo>(), $"模型清单接口返回 HTTP {(int)response.StatusCode}");

            var json = await ReadCappedAsync(response, ct).ConfigureAwait(false);
            if (json == null)
                return (Array.Empty<ModelInfo>(), "模型清单过大，已放弃解析");

            var models = protocol.ParseModelListResponse(json);

            return models.Count == 0
                ? (Array.Empty<ModelInfo>(), "模型清单接口未返回任何模型")
                : (models, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (Array.Empty<ModelInfo>(), "模型清单请求超时");
        }
        catch (HttpRequestException)
        {
            return (Array.Empty<ModelInfo>(), "网络不可用，无法获取模型清单");
        }
        catch (NotSupportedException ex)
        {
            // 该协议形态尚未实现（原生协议在后续批次补齐）
            return (Array.Empty<ModelInfo>(), ex.Message);
        }
        catch (Exception ex)
        {
            return (Array.Empty<ModelInfo>(), $"获取模型清单失败：{ex.Message}");
        }
    }

    private static async Task<string?> ReadCappedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long length && length > MaxResponseBytes)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        long total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read <= 0) break;

            total += read;
            if (total > MaxResponseBytes) return null;

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string BuildFallbackNote(string? failureReason, ModelListSource source)
    {
        var sourceText = source switch
        {
            ModelListSource.OnlineCatalog => "在线目录",
            ModelListSource.BuiltInCatalog => "内置目录",
            _ => "本地目录",
        };

        return string.IsNullOrWhiteSpace(failureReason)
            ? $"清单来自{sourceText}，非实时"
            : $"{failureReason}，已改用{sourceText}清单（非实时）";
    }

    private static void SaveCache(
        SavedProvider provider,
        IReadOnlyList<ModelInfo> models,
        ModelListSource source,
        string? failureReason)
    {
        provider.Discovered = new ModelListCache
        {
            Source = source,
            FetchedAtUtc = DateTime.UtcNow,
            FailureReason = failureReason,
            Models = models.ToList(),
        };
    }
}
