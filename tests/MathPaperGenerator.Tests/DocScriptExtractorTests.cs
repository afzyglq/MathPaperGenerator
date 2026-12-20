using MathPaperGenerator.Editor;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// AI 脚本提取规则的回归用例。
///
/// <para>这段逻辑从桌面窗口搬到内核时**行为逐字保留** ✓，但"逐字保留"本身需要用例来证明 ✓；
/// 更重要的是：模型输出极不稳定（带代码块 / 不带 / **被截断**），
/// 一旦提取错，用户看到的是"AI 生成的内容插不进文档" ✗ —— 这类问题极难自查 ✓</para>
/// </summary>
public class DocScriptExtractorTests
{
    [Fact]
    public void 提取约定格式的script代码块()
    {
        const string reply = """
            好的，我按你的要求出了一份：
            ```script
            # 第一次月考 · 数学
            @1 已知函数 $f(x)=x^2$
            ```
            需要我调整难度吗？
            """;

        var script = DocScriptExtractor.ExtractScriptCode(reply);

        Assert.Contains("# 第一次月考", script);
        Assert.Contains("@1", script);
        Assert.DoesNotContain("需要我调整", script);
        Assert.DoesNotContain("```", script);
    }

    [Fact]
    public void script标记大小写不敏感_且允许行尾说明()
    {
        const string reply = "```Script 以下是脚本\n# 标题\n```";

        var script = DocScriptExtractor.ExtractScriptCode(reply);

        Assert.Equal("# 标题", script);
    }

    [Fact]
    public void 没有script标记时_取最长的像脚本的代码块()
    {
        const string reply = """
            ```
            这是说明文字
            ```
            ```text
            # 标题
            @1 题目
            A. 选项一
            ```
            """;

        var script = DocScriptExtractor.ExtractScriptCode(reply);

        Assert.StartsWith("# 标题", script);
        Assert.Contains("@1 题目", script);
    }

    [Fact]
    public void 被截断的script代码块_取其后全部内容()
    {
        // 模型输出被 max_tokens 截断时，代码块**没有闭合** —— 这是最常见的失败形态之一 ✓
        const string reply = "```script\n# 标题\n@1 第一题\n@2 第二题";

        var script = DocScriptExtractor.ExtractScriptCode(reply);

        Assert.Contains("@1 第一题", script);
        Assert.Contains("@2 第二题", script);
    }

    [Fact]
    public void 没有代码块_但从寒暄里截出脚本体()
    {
        const string reply = """
            当然可以，下面是一份试卷草稿：
            # 第一次月考 · 数学
            @1 已知函数 $f(x)=x^2$
            希望有帮助。
            """;

        var script = DocScriptExtractor.ExtractScriptCode(reply);

        Assert.StartsWith("# 第一次月考", script);
        Assert.DoesNotContain("当然可以", script);
    }

    [Fact]
    public void 纯寒暄_不含任何脚本特征_返回空()
    {
        // 不能把"寒暄里出现了字母 A"之类误判成脚本 —— 这正是当初把字符级判断改成按行识别的原因 ✓
        const string reply = "你好，我可以帮你出题。请告诉我年级、知识点与题量，A 选项之类都可以指定。";

        Assert.Equal("", DocScriptExtractor.ExtractScriptCode(reply));
    }

    [Theory]
    [InlineData("# 标题")]
    [InlineData("## 二级标题")]
    [InlineData("#geo x=1")]
    [InlineData("#GEO x=1")]
    [InlineData("---")]
    [InlineData("@12 第十二题")]
    [InlineData("A. 选项一")]
    [InlineData("D. 选项四")]
    public void 脚本特征行被正确识别(string line)
    {
        Assert.True(DocScriptExtractor.IsScriptMarkerLine(line));
    }

    [Theory]
    [InlineData("这是普通说明")]
    [InlineData("#没有空格（井号后无空格，不是标题）")]
    [InlineData("@ 后面不是数字")]
    [InlineData("E. 不是选项")]
    [InlineData("A.没有空格")]
    [InlineData("")]
    public void 非脚本行不被误判(string line)
    {
        Assert.False(DocScriptExtractor.IsScriptMarkerLine(line));
    }

    [Fact]
    public void 截取脚本体_跳过前缀寒暄_保留后续全部()
    {
        const string text = "说明第一行\n说明第二行\n@1 题目\n后续内容也属于脚本";

        var body = DocScriptExtractor.TrimToScriptBody(text);

        Assert.StartsWith("@1 题目", body);
        Assert.Contains("后续内容也属于脚本", body);
        Assert.DoesNotContain("说明第一行", body);
    }

    [Fact]
    public void CRLF与单独的CR都被当作换行()
    {
        var text = "寒暄\r\n# 标题\r@1 题目";

        var body = DocScriptExtractor.TrimToScriptBody(text);

        Assert.StartsWith("# 标题", body);
        Assert.Contains("@1 题目", body);
    }

    [Fact]
    public void 空输入与空白输入返回空()
    {
        Assert.Equal("", DocScriptExtractor.ExtractScriptCode(""));
        Assert.Equal("", DocScriptExtractor.ExtractScriptCode("   \n  "));
        Assert.False(DocScriptExtractor.LooksLikeScript("   "));
    }

    [Fact]
    public void 识别文本是否像脚本()
    {
        Assert.True(DocScriptExtractor.LooksLikeScript("随便一句\n#geo x=1"));
        Assert.True(DocScriptExtractor.LooksLikeScript("随便一句\n@3 第三题"));
        Assert.False(DocScriptExtractor.LooksLikeScript("这只是一段普通的中文说明，没有任何脚本特征。"));
    }
}
