using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 工程文件扩展名（<c>.mtg</c>）的契约测试。
///
/// <para><b>为什么要改扩展名</b>：<c>.mpg</c> 是 MPEG 视频的标准扩展名，
/// 在 Windows 上常被播放器抢先关联 —— 双击工程文件会被拿去放视频，
/// 安装程序注册的关联也会和其它软件反复争夺。</para>
///
/// <para><b>但老工程必须仍然打得开</b>：改用 <c>.mtg</c> 之前保存的工程全是 <c>.mpg</c>，
/// 不认它等于让用户的老文件"文件还在、程序说不是我的文件"。
/// 这两条要求必须同时成立，因此这里把它们都钉住。</para>
/// </summary>
public class ProjectExtensionTests
{
    [Fact]
    public void 主扩展名是mtg() => Assert.Equal(".mtg", ProjectService.ProjectExtension);

    [Fact]
    public void 历史扩展名是mpg() => Assert.Equal(".mpg", ProjectService.LegacyProjectExtension);

    /// <summary>
    /// 项目里**只有一个地方**定义扩展名。命令行打开、拖放到 exe、文件对话框三条入口
    /// 都读同一份常量，避免出现"某个入口支持老扩展名、另一个不支持"的分歧。
    /// </summary>
    [Theory]
    [InlineData(@"C:\a\试卷.mtg", true)]
    [InlineData(@"C:\a\试卷.MTG", true)]      // Windows 上大小写不敏感，两种都得认
    [InlineData(@"C:\a\老试卷.mpg", true)]    // 历史扩展名必须仍可打开
    [InlineData(@"C:\a\老试卷.MPG", true)]
    [InlineData(@"C:\a\文档.xaml", false)]
    [InlineData(@"C:\a\视频.mp4", false)]
    [InlineData(@"C:\a\无扩展名", false)]
    [InlineData(@"C:\a\.mtg.txt", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void 只有工程文件扩展名被接受(string? path, bool expected) =>
        Assert.Equal(expected, ProjectService.IsProjectFile(path));

    /// <summary>
    /// 保存过滤器**不得**包含历史扩展名：否则用户会继续产生 <c>.mpg</c> 工程，
    /// 而改用 <c>.mtg</c> 的目的正是摆脱这个扩展名。
    /// 打开过滤器则必须包含它，否则用户选不到自己的老工程。
    /// </summary>
    [Fact]
    public void 保存过滤器不含历史扩展名而打开过滤器包含()
    {
        Assert.Contains(ProjectService.ProjectExtension, ProjectService.SaveFilter);
        Assert.DoesNotContain(ProjectService.LegacyProjectExtension, ProjectService.SaveFilter);

        Assert.Contains(ProjectService.ProjectExtension, ProjectService.OpenFilter);
        Assert.Contains(ProjectService.LegacyProjectExtension, ProjectService.OpenFilter);
    }

    [Fact]
    public void 默认文件名使用主扩展名() =>
        Assert.EndsWith(ProjectService.ProjectExtension, ProjectService.DefaultFileName);

    /// <summary>
    /// 过滤器里的多个通配符用分号分隔 —— 写成逗号或空格 WPF 都不会报错，
    /// 只会静默地不匹配，用户表现为"老工程在对话框里看不见"。
    /// </summary>
    [Fact]
    public void 打开过滤器的多个通配符用分号分隔()
    {
        var patterns = ProjectService.OpenFilter.Split('|')[1];

        Assert.Contains(";", patterns);
        Assert.DoesNotContain(",", patterns);
        Assert.DoesNotContain(" ", patterns);
    }
}
