using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>非对话模型过滤测试。</summary>
public class ModelNameFilterTests
{
    [Theory]
    // 明确不是对话模型
    [InlineData("text-embedding-3-large", false)]
    [InlineData("bge-large-zh-v1.5", false)]
    [InlineData("whisper-1", false)]
    [InlineData("bge-reranker-v2-m3", false)]
    [InlineData("dall-e-3", false)]
    [InlineData("stable-diffusion-xl", false)]
    [InlineData("wanx-v1", false)]
    [InlineData("text-moderation-latest", false)]
    // 对话模型必须保留
    [InlineData("gpt-4o", true)]
    [InlineData("deepseek-reasoner", true)]
    [InlineData("moonshot-v1-128k", true)]
    [InlineData("glm-4-plus", true)]
    // 多模态 / 音频对话模型仍然可以对话，绝不能误杀
    [InlineData("qwen-vl-max", true)]
    [InlineData("gpt-4o-audio-preview", true)]
    public void 非对话模型识别(string modelId, bool expected)
    {
        Assert.Equal(expected, ModelNameFilter.IsLikelyChatModel(modelId));
    }

    [Fact]
    public void 已勾选的模型_即使命中过滤词也不会消失()
    {
        var models = new[] { new ModelInfo { Id = "whisper-1" } };

        var filtered = ModelNameFilter.Apply(models, showAll: false, includeModels: new[] { "whisper-1" });

        Assert.Single(filtered);
    }

    [Fact]
    public void 手工添加的模型_不会被过滤()
    {
        var models = new[] { new ModelInfo { Id = "whisper-custom", IsUserAdded = true } };

        Assert.Single(ModelNameFilter.Apply(models, showAll: false));
    }

    [Fact]
    public void 显示全部时_不过滤()
    {
        var models = new[]
        {
            new ModelInfo { Id = "whisper-1" },
            new ModelInfo { Id = "gpt-4o" },
        };

        Assert.Equal(2, ModelNameFilter.Apply(models, showAll: true).Count);
    }

    [Fact]
    public void 默认过滤时_隐藏非对话模型()
    {
        var models = new[]
        {
            new ModelInfo { Id = "whisper-1" },
            new ModelInfo { Id = "gpt-4o" },
        };

        var filtered = ModelNameFilter.Apply(models, showAll: false);

        Assert.Single(filtered);
        Assert.Equal("gpt-4o", filtered[0].Id);
    }
}

/// <summary>模型目录解析测试（内置快照与 models.dev 两种数据源）。</summary>
public class ModelCatalogTests
{
    [Fact]
    public void 内置快照解析()
    {
        const string json = """
            {"providers":{"demo":[
              {"id":"m1","name":"模型1","reasoning":true,"temperature":false,"context":8192,
               "efforts":["low","high"],"budgetMin":1,"budgetMax":1000}
            ]}}
            """;

        var map = AiModelCatalog.ParseSnapshot(json);
        var model = Assert.Single(map["demo"]);

        Assert.Equal("m1", model.Id);
        Assert.Equal("模型1", model.DisplayName);
        Assert.True(model.SupportsReasoning);
        Assert.False(model.SupportsTemperature);
        Assert.Equal(8192, model.ContextLength);
        Assert.Equal(new[] { "low", "high" }, model.ReasoningEfforts);
        Assert.Equal(1, model.ReasoningBudget!.Min);
        Assert.Equal(1000, model.ReasoningBudget!.Max);
        Assert.Equal(ModelListSource.BuiltInCatalog, model.Source);
    }

    [Fact]
    public void 内置快照_损坏JSON时返回空而不抛异常()
    {
        Assert.Empty(AiModelCatalog.ParseSnapshot("这不是JSON"));
    }

    [Fact]
    public void modelsdev解析_只保留认得的厂商()
    {
        const string json = """
            {
              "deepseek": {
                "models": {
                  "deepseek-chat": {"id":"deepseek-chat","reasoning":false,"temperature":true,
                                    "limit":{"context":64000,"output":8000}},
                  "deepseek-reasoner": {"id":"deepseek-reasoner","reasoning":true,
                                        "reasoning_options":[{"type":"budget_tokens","min":1024}]}
                }
              },
              "unrecognized-vendor": {"models":{"x":{"id":"x"}}}
            }
            """;

        var map = AiModelCatalog.ParseModelsDev(json);

        Assert.True(map.ContainsKey("deepseek"));
        Assert.False(map.ContainsKey("unrecognized-vendor"));

        var reasoner = map["deepseek"].First(m => m.Id == "deepseek-reasoner");
        Assert.True(reasoner.SupportsReasoning);
        Assert.Equal(1024, reasoner.ReasoningBudget!.Min);
        Assert.Equal(ModelListSource.OnlineCatalog, reasoner.Source);

        var chat = map["deepseek"].First(m => m.Id == "deepseek-chat");
        Assert.Equal(64000, chat.ContextLength);
        Assert.Equal(8000, chat.MaxOutputTokens);
    }

