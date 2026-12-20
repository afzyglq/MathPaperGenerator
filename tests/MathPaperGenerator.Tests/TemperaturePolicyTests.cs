using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>温度策略测试（对应 opencode 的 transform.ts 按模型 Id 自动调参）。</summary>
public class TemperaturePolicyTests
{
    [Fact]
    public void 开启思考时_不下发温度()
    {
        Assert.Null(TemperaturePolicy.Resolve("any-model", null, thinkingOn: true));
    }

    [Fact]
    public void 模型明确不支持温度时_不下发()
    {
        Assert.Null(TemperaturePolicy.Resolve("deepseek-reasoner", supportsTemperature: false, thinkingOn: false));
    }

    [Theory]
    [InlineData("qwen-max", 0.55)]
    [InlineData("qwen3-max", 0.55)]
    [InlineData("gemini-2.5-pro", 1.0)]
    [InlineData("kimi-k2-thinking", 1.0)]
    [InlineData("kimi-k2-0905", 0.6)]
    [InlineData("gpt-4o", 0.7)]
    [InlineData("deepseek-chat", 0.7)]
    public void 按模型家族给出经验值(string modelId, double expected)
    {
        var actual = TemperaturePolicy.Resolve(modelId, null, thinkingOn: false);

        Assert.NotNull(actual);
        Assert.Equal(expected, actual!.Value, 3);
    }

    [Fact]
    public void Claude_交给厂商默认值()
    {
        Assert.Null(TemperaturePolicy.Resolve("claude-sonnet-4-20250514", null, thinkingOn: false));
    }

    [Fact]
    public void 模型Id为空_仍给出通用默认值()
    {
        Assert.Equal(TemperaturePolicy.DefaultTemperature, TemperaturePolicy.Resolve(null, null, thinkingOn: false));
    }
}
