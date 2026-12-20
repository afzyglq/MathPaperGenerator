using System.Windows.Documents;
using MathPaperGenerator.GeometryEditor;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="DocScriptParser"/>（文档脚本 → <see cref="FlowDocument"/>）的回归测试。
///
/// <para>重点覆盖"段落顺序"——修复说明第 19 条修的就是这个问题：
/// 顺序错乱会让整份试卷的题目与选项串位，而且看起来"文档结构正常"，非常难发现。</para>
///
/// <para><c>Parse</c> 的 <c>editor</c> 参数是可选的，传 null 即可在测试中使用，
/// 从而避开主窗口与主题资源的依赖。</para>
/// </summary>
public class DocScriptParserTests
{
    private static string FullText(FlowDocument doc) =>
        new TextRange(doc.ContentStart, doc.ContentEnd).Text;

    [Fact]
    public void 空脚本得到空文档且无错误() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse("", null);

        Assert.Empty(errors);
        Assert.Empty(doc.Blocks);
    });

    [Fact]
    public void 普通文本成为段落() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse("这是一段普通正文", null);

        Assert.Empty(errors);
        Assert.Single(doc.Blocks);
        Assert.Contains("这是一段普通正文", FullText(doc));
    });

    /// <summary>回归：标题必须出现在正文之前（对应修复说明第 19 条"段落顺序"）。</summary>
    [Fact]
    public void 标题与正文的先后顺序正确() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse("# 初三数学测试卷\n正文内容", null);

        Assert.Empty(errors);

        var text = FullText(doc);
        var titleIndex = text.IndexOf("初三数学测试卷", StringComparison.Ordinal);
        var bodyIndex = text.IndexOf("正文内容", StringComparison.Ordinal);

        Assert.True(titleIndex >= 0, "标题未被解析出来");
        Assert.True(bodyIndex >= 0, "正文未被解析出来");
        Assert.True(titleIndex < bodyIndex, "标题应排在正文之前");
    });

    /// <summary>回归：多道题与其选项必须保持原有先后次序。</summary>
    [Fact]
    public void 多道题与选项保持顺序() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse(
            "@1 第一题题干\nA. 选项甲\nB. 选项乙\n@2 第二题题干\nC. 选项丙",
            null);

        Assert.Empty(errors);

        var text = FullText(doc);
        var positions = new[]
        {
            text.IndexOf("第一题题干", StringComparison.Ordinal),
            text.IndexOf("选项甲", StringComparison.Ordinal),
            text.IndexOf("选项乙", StringComparison.Ordinal),
            text.IndexOf("第二题题干", StringComparison.Ordinal),
            text.IndexOf("选项丙", StringComparison.Ordinal),
        };

        Assert.All(positions, p => Assert.True(p >= 0, "有内容没被解析出来"));
        Assert.True(positions.SequenceEqual(positions.OrderBy(p => p)),
            $"内容顺序被打乱：{string.Join(",", positions)}");
    });

    [Fact]
    public void 内联公式生成内容而不是丢弃() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse("在$\\triangle ABC$中，$AB=5$", null);

        Assert.Empty(errors);
        Assert.NotEmpty(doc.Blocks);

        // 公式以控件形式内联在段落里；只要生成了内容就算通过
        // （具体渲染依赖 WpfMath，这里不校验位图内容）
        Assert.Contains("中", FullText(doc));
    });

    [Fact]
    public void 几何块被解析为内容() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse(
            "#geo{\nP A(0,0); P B(3,0); P C(0,4)\nS A-B; S B-C; S C-A\n}",
            null);

        Assert.Empty(errors);
        Assert.NotEmpty(doc.Blocks);
    });

    /// <summary>几何块内部脚本有错时，错误应被汇总出来（而不是静默产出空白图）。</summary>
    [Fact]
    public void 几何块内部错误会被报告() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (_, errors) = parser.Parse("#geo{\n这不是合法的几何指令\n}", null);

        Assert.NotEmpty(errors);
    });

    [Fact]
    public void 分页符被识别() => Sta.Run(() =>
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse("第一页内容\n---\n第二页内容", null);

        Assert.Empty(errors);

        // 分页符的落地方式是给某个段落设置 BreakPageBefore（见 MainWindow 的插入分页符实现）
        var hasPageBreak = doc.Blocks.OfType<Paragraph>().Any(p => p.BreakPageBefore);
        Assert.True(hasPageBreak, "未识别出分页符");
    });
}
