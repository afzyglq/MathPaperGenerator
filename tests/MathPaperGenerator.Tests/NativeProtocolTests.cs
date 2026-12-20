using System.Net.Http;
using System.Text.Json;
using MathPaperGenerator.Services;
using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>Anthropic 原生 Messages 协议测试。</summary>
public class AnthropicProtocolTests
{
    private readonly AnthropicProtocol _protocol = new();

    private static ChatRequestContext Context(
        ThinkingRequest thinking,
        double? temperature = null,
        int? maxOutput = null,
        params ChatMessage[] messages)
        => new()
        {
            ProtocolKind = AiProtocolKind.AnthropicMessages,
            Endpoint = new Uri("https://api.anthropic.com/v1/messages"),
            ApiKey = "sk-ant-test",
            Model = "claude-sonnet-4-20250514",
            ThinkingSpec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.AnthropicNativeId),
            Thinking = thinking,
            Temperature = temperature,
            MaxOutputTokens = maxOutput,
            Messages = messages.Length > 0
                ? messages
                : new[] { new ChatMessage { Role = "user", Content = "你好" } },
        };

    private static async Task<JsonElement> BodyOfAsync(HttpRequestMessage request)
    {
        var json = await request.Content!.ReadAsStringAsync();
        return JsonDocument.Parse(json).RootElement;
    }

    [Fact]
    public async Task 请求头_使用x_api_key与版本号()
    {
        using var request = _protocol.BuildChatRequest(Context(ThinkingRequest.Off));

        Assert.Equal("sk-ant-test", request.Headers.GetValues("x-api-key").Single());
        Assert.Equal(AnthropicProtocol.ApiVersion, request.Headers.GetValues("anthropic-version").Single());
    }

    [Fact]
    public async Task system消息_提到顶层字段()
    {
        var context = Context(
            ThinkingRequest.Off,
            messages:
            [
                new ChatMessage { Role = "system", Content = "你是助手" },
                new ChatMessage { Role = "user", Content = "你好" },
            ]);

        using var request = _protocol.BuildChatRequest(context);
        var body = await BodyOfAsync(request);

        Assert.Equal("你是助手", body.GetProperty("system").GetString());
        Assert.Equal(1, body.GetProperty("messages").GetArrayLength());
        Assert.Equal("user", body.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task 开启思考_写入thinking预算且不下发温度()
    {
        using var request = _protocol.BuildChatRequest(
            Context(new ThinkingRequest(ThinkingMode.Enabled, null, 16000), temperature: 0.7));
        var body = await BodyOfAsync(request);

        var thinking = body.GetProperty("thinking");
        Assert.Equal("enabled", thinking.GetProperty("type").GetString());
        Assert.Equal(16000, thinking.GetProperty("budget_tokens").GetInt32());
        Assert.False(body.TryGetProperty("temperature", out _));
    }

    [Fact]
    public async Task 关闭思考_不写入thinking且下发温度()
    {
        using var request = _protocol.BuildChatRequest(Context(ThinkingRequest.Off, temperature: 0.7));
        var body = await BodyOfAsync(request);

        Assert.False(body.TryGetProperty("thinking", out _));
        Assert.Equal(0.7, body.GetProperty("temperature").GetDouble(), 3);
    }

    [Fact]
    public async Task maxTokens_必须严格大于思考预算()
    {
        // 用户只给 2000 的输出上限，但思考预算要 16000：必须自动抬上去，否则答案没额度
        using var request = _protocol.BuildChatRequest(
            Context(new ThinkingRequest(ThinkingMode.Enabled, null, 16000), maxOutput: 2000));
        var body = await BodyOfAsync(request);

        var maxTokens = body.GetProperty("max_tokens").GetInt32();
        Assert.True(maxTokens > 16000, $"max_tokens({maxTokens}) 应大于思考预算");
    }

    [Fact]
    public async Task maxTokens_无思考时沿用用户设置()
    {
        using var request = _protocol.BuildChatRequest(Context(ThinkingRequest.Off, maxOutput: 2048));
        var body = await BodyOfAsync(request);

        Assert.Equal(2048, body.GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task 思考预算_收敛到厂商允许区间()
    {
        using var request = _protocol.BuildChatRequest(
            Context(new ThinkingRequest(ThinkingMode.Enabled, null, 999999)));
        var body = await BodyOfAsync(request);

        var spec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.AnthropicNativeId);
        Assert.Equal(spec.BudgetMax, body.GetProperty("thinking").GetProperty("budget_tokens").GetInt32());
    }

    [Fact]
    public void 模型清单地址_由messages推导()
    {
        Assert.Equal("https://api.anthropic.com/v1/models",
            AnthropicProtocol.DeriveModelListUrl("https://api.anthropic.com/v1/messages"));
    }

    [Theory]
    [InlineData("""{"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":"思"}}""", "思", null)]
    [InlineData("""{"type":"content_block_delta","delta":{"type":"text_delta","text":"答"}}""", null, "答")]
    public void 流解析_思考与正文分别提取(string data, string? expectedReasoning, string? expectedContent)
    {
        var result = _protocol.ParseStreamEvent("content_block_delta", data, new ThinkingSpec());

        Assert.Equal(expectedReasoning, result.ReasoningDelta);
        Assert.Equal(expectedContent, result.ContentDelta);
    }

    [Fact]
    public void 流解析_结束标记()
    {
        Assert.True(_protocol.ParseStreamEvent("message_stop", """{"type":"message_stop"}""", new ThinkingSpec()).IsDone);
    }

    [Fact]
    public void 流解析_错误事件()
    {
        const string data = """{"type":"error","error":{"type":"overloaded_error","message":"服务繁忙"}}""";

        var result = _protocol.ParseStreamEvent("error", data, new ThinkingSpec());

        Assert.Equal("服务繁忙", result.Error);
    }

    [Fact]
    public void 流解析_签名事件被忽略()
    {
        const string data = """{"type":"content_block_delta","delta":{"type":"signature_delta","signature":"xx"}}""";

        Assert.Equal(StreamEventResult.Ignored,
            _protocol.ParseStreamEvent("content_block_delta", data, new ThinkingSpec()));
    }

    [Fact]
    public void 流解析_心跳与消息开始被忽略()
    {
        Assert.Equal(StreamEventResult.Ignored,
            _protocol.ParseStreamEvent("ping", """{"type":"ping"}""", new ThinkingSpec()));
        Assert.Equal(StreamEventResult.Ignored,
            _protocol.ParseStreamEvent("message_start", """{"type":"message_start","message":{}}""", new ThinkingSpec()));
    }

    [Fact]
    public void 流解析_缺少事件名时按数据内type判断()
    {
        const string data = """{"type":"content_block_delta","delta":{"type":"text_delta","text":"兜底"}}""";

        var result = _protocol.ParseStreamEvent(null, data, new ThinkingSpec());

        Assert.Equal("兜底", result.ContentDelta);
    }
}

/// <summary>Gemini 原生 generateContent 协议测试。</summary>
public class GeminiProtocolTests
{
    private readonly GeminiProtocol _protocol = new();

    private const string GeminiEndpoint = "https://generativelanguage.googleapis.com/v1beta/models";

    private static ChatRequestContext Context(
        string model,
        ThinkingRequest thinking,
        double? temperature = null,
        params ChatMessage[] messages)
        => new()
        {
            ProtocolKind = AiProtocolKind.GeminiGenerateContent,
            Endpoint = new Uri(GeminiEndpoint),
            ApiKey = "goog-test-key",
            Model = model,
            ThinkingSpec = AiThinkingSpecs.GetOrDefault(AiThinkingSpecs.GeminiNativeId),
            Thinking = thinking,
            Temperature = temperature,
            Messages = messages.Length > 0
                ? messages
                : new[] { new ChatMessage { Role = "user", Content = "你好" } },
        };

    private static async Task<JsonElement> BodyOfAsync(HttpRequestMessage request)
    {
        var json = await request.Content!.ReadAsStringAsync();
        return JsonDocument.Parse(json).RootElement;
    }

    [Fact]
    public async Task 请求地址_带上流式动作与alt_sse()
    {
        using var request = _protocol.BuildChatRequest(Context("gemini-2.5-flash", ThinkingRequest.Off));

        var uri = request.RequestUri!.ToString();
        Assert.Contains("/v1beta/models/gemini-2.5-flash:streamGenerateContent", uri);
        Assert.Contains("alt=sse", uri);
    }

    [Fact]
    public async Task 密钥只走请求头_不进入URL()
    {
        using var request = _protocol.BuildChatRequest(Context("gemini-2.5-flash", ThinkingRequest.Off));

        Assert.Equal("goog-test-key", request.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("key=", request.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task 端点已带动作后缀时_不会重复拼接()
    {
        var context = Context("gemini-2.5-flash", ThinkingRequest.Off) with
        {
            Endpoint = new Uri("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent"),
        };

        using var request = _protocol.BuildChatRequest(context);

        var uri = request.RequestUri!.ToString();
        Assert.Contains(":streamGenerateContent", uri);
        Assert.DoesNotContain(":generateContent:streamGenerateContent", uri);
    }

    [Fact]
    public async Task 消息结构_使用contents与parts()
    {
        var context = Context("gemini-2.5-flash", ThinkingRequest.Off,
            messages:
            [
                new ChatMessage { Role = "system", Content = "你是助手" },
                new ChatMessage { Role = "user", Content = "问题" },
                new ChatMessage { Role = "assistant", Content = "回答" },
            ]);

        using var request = _protocol.BuildChatRequest(context);
        var body = await BodyOfAsync(request);

        var contents = body.GetProperty("contents");
        Assert.Equal(2, contents.GetArrayLength());
        Assert.Equal("user", contents[0].GetProperty("role").GetString());
        // Gemini 用 "model" 而不是 "assistant"
        Assert.Equal("model", contents[1].GetProperty("role").GetString());
        Assert.Equal("问题", contents[0].GetProperty("parts")[0].GetProperty("text").GetString());

        var system = body.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString();
        Assert.Equal("你是助手", system);
    }

    [Fact]
    public async Task 思考配置_25系列使用预算()
    {
        using var request = _protocol.BuildChatRequest(
            Context("gemini-2.5-flash", new ThinkingRequest(ThinkingMode.Enabled, null, 4096)));
        var body = await BodyOfAsync(request);

        var config = body.GetProperty("generationConfig").GetProperty("thinkingConfig");
        Assert.Equal(4096, config.GetProperty("thinkingBudget").GetInt32());
        Assert.False(config.TryGetProperty("thinkingLevel", out _));
        Assert.True(config.GetProperty("includeThoughts").GetBoolean());
    }

    [Fact]
    public async Task 思考配置_3系列使用等级()
    {
        using var request = _protocol.BuildChatRequest(
            Context("gemini-3-pro-preview", new ThinkingRequest(ThinkingMode.Enabled, "high")));
        var body = await BodyOfAsync(request);

        var config = body.GetProperty("generationConfig").GetProperty("thinkingConfig");
        Assert.Equal("high", config.GetProperty("thinkingLevel").GetString());
        // 等级与预算互斥，同时传会直接报错
        Assert.False(config.TryGetProperty("thinkingBudget", out _));
    }

    [Fact]
    public async Task 关闭思考_25系列预算置零_3系列降到最低等级()
    {
        using var request25 = _protocol.BuildChatRequest(Context("gemini-2.5-flash", ThinkingRequest.Off));
        var config25 = (await BodyOfAsync(request25)).GetProperty("generationConfig").GetProperty("thinkingConfig");
        Assert.Equal(0, config25.GetProperty("thinkingBudget").GetInt32());

        using var request3 = _protocol.BuildChatRequest(Context("gemini-3-pro-preview", ThinkingRequest.Off));
        var config3 = (await BodyOfAsync(request3)).GetProperty("generationConfig").GetProperty("thinkingConfig");
        Assert.Equal("minimal", config3.GetProperty("thinkingLevel").GetString());
    }

    [Fact]
    public async Task 思考配置_两种形态绝不共存()
    {
        foreach (var model in new[] { "gemini-2.5-flash", "gemini-3-pro-preview" })
        {
            using var request = _protocol.BuildChatRequest(
                Context(model, new ThinkingRequest(ThinkingMode.Enabled, "medium", 2048)));

            var config = (await BodyOfAsync(request)).GetProperty("generationConfig").GetProperty("thinkingConfig");
            var hasBudget = config.TryGetProperty("thinkingBudget", out _);
            var hasLevel = config.TryGetProperty("thinkingLevel", out _);

            Assert.True(hasBudget ^ hasLevel, $"{model} 的思考配置同时包含预算与等级");
        }
    }

    [Theory]
    [InlineData("gemini-2.5-flash", false)]
    [InlineData("gemini-2.5-pro", false)]
    [InlineData("gemini-3-pro-preview", true)]
    [InlineData("gemini-3-flash", true)]
    public void 代际判断(string model, bool expected)
    {
        Assert.Equal(expected, GeminiProtocol.UsesThinkingLevel(model));
    }

    [Theory]
    [InlineData("xhigh", "high")]
    [InlineData("max", "high")]
    [InlineData("low", "low")]
    [InlineData(null, "medium")]
    public void 档位映射(string? input, string expected)
    {
        Assert.Equal(expected, GeminiProtocol.MapToLevel(input));
    }

    [Fact]
    public void 流解析_thought标记区分思考与正文()
    {
        const string data = """
            {"candidates":[{"content":{"parts":[{"text":"思","thought":true},{"text":"答"}]}}]}
            """;

        var result = _protocol.ParseStreamEvent(null, data, new ThinkingSpec());

        Assert.Equal("思", result.ReasoningDelta);
        Assert.Equal("答", result.ContentDelta);
    }

    [Fact]
    public void 流解析_无候选时忽略()
    {
        Assert.Equal(StreamEventResult.Ignored,
            _protocol.ParseStreamEvent(null, """{"promptFeedback":{"blockReason":"SAFETY"}}""", new ThinkingSpec()));
    }

    [Fact]
    public void 流解析_错误对象()
    {
        var result = _protocol.ParseStreamEvent(null, """{"error":{"message":"配额不足"}}""", new ThinkingSpec());

        Assert.Equal("配额不足", result.Error);
    }

    [Fact]
    public void 清单解析_去掉models前缀并剔除向量化模型()
    {
        const string json = """
            {"models":[
              {"name":"models/gemini-2.5-flash","displayName":"Flash",
               "inputTokenLimit":1000000,"outputTokenLimit":8192,
               "supportedGenerationMethods":["generateContent","countTokens"]},
              {"name":"models/text-embedding-004","supportedGenerationMethods":["embedContent"]}
            ]}
            """;

        var models = _protocol.ParseModelListResponse(json);

        var model = Assert.Single(models);
        Assert.Equal("gemini-2.5-flash", model.Id);
        Assert.Equal("Flash", model.DisplayName);
        Assert.Equal(1000000, model.ContextLength);
        Assert.Equal(8192, model.MaxOutputTokens);
    }

    [Fact]
    public void 清单地址推导()
    {
        Assert.Equal(GeminiEndpoint, GeminiProtocol.DeriveModelListUrl(GeminiEndpoint));
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models",
            GeminiProtocol.DeriveModelListUrl("https://generativelanguage.googleapis.com/v1beta/models"));
    }
}
