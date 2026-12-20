namespace MathPaperGenerator.Services.Ai;

/// <summary>
/// 请求体构造：按固定顺序做<b>三层合并</b>，对应 opencode 的
/// "base provider options → model 级 options → agent 配置"。
/// <para>
/// <list type="number">
/// <item><b>基础字段</b>：协议共有字段（model / messages / stream）；</item>
/// <item><b>协议与模型默认</b>：温度（按模型家族自动调参）、最大输出长度；</item>
/// <item><b>厂商与模型覆盖</b>：思考参数（由声明式的 <see cref="ThinkingSpec"/> 注入）。</item>
/// </list>
/// 顺序固定，后层覆盖前层。这是"厂商差异只改数据"能够成立的结构保证。
/// </para>
/// </summary>
public static class ChatBodyBuilder
{
    /// <summary>构造 OpenAI 兼容协议的请求体。</summary>
    public static Dictionary<string, object?> BuildOpenAiCompatible(ChatRequestContext context)
    {
        // ---- 第 1 层：基础字段 ----
        var body = new Dictionary<string, object?>
        {
            ["model"] = context.Model,
            ["messages"] = BuildMessages(context.Messages),
            ["stream"] = true,
        };

        // ---- 第 2 层：协议与模型默认 ----
        if (context.Temperature is double temperature)
            body["temperature"] = temperature;

        if (context.MaxOutputTokens is int maxTokens and > 0)
            body["max_tokens"] = maxTokens;

        // ---- 第 3 层：厂商与模型覆盖（思考参数） ----
        // 由 ThinkingSpec 声明式注入，新增厂商无需改动本方法
        context.ThinkingSpec.ApplyTo(body, context.Thinking);

        return body;
    }

    /// <summary>把对话历史投影为请求体里的 messages 数组。</summary>
    public static object[] BuildMessages(IReadOnlyList<ChatMessage> messages)
    {
        var result = new object[messages.Count];
        for (var i = 0; i < messages.Count; i++)
        {
            result[i] = new { role = messages[i].Role, content = messages[i].Content };
        }
        return result;
    }
}
