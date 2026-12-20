namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 协议适配器工厂。对应 opencode 的 <c>BUNDLED_PROVIDERS</c>——
/// 把"协议形态 → 实现"的映射集中在一处，新增协议只需在这里加一行分支。
/// </summary>
public static class ChatProtocolFactory
{
    /// <summary>按协议形态取出适配器实例。</summary>
    /// <exception cref="NotSupportedException">
    /// 该协议形态尚未实现。异常消息会经 <see cref="AiErrorNormalizer"/> 转成可读中文提示。
    /// </exception>
    public static IChatProtocol Resolve(AiProtocolKind kind) => kind switch
    {
        AiProtocolKind.OpenAiCompat => new OpenAiCompatProtocol(),
        AiProtocolKind.AnthropicMessages => new AnthropicProtocol(),
        AiProtocolKind.GeminiGenerateContent => new GeminiProtocol(),

        _ => throw new NotSupportedException(
            $"接口协议「{kind}」暂未支持。请在该服务商的配置里改用其他协议。"),
    };
}
