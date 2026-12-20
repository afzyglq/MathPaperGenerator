namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 非对话模型过滤。
/// <para>
/// <c>GET /models</c> 会把 embedding、tts、whisper、rerank、图像/视频生成等
/// <b>不能用于对话补全</b>的模型一起返回。不过滤的话，用户很容易选到一个调不通的模型。
/// </para>
/// <para>
/// 这里刻意保守：只排除<b>明确不是对话模型</b>的关键词。
/// 多模态对话模型（如 qwen-vl-max、gpt-4o）虽然带视觉能力，但仍属对话模型，必须保留；
/// 所以不按 "vl" / "vision" / "audio" 这类词过滤。
/// 界面另提供"显示全部"开关，被过滤掉的随时可看。
/// </para>
/// </summary>
public static class ModelNameFilter
{
    /// <summary>明确不属于对话补全的模型关键词（小写匹配）。</summary>
    private static readonly string[] NonChatKeywords =
    {
        // 向量 / 检索
        "embed",          // text-embedding、bge-embedding 等
        "bge-",
        "gte-",
        "m3e",
        "rerank",
        "reranker",
        "text-similarity",
        "similarity",

        // 语音
        "whisper",
        "tts",
        "text-to-speech",
        "speech",
        "cosyvoice",
        "sambert",
        "voice-clone",

        // 内容安全
        "moderation",

        // 图像生成（注意：不含 "image"，避免误伤多模态对话模型）
        "dall-e",
        "stable-diffusion",
        "sdxl",
        "sd3",
        "flux",
        "kolors",
        "wanx",
        "cogview",
        "seedream",
        "image-generation",
        "text2image",

        // 视频生成
        "sora",
        "kling",
        "seedance",
        "video-generation",
        "text2video",

        // 其它
        "ocr",
        "guard",
        "safety",
    };

    /// <summary>判断某个模型 Id 是否像"可对话模型"。</summary>
    public static bool IsLikelyChatModel(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return false;

        var id = modelId.Trim().ToLowerInvariant();
        if (id.Length == 0) return false;

        foreach (var keyword in NonChatKeywords)
        {
            if (id.Contains(keyword, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    /// <summary>
    /// 过滤模型清单。
    /// </summary>
    /// <param name="models">原始清单</param>
    /// <param name="showAll">true = 显示全部（用户显式要求）</param>
    /// <param name="includeModels">
    /// 必须保留的模型 Id（例如用户已勾选启用的），即使命中过滤关键词也不能消失，
    /// 否则升级后用户原来的模型会凭空不见。
    /// </param>
    public static IReadOnlyList<ModelInfo> Apply(
        IEnumerable<ModelInfo> models,
        bool showAll,
        IEnumerable<string>? includeModels = null)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        if (includeModels != null)
        {
            foreach (var id in includeModels)
            {
                if (!string.IsNullOrWhiteSpace(id)) keep.Add(id);
            }
        }

        var result = new List<ModelInfo>();

        foreach (var model in models)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.Id)) continue;

            // 用户手工添加的、以及已启用的模型永远保留
            if (showAll || model.IsUserAdded || keep.Contains(model.Id) || IsLikelyChatModel(model.Id))
                result.Add(model);
        }

        return result;
    }
}
