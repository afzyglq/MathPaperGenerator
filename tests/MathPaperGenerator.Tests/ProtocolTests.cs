using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>通用兼容协议适配测试：模型清单地址推导、清单解析、流式事件解析。</summary>
public class ProtocolTests
{
    private readonly OpenAiCompatProtocol _protocol = new();

    // ---------------- 模型清单地址推导 ----------------

    [Theory]
    [InlineData("https://api.deepseek.com/chat/completions", "https://api.deepseek.com/models")]
    [InlineData("https://api.moonshot.cn/v1/chat/completions", "https://api.moonshot.cn/v1/models")]
    [InlineData("https://api.openai.com/v1/chat/completions", "https://api.openai.com/v1/models")]
    [InlineData("https://openrouter.ai/api/v1/chat/completions", "https://openrouter.ai/api/v1/models")]
    [InlineData("https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions",
        "https://dashscope.aliyuncs.com/compatible-mode/v1/models")]
    public void 由聊天端点推导模型清单地址(string endpoint, string expected)
    {
        Assert.Equal(expected, OpenAiCompatProtocol.DeriveModelListUrl(endpoint));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    public void 端点非法时_推导结果为null(string endpoint)
    {
        Assert.Null(OpenAiCompatProtocol.DeriveModelListUrl(endpoint));
    }

    [Fact]
    public void 明文公网端点_不发模型清单请求()
    {
        // 安全边界：不能把密钥发往明文 HTTP 的公网地址
        var request = _protocol.BuildModelListRequest(new ProviderCredentials
        {
            Endpoint = "http://api.example.com/v1/chat/completions",
            ApiKey = "sk-test",
        });

        Assert.Null(request);
    }

    [Fact]
    public void 本机内网端点_允许发模型清单请求()
    {
        var request = _protocol.BuildModelListRequest(new ProviderCredentials
        {
            Endpoint = "http://localhost:11434/v1/chat/completions",
            ApiKey = "sk-test",
        });

        Assert.NotNull(request);
        Assert.Equal("http://localhost:11434/v1/models", request!.RequestUri!.ToString());
    }

    // ---------------- 模型清单解析 ----------------

    [Fact]
    public void 清单解析_OpenAI标准格式()
    {
        const string json = """{"object":"list","data":[{"id":"gpt-4o","object":"model","owned_by":"openai"}]}""";

        var model = Assert.Single(_protocol.ParseModelListResponse(json));

        Assert.Equal("gpt-4o", model.Id);
        Assert.Equal("openai", model.OwnedBy);
        Assert.Equal(ModelListSource.Live, model.Source);
    }

    [Fact]
    public void 清单解析_Kimi的能力标记()
    {
        const string json = """{"data":[{"id":"kimi-k3","context_length":262144,"supports_reasoning":true}]}""";

        var model = Assert.Single(_protocol.ParseModelListResponse(json));

        Assert.True(model.SupportsReasoning);
        Assert.Equal(262144, model.ContextLength);
    }

    [Fact]
    public void 清单解析_OpenRouter的推理档位()
    {
        const string json = """
            {"data":[{"id":"google/gemini-3.5-flash","reasoning":{"supported_efforts":["high","medium","low"]}}]}
            """;

        var model = Assert.Single(_protocol.ParseModelListResponse(json));

        Assert.True(model.SupportsReasoning);
        Assert.Equal(new[] { "high", "medium", "low" }, model.ReasoningEfforts);
    }

    [Fact]
    public void 清单解析_裸数组也支持()
    {
        Assert.Equal(2, _protocol.ParseModelListResponse("""[{"id":"a"},{"id":"b"}]""").Count);
    }

    [Fact]
    public void 清单解析_缺少id的条目被跳过()
    {
        const string json = """{"data":[{"name":"没有id"},{"id":"ok"}]}""";

        var model = Assert.Single(_protocol.ParseModelListResponse(json));
        Assert.Equal("ok", model.Id);
    }

    [Fact]
    public void 清单解析_非法JSON_返回空而不抛异常()
    {
        Assert.Empty(_protocol.ParseModelListResponse("not json at all"));
        Assert.Empty(_protocol.ParseModelListResponse(""));
    }

    // ---------------- 流式事件解析 ----------------

    [Fact]
    public void 流解析_DONE标记()
    {
        Assert.True(_protocol.ParseStreamEvent(null, "[DONE]", new ThinkingSpec()).IsDone);
    }

    [Fact]
    public void 流解析_思考增量()
    {
        const string data = """{"choices":[{"delta":{"reasoning_content":"想一想"}}]}""";
        var spec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.ThinkingTypeEffortId);

        var result = _protocol.ParseStreamEvent(null, data, spec);

        Assert.Equal("想一想", result.ReasoningDelta);
        Assert.Null(result.ContentDelta);
    }

