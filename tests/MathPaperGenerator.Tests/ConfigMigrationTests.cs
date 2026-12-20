using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 旧配置迁移测试。这是本次重构风险最高的部分：
/// 用户已保存的模型与密钥一个都不能丢，行为也不能退化。
/// </summary>
public class ConfigMigrationTests
{
    private const string DeepSeekEndpoint = "https://api.deepseek.com/chat/completions";
    private const string UnknownEndpoint = "https://relay.example.invalid/v1/chat/completions";

    private static LegacyAiModel Legacy(
        string id,
        string name,
        string endpoint,
        string model,
        string style = "",
        string key = "sk-1")
        => new()
        {
            Id = id,
            Name = name,
            Endpoint = endpoint,
            ApiKey = key,
            Model = model,
            ThinkingStyle = style,
        };

    [Fact]
    public void 空配置_返回空结果且不抛异常()
    {
        var settings = AiConfigMigration.FromLegacy(null, null);

        Assert.Empty(settings.Providers);
        Assert.Null(settings.SelectedProviderId);
        Assert.Null(settings.SelectedModelId);
    }

    [Fact]
    public void 单条配置_升格为一个服务商加一个模型()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "我的 DeepSeek", DeepSeekEndpoint, "deepseek-chat", "deepseek"),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        var provider = Assert.Single(settings.Providers);
        Assert.Equal(new[] { "deepseek-chat" }, provider.EnabledModels);
        Assert.Equal("sk-1", provider.ApiKey);
        Assert.Equal("deepseek", provider.RegistryId);
        Assert.Equal(AiProtocolCapabilities.OpenAiCompatId, provider.Protocol);
    }

    [Fact]
    public void 同一服务商多个模型_合并为一条_密钥只留一份()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "DeepSeek", DeepSeekEndpoint, "deepseek-chat", "deepseek"),
            Legacy("b", "DeepSeek", DeepSeekEndpoint, "deepseek-reasoner", "deepseek"),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        var provider = Assert.Single(settings.Providers);
        Assert.Equal(new[] { "deepseek-chat", "deepseek-reasoner" }, provider.EnabledModels);
        Assert.Equal(2, provider.ManualModels.Count);
    }

    [Fact]
    public void 同一端点不同密钥_不合并_避免丢失密钥()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "账号A", DeepSeekEndpoint, "deepseek-chat", key: "sk-a"),
            Legacy("b", "账号B", DeepSeekEndpoint, "deepseek-chat", key: "sk-b"),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        Assert.Equal(2, settings.Providers.Count);
        Assert.Contains(settings.Providers, p => p.ApiKey == "sk-a");
        Assert.Contains(settings.Providers, p => p.ApiKey == "sk-b");
    }

    [Fact]
    public void 未知端点_不注入思考参数_避免打挂中转服务()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "中转", UnknownEndpoint, "gpt-4o-mini"),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        var provider = Assert.Single(settings.Providers);
        Assert.Equal(AiThinkingSpecs.NoneId, provider.ThinkingSpecId);
        Assert.Equal("", provider.RegistryId);
    }

    [Fact]
    public void 旧版deepseek标记_映射为对应思考形态()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "DeepSeek", DeepSeekEndpoint, "deepseek-chat", "deepseek"),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        Assert.Equal(AiThinkingSpecs.ThinkingTypeEffortId, settings.Providers[0].ThinkingSpecId);
    }

    [Fact]
    public void 旧版选中模型_迁移为服务商与模型的二元选择()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "DeepSeek", DeepSeekEndpoint, "deepseek-chat", "deepseek"),
            Legacy("b", "DeepSeek", DeepSeekEndpoint, "deepseek-reasoner", "deepseek"),
        };

        var settings = AiConfigMigration.FromLegacy(models, "b");

        Assert.Equal(settings.Providers[0].Id, settings.SelectedProviderId);
        Assert.Equal("deepseek-reasoner", settings.SelectedModelId);
    }

    [Fact]
    public void 端点尾斜杠差异_归一化后视为同一服务商()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "D", DeepSeekEndpoint, "deepseek-chat", "deepseek"),
            Legacy("b", "D", DeepSeekEndpoint + "/", "deepseek-reasoner", "deepseek"),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        var provider = Assert.Single(settings.Providers);
        Assert.Equal(2, provider.EnabledModels.Count);
    }

    [Fact]
    public void 缺少模型ID的条目_不崩溃且仍生成服务商()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "D", DeepSeekEndpoint, ""),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        var provider = Assert.Single(settings.Providers);
        Assert.Empty(provider.EnabledModels);
    }

    [Fact]
    public void 完全空白的条目_被跳过()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "", "", ""),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);

        Assert.Empty(settings.Providers);
    }

    [Fact]
    public void 迁移后的模型_全部登记为手工模型_不会因刷新清单而丢失()
    {
        var models = new List<LegacyAiModel>
        {
            Legacy("a", "DeepSeek", DeepSeekEndpoint, "my-custom-model", "deepseek"),
        };

        var settings = AiConfigMigration.FromLegacy(models, null);
        var provider = settings.Providers[0];

        Assert.Contains(provider.ManualModels, m => m.Id == "my-custom-model");
        Assert.Equal(ModelListSource.Manual, provider.ManualModels[0].Source);

        // 即便之后有了实时清单，该方法也应同时给出两者
        provider.Discovered = new ModelListCache
        {
            Source = ModelListSource.Live,
            FetchedAtUtc = DateTime.UtcNow,
            Models = new List<ModelInfo> { new() { Id = "deepseek-chat" } },
        };

        var selectable = MathPaperGenerator.Services.AiSettingsService.GetSelectableModels(provider);

        Assert.Contains(selectable, m => m.Id == "my-custom-model");
        Assert.Contains(selectable, m => m.Id == "deepseek-chat");
    }

    [Fact]
    public void 端点归一化_去空白与尾斜杠()
    {
        Assert.Equal("https://a.com/v1", AiConfigMigration.NormalizeEndpoint("  https://a.com/v1///  "));
        Assert.Equal("", AiConfigMigration.NormalizeEndpoint(null));
    }
}
