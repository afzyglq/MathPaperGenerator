using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 思考参数注入测试——这是"各家调用模式差异"的核心，
/// 也是"新增厂商只改数据"能否成立的关键。
/// </summary>
public class ThinkingSpecTests
{
    private static Dictionary<string, object?> BuildBody(string specId, ThinkingRequest request)
    {
        var context = new ChatRequestContext
        {
            Model = "test-model",
            ThinkingSpec = AiThinkingSpecs.GetOrDefault(specId),
            Thinking = request,
        };

        return ChatBodyBuilder.BuildOpenAiCompatible(context);
    }

    private static Dictionary<string, object?> AsDict(object? value)
        => Assert.IsType<Dictionary<string, object?>>(value);

    [Fact]
    public void DeepSeek_开启思考_应写入thinking与强度档位()
    {
        var body = BuildBody(AiThinkingSpecs.ThinkingTypeEffortId,
            new ThinkingRequest(ThinkingMode.Enabled, "high"));

        Assert.Equal("enabled", AsDict(body["thinking"])["type"]);
        Assert.Equal("high", body["reasoning_effort"]);
    }

    [Fact]
    public void DeepSeek_关闭思考_应写入disabled且不带强度()
    {
        var body = BuildBody(AiThinkingSpecs.ThinkingTypeEffortId, ThinkingRequest.Off);

        Assert.Equal("disabled", AsDict(body["thinking"])["type"]);
        Assert.False(body.ContainsKey("reasoning_effort"));
    }

    [Fact]
    public void DeepSeek_未指定档位_使用厂商默认档位()
    {
        var body = BuildBody(AiThinkingSpecs.ThinkingTypeEffortId, new ThinkingRequest(ThinkingMode.Enabled));

        Assert.Equal("high", body["reasoning_effort"]);
    }

    [Fact]
    public void 通义千问_开启思考_用enable_thinking与思考预算()
    {
        var body = BuildBody(AiThinkingSpecs.EnableThinkingBudgetId,
            new ThinkingRequest(ThinkingMode.Enabled, null, 8000));

        Assert.Equal(true, body["enable_thinking"]);
        Assert.Equal(8000, body["thinking_budget"]);
        // 该厂商不接受 reasoning_effort，绝不能下发
        Assert.False(body.ContainsKey("reasoning_effort"));
    }

    [Fact]
    public void 通义千问_关闭思考_用布尔false()
    {
        var body = BuildBody(AiThinkingSpecs.EnableThinkingBudgetId, ThinkingRequest.Off);

        Assert.Equal(false, body["enable_thinking"]);
    }

    [Fact]
    public void 智谱GLM_开启思考_只有开关没有强度()
    {
        var body = BuildBody(AiThinkingSpecs.ThinkingTypeId, new ThinkingRequest(ThinkingMode.Enabled, "high"));

        Assert.Equal("enabled", AsDict(body["thinking"])["type"]);
        Assert.False(body.ContainsKey("reasoning_effort"));
    }

    [Fact]
    public void 豆包_自动态_写入auto()
    {
        var body = BuildBody(AiThinkingSpecs.ThinkingTypeAutoId, new ThinkingRequest(ThinkingMode.Auto));

        Assert.Equal("auto", AsDict(body["thinking"])["type"]);
    }

    [Fact]
    public void 豆包_不支持自动的厂商_回退为开启值()
    {
        var spec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.ThinkingTypeEffortId);
        Assert.Equal("enabled", spec.ResolveTypeValue(ThinkingMode.Auto));
    }

    [Fact]
    public void OpenAI风格_开启思考_只下发强度不下发开关()
    {
        var body = BuildBody(AiThinkingSpecs.OpenAiEffortId, new ThinkingRequest(ThinkingMode.Enabled, "medium"));

        Assert.Equal("medium", body["reasoning_effort"]);
        Assert.False(body.ContainsKey("thinking"));
        Assert.False(body.ContainsKey("enable_thinking"));
    }

    [Fact]
    public void OpenAI风格_关闭思考_不下发任何思考参数()
    {
        var body = BuildBody(AiThinkingSpecs.OpenAiEffortId, ThinkingRequest.Off);

        Assert.False(body.ContainsKey("reasoning_effort"));
        Assert.False(body.ContainsKey("thinking"));
    }

    [Fact]
    public void OpenRouter_预算型_写入reasoning_max_tokens()
    {
        var body = BuildBody(AiThinkingSpecs.OpenRouterReasoningId,
            new ThinkingRequest(ThinkingMode.Enabled, null, 4096));

        var reasoning = AsDict(body["reasoning"]);
        Assert.Equal(true, reasoning["enabled"]);
        Assert.Equal(4096, reasoning["max_tokens"]);
        Assert.False(reasoning.ContainsKey("effort"));
    }

    [Fact]
    public void OpenRouter_档位型_写入reasoning_effort()
    {
        var body = BuildBody(AiThinkingSpecs.OpenRouterReasoningId,
            new ThinkingRequest(ThinkingMode.Enabled, "xhigh"));

        var reasoning = AsDict(body["reasoning"]);
        Assert.Equal("xhigh", reasoning["effort"]);
        Assert.False(reasoning.ContainsKey("max_tokens"));
    }

    [Fact]
    public void 标准协议_不注入任何思考参数()
    {
        var body = BuildBody(AiThinkingSpecs.NoneId, new ThinkingRequest(ThinkingMode.Enabled, "high", 8000));

        Assert.False(body.ContainsKey("thinking"));
        Assert.False(body.ContainsKey("enable_thinking"));
        Assert.False(body.ContainsKey("reasoning_effort"));
        Assert.False(body.ContainsKey("reasoning"));
    }

    [Fact]
    public void 原生协议形态_不由OpenAI系构造器注入参数()
    {
        // Anthropic / Gemini 的请求体结构完全不同，由各自协议适配器处理
        foreach (var specId in new[] { AiThinkingSpecs.AnthropicNativeId, AiThinkingSpecs.GeminiNativeId })
        {
            var body = BuildBody(specId, new ThinkingRequest(ThinkingMode.Enabled, null, 8000));
            Assert.False(body.ContainsKey("thinking"));
            Assert.False(body.ContainsKey("reasoning"));
            Assert.False(body.ContainsKey("thinking_budget"));
        }
    }

    [Fact]
    public void 基础字段_三层合并后仍然完整()
    {
        var context = new ChatRequestContext
        {
            Model = "m",
            Messages = new List<MathPaperGenerator.Services.ChatMessage>
            {
                new() { Role = "user", Content = "你好" },
            },
            ThinkingSpec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.NoneId),
            Thinking = ThinkingRequest.Off,
            Temperature = 0.3,
            MaxOutputTokens = 2048,
        };

        var body = ChatBodyBuilder.BuildOpenAiCompatible(context);

        Assert.Equal("m", body["model"]);
        Assert.Equal(true, body["stream"]);
        Assert.Equal(0.3, body["temperature"]);
        Assert.Equal(2048, body["max_tokens"]);
        Assert.Single(Assert.IsType<object[]>(body["messages"]));
    }

    [Fact]
    public void 温度为null时_不下发该字段()
    {
        var body = BuildBody(AiThinkingSpecs.NoneId, ThinkingRequest.Off);
        Assert.False(body.ContainsKey("temperature"));
    }

    [Fact]
    public void 各内置思考形态_Id唯一且可查()
    {
        var ids = AiThinkingSpecs.All.Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        foreach (var id in ids)
            Assert.NotNull(AiThinkingSpecs.Find(id));
    }
}