    [Fact]
    public void modelsdev解析_effort型推理选项()
    {
        const string json = """
            {"openai":{"models":{"m":{"id":"m","reasoning":true,
              "reasoning_options":[{"type":"effort","values":["low","medium","high"]}]}}}}
            """;

        var map = AiModelCatalog.ParseModelsDev(json);

        Assert.Equal(new[] { "low", "medium", "high" }, map["openai"][0].ReasoningEfforts);
    }

    [Fact]
    public void 内置快照资源_已嵌入且可读取到主要厂商()
    {
        var lookup = AiModelCatalog.GetModels("deepseek");

        Assert.NotEmpty(lookup.Models);
        Assert.Contains(lookup.Models, m => m.Id == "deepseek-reasoner");
    }

    [Fact]
    public void 未知厂商_返回空清单而不是抛异常()
    {
        var lookup = AiModelCatalog.GetModels("not-a-provider");

        Assert.Empty(lookup.Models);
        Assert.Equal(ModelListSource.Unknown, lookup.Source);
    }
}

/// <summary>厂商注册表测试：内置定义、端点归属推断、协议映射。</summary>
public class ProviderRegistryTests
{
    [Fact]
    public void 内置厂商_Id唯一()
    {
        var ids = AiProviderRegistry.BuiltIn.Select(p => p.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void 内置厂商_都指向存在的思考形态()
    {
        foreach (var provider in AiProviderRegistry.BuiltIn)
            Assert.NotNull(AiThinkingSpecs.Find(provider.ThinkingSpecId));
    }

    [Fact]
    public void 按端点推断厂商归属()
    {
        Assert.Equal("deepseek",
            AiProviderRegistry.FindByEndpoint("https://api.deepseek.com/chat/completions")?.Id);
        Assert.Equal("kimi",
            AiProviderRegistry.FindByEndpoint("https://api.moonshot.cn/v1/chat/completions")?.Id);
        Assert.Equal("openrouter",
            AiProviderRegistry.FindByEndpoint("https://openrouter.ai/api/v1/chat/completions")?.Id);
    }

    [Fact]
    public void 兼容端点不会被误判为原生协议()
    {
        // Gemini 兼容端点路径里含 "openai"，但不能被识别成 OpenAI 官方
        var provider = AiProviderRegistry.FindByEndpoint(
            "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions");

        Assert.NotNull(provider);
        Assert.Equal("gemini-compat", provider!.Id);
        Assert.Equal(AiProtocolKind.OpenAiCompat, provider.ProtocolKind);
    }

    [Fact]
    public void 未知端点_推断结果为null()
    {
        Assert.Null(AiProviderRegistry.FindByEndpoint("https://unknown.example.invalid/v1/chat/completions"));
        Assert.Null(AiProviderRegistry.FindByEndpoint(""));
    }

    [Fact]
    public void 火山方舟_标记为无法自动获取模型清单()
    {
        // 其模型列表需 AK/SK 签名的 OpenAPI，用 API Key 调不通，应直接回退目录
        var provider = AiProviderRegistry.Find("doubao");

        Assert.NotNull(provider);
        Assert.False(provider!.SupportsModelList);
    }

    [Fact]
    public void 协议字符串与枚举可往返()
    {
        foreach (var kind in new[]
                 {
                     AiProtocolKind.OpenAiCompat,
                     AiProtocolKind.AnthropicMessages,
                     AiProtocolKind.GeminiGenerateContent,
                 })
        {
            var id = kind.ToId();
            Assert.True(AiProtocolCapabilities.TryParseProtocol(id, out var parsed));
            Assert.Equal(kind, parsed);
        }
    }

    [Fact]
    public void 无法识别的协议字符串_解析失败()
    {
        Assert.False(AiProtocolCapabilities.TryParseProtocol("no-such-protocol", out _));

        // 宽松解析用于读历史配置，回退到兼容形态而不是崩溃
        Assert.Equal(AiProtocolKind.OpenAiCompat, AiProtocolCapabilities.ParseProtocol("no-such-protocol"));
    }

    [Fact]
    public void 鉴权方式按协议区分()
    {
        Assert.Equal(AiAuthStyle.Bearer, AiProtocolCapabilities.AuthOf(AiProtocolKind.OpenAiCompat));
        Assert.Equal(AiAuthStyle.XApiKey, AiProtocolCapabilities.AuthOf(AiProtocolKind.AnthropicMessages));
        Assert.Equal(AiAuthStyle.XGoogApiKey, AiProtocolCapabilities.AuthOf(AiProtocolKind.GeminiGenerateContent));
    }
}