    [Fact]
    public void 流解析_正文增量()
    {
        const string data = """{"choices":[{"delta":{"content":"答案"}}]}""";

        var result = _protocol.ParseStreamEvent(null, data, new ThinkingSpec());

        Assert.Equal("答案", result.ContentDelta);
        Assert.Null(result.ReasoningDelta);
    }

    [Fact]
    public void 流解析_纯空白增量不能被丢弃()
    {
        // 换行常单独成一个增量；丢了它会把相邻两行粘在一起
        const string data = """{"choices":[{"delta":{"content":"\n"}}]}""";

        var result = _protocol.ParseStreamEvent(null, data, new ThinkingSpec());

        Assert.Equal("\n", result.ContentDelta);
    }

    [Fact]
    public void 流解析_正文与思考同帧()
    {
        const string data = """{"choices":[{"delta":{"reasoning_content":"想","content":"答"}}]}""";
        var spec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.ThinkingTypeEffortId);

        var result = _protocol.ParseStreamEvent(null, data, spec);

        Assert.Equal("想", result.ReasoningDelta);
        Assert.Equal("答", result.ContentDelta);
    }

    [Fact]
    public void 流解析_空choices帧被忽略_例如仅携带usage的尾帧()
    {
        var result = _protocol.ParseStreamEvent(null, """{"choices":[],"usage":{"total_tokens":10}}""", new ThinkingSpec());

        Assert.Equal(StreamEventResult.Ignored, result);
    }

    [Fact]
    public void 流解析_错误对象()
    {
        const string data = """{"error":{"message":"boom","type":"invalid_request_error"}}""";

        var result = _protocol.ParseStreamEvent(null, data, new ThinkingSpec());

        Assert.Equal("boom", result.Error);
    }

    [Fact]
    public void 流解析_OpenRouter结构化思考详情_提取文本片段()
    {
        const string data = """
            {"choices":[{"delta":{"reasoning_details":[
              {"type":"reasoning.text","text":"甲"},
              {"type":"reasoning.encrypted","data":"xxx"},
              {"type":"reasoning.text","text":"乙"}
            ]}}]}
            """;
        var spec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.OpenRouterReasoningId);

        var result = _protocol.ParseStreamEvent(null, data, spec);

        Assert.Equal("甲乙", result.ReasoningDelta);
    }

    [Fact]
    public void 流解析_厂商未声明字段名时_仍能兜底取到思考()
    {
        // spec 只声明了 reasoning_content，服务端却用了 reasoning
        const string data = """{"choices":[{"delta":{"reasoning":"嗯"}}]}""";
        var spec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.ThinkingTypeEffortId);

        var result = _protocol.ParseStreamEvent(null, data, spec);

        Assert.Equal("嗯", result.ReasoningDelta);
    }

    [Fact]
    public void 流解析_无法解析的行被忽略()
    {
        Assert.Equal(StreamEventResult.Ignored, _protocol.ParseStreamEvent(null, "{坏掉的", new ThinkingSpec()));
        Assert.Equal(StreamEventResult.Ignored, _protocol.ParseStreamEvent(null, "", new ThinkingSpec()));
    }
}
