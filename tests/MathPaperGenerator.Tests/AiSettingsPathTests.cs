using System.IO;
using MathPaperGenerator.Services;
using MathPaperGenerator.Services.Ai;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// AI 配置**落盘位置**的回归守护。
///
/// <para>背景：`AiSettingsService` 曾经把路径写死成 <c>Environment.SpecialFolder.LocalApplicationData</c>，
/// 而且算在 <c>static readonly</c> 字段里（类型初始化时求值一次）——
/// Android 上这个 API 的语义不成立，且之后再配置 <see cref="AppPaths"/> 也不生效 ✗。
/// 这条用例把"配置必须跟随 AppPaths"钉死 ✓</para>
/// </summary>
public class AiSettingsPathTests
{
    [Fact]
    public void AI配置路径_跟随AppPaths_而不是写死用户目录()
    {
        var original = AppPaths.LocalApplicationData;
        var sandbox = Path.Combine(Path.GetTempPath(), "mtg-ai-settings-" + Guid.NewGuid().ToString("N"));

        try
        {
            AppPaths.Configure(sandbox);

            Assert.Equal(
                Path.Combine(sandbox, AppPaths.FolderName, "ai_settings.json"),
                AiSettingsService.SettingsPath);

            // 迁移前的留存副本同样必须跟随（它此前也是类型初始化时求值的 ✗）
            Assert.Equal(
                Path.Combine(sandbox, AppPaths.FolderName, "ai_settings.legacy.json"),
                AiSettingsService.LegacyBackupPath);
        }
        finally
        {
            // AppPaths 是**全局静态入口**（刻意不改成依赖注入，理由见其类型说明），
            // 因此测试必须还原它，否则会串到其它用例 ✗
            AppPaths.Configure(original);
        }
    }
}
