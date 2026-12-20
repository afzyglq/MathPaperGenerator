using System.Text.Json;

namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 模型清单响应的通用解析。
/// <para>
/// OpenAI 兼容协议与 Anthropic 原生协议都使用 <c>{ "data": [ { "id": ... } ] }</c> 信封，
/// 因此把这部分解析放在共享组件里，避免两套协议各写一遍而逐渐分歧。
/// 各家在清单里附带的能力字段并不统一，这里逐个尝试识别。
/// </para>
/// </summary>
internal static class ModelListParser
{
    /// <summary>解析 OpenAI / Anthropic 风格的模型清单响应。</summary>
    public static IReadOnlyList<ModelInfo> ParseDataEnvelope(string json)
    {
        var result = new List<ModelInfo>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return result;
        }

        using (document)
        {
            if (!TryGetModelArray(document.RootElement, out var data))
                return result;

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;

                var info = new ModelInfo
                {
                    Id = id!,
                    // Anthropic 用 display_name，OpenAI 系用 name
                    DisplayName = GetString(item, "name") ?? GetString(item, "display_name"),
                    OwnedBy = GetString(item, "owned_by"),
                    ContextLength = GetInt(item, "context_length") ?? GetInt(item, "context_window"),
                    Source = ModelListSource.Live,
                };

                ReadCapabilities(item, info);
                result.Add(info);
            }
        }

        return result;
    }

    /// <summary>读取各家附带的能力标记。</summary>
    private static void ReadCapabilities(JsonElement item, ModelInfo info)
    {
        // Kimi / 月之暗面：显式布尔标记
        if (item.TryGetProperty("supports_reasoning", out var supportsReasoning) &&
            supportsReasoning.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            info.SupportsReasoning = supportsReasoning.GetBoolean();
        }

        // OpenRouter：reasoning 对象描述推理能力与可选强度档位
        if (item.TryGetProperty("reasoning", out var reasoning) &&
            reasoning.ValueKind == JsonValueKind.Object)
        {
            info.SupportsReasoning ??= true;

            if (reasoning.TryGetProperty("supported_efforts", out var efforts) &&
                efforts.ValueKind == JsonValueKind.Array)
            {
                var levels = new List<string>();
                foreach (var e in efforts.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.String)
                        levels.Add(e.GetString()!);
                }
                if (levels.Count > 0) info.ReasoningEfforts = levels;
            }
        }

        // OpenRouter：supported_parameters 里出现 reasoning / temperature 也算能力依据
        if (item.TryGetProperty("supported_parameters", out var parameters) &&
            parameters.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in parameters.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.String) continue;

                var name = p.GetString() ?? "";
                if (name.Contains("reason", StringComparison.OrdinalIgnoreCase))
                    info.SupportsReasoning ??= true;
                else if (name.Equals("temperature", StringComparison.OrdinalIgnoreCase))
                    info.SupportsTemperature ??= true;
            }
        }
    }

    /// <summary>取模型数组：兼容 { data: [...] } 与裸数组两种形态。</summary>
    private static bool TryGetModelArray(JsonElement root, out JsonElement data)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            data = root;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("data", out var value) &&
            value.ValueKind == JsonValueKind.Array)
        {
            data = value;
            return true;
        }

        data = default;
        return false;
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) return null;

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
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
}
