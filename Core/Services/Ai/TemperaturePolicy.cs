namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 采样温度策略。对应 opencode 的 <c>transform.ts</c>：
/// 按模型 Id 特征自动调参，而不是一律下发同一个值。
/// <para>
/// 原则：
/// <list type="bullet">
/// <item>思考模式下一律不下发 temperature——多数厂商在该模式下会直接拒绝该参数；</item>
/// <item>模型明确标注不支持 temperature（能力位为 false）时不下发；</item>
/// <item>其余情况按模型家族给经验值，未知家族用通用默认值。</item>
/// </list>
/// </para>
/// </summary>
public static class TemperaturePolicy
{
    /// <summary>通用默认温度（沿用改造前非思考模式下的取值）。</summary>
    public const double DefaultTemperature = 0.7;

    /// <summary>
    /// 计算本次请求应下发的温度。
    /// </summary>
    /// <param name="modelId">模型 Id</param>
    /// <param name="supportsTemperature">模型能力位：是否支持 temperature（null = 未知）</param>
    /// <param name="thinkingOn">本次是否开启思考</param>
    /// <returns>要下发的温度；null 表示不下发，由服务端使用默认值</returns>
    public static double? Resolve(string? modelId, bool? supportsTemperature, bool thinkingOn)
    {
        // 思考模式下温度通常不生效，部分厂商还会直接报错
        if (thinkingOn) return null;

        // 模型明确声明不支持温度控制
        if (supportsTemperature == false) return null;

        var id = modelId?.ToLowerInvariant() ?? "";

        // 通义千问系列官方推荐温度偏低，利于数学与代码类任务
        if (id.Contains("qwen")) return 0.55;

        // Gemini 官方默认温度为 1.0
        if (id.Contains("gemini")) return 1.0;

        // Kimi K2 思考版需要高温，非思考版偏低
        if (id.Contains("kimi-k2"))
            return id.Contains("thinking") ? 1.0 : 0.6;

        // Claude 对温度较敏感，交给厂商默认更稳
        if (id.Contains("claude")) return null;

        return DefaultTemperature;
    }
}
