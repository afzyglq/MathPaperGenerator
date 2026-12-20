using System;
using System.Collections.Generic;
using System.Reflection;
using MathPaperGenerator.Editor;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 约束"送给 AI 的提示词必须与解析器实际支持的语法一致"。
///
/// <para><b>为什么需要这条测试</b>：3D 子系统上线后，AI 仍然只会画平面几何 ——
/// 因为 <c>#geo{}` 的用法写在提示词里，而 `#geo3d{}` 没人告诉它。
/// 用户看到的现象是"AI 不会用立体几何"，但根因不在模型，而在提示词缺了这一段。</para>
///
/// <para>更麻烦的是这类缺失**不会报错**：AI 会安安静静地继续用 2D 画法，
/// 或者给出一个解析不了的脚本。因此用一条"指令清单必须在教程里全部出现"的测试守住它 ——
/// 以后往解析器里加指令却忘了同步提示词，这里会立刻失败。</para>
/// </summary>
public class DocScriptAiPromptTests
{
    /// <summary>
    /// 3D 解析器支持的全部指令关键字（与 <c>GeoScriptParser3D</c> 的分发分支一一对应）。
    ///
    /// <para>这是一份**刻意写死**的清单：它的作用就是当解析器新增指令时逼人回来更新它，
    /// 从而顺带检查提示词是否也补上了。</para>
    /// </summary>
    private static readonly string[] ParserCommands =
    {
        "range", "grid", "label", "tick",
        "P ", "S A-B", "L A-B", "ray A-B", "vec A-B", "poly ",
        "C O", "sphere", "cyl O", "cone O",
        "f z=", "curve (", "surf (", "g ", "res ",
        // 线型关键字：与平面几何写法一致
        "S A-B dashed", "S A-B dotted",
    };

    [Fact]
    public void AI教程必须写明立体几何块类型()
    {
        var tutorial = DocScriptPrompt.GetApiTutorialText();

        Assert.Contains("#geo3d", tutorial);

        // 三种对齐写法都要给出，否则 AI 只会用默认对齐
        Assert.Contains("#geo3d[left]", tutorial);
        Assert.Contains("#geo3d[center]", tutorial);
        Assert.Contains("#geo3d[right]", tutorial);
    }

    [Fact]
    public void AI教程必须包含全部3D指令()
    {
        var tutorial = DocScriptPrompt.GetApiTutorialText();

        foreach (var command in ParserCommands)
        {
            Assert.True(tutorial.Contains(command, StringComparison.Ordinal),
                $"AI 教程里缺少 3D 指令「{command}」。"
                + "解析器支持它但没教给 AI，AI 就不会用它（且不会报错，只会悄悄改用 2D 画法）。");
        }
    }

    /// <summary>
    /// 教程必须说明"3D 点要写三个坐标"——这是 2D 与 3D 最容易混淆的一点，
    /// 写错会让整个块解析失败。
    /// </summary>
    [Fact]
    public void AI教程必须强调3D点写三坐标()
    {
        var tutorial = DocScriptPrompt.GetApiTutorialText();

        Assert.Contains("P 名(x,y,z)", tutorial);
        Assert.Contains("三元坐标", tutorial);
    }

    /// <summary>
    /// 系统提示词里的行为约束必须覆盖三件会真实出错的事：
    /// 用错块类型、块内混用 2D/3D 指令、以及把平面题画成立体图。
    /// </summary>
    [Fact]
    public void 系统提示词必须包含立体几何约束()
    {
        var prompt = InvokeBuildSystemPrompt();

        Assert.Contains("#geo3d", prompt);
        Assert.Contains("立体几何", prompt);

        // 块类型不能混：3D 用 #geo3d、2D 用 #geo
        Assert.Contains("不能互换", prompt);

        // 明确禁止滥用：平面几何题仍用 #geo
        Assert.Contains("平面几何题目仍用 #geo", prompt);

        // 必须写全三个坐标
        Assert.Contains("P A(0,0,0)", prompt);
    }

    /// <summary>
    /// 提示词里的反引号、花括号等都不应破坏脚本标记的完整性；
    /// 这里只做一个基本健全性检查：提示词非空且包含 2D 与 3D 两种块。
    /// </summary>
    [Fact]
    public void 系统提示词同时包含2D与3D块说明()
    {
        var prompt = InvokeBuildSystemPrompt();

        Assert.False(string.IsNullOrWhiteSpace(prompt));
        Assert.Contains("#geo{", prompt);
        Assert.Contains("#geo3d{", prompt);
    }

    /// <summary>
    /// 少样本示例里必须出现一个**完整可用**的 #geo3d 块。
    ///
    /// <para>规则和指令表告诉 AI "能这么写"，而示例告诉它"成品长什么样"。
    /// 只有规则没有示例时，AI 往往仍退回它更熟悉的 2D 画法。</para>
    /// </summary>
    [Fact]
    public void AI教程的完整示例必须含立体几何块()
    {
        var tutorial = DocScriptPrompt.GetApiTutorialText();

        // 示例中的立体几何题目（正方体体对角线）
        Assert.Contains("@2 如图，在棱长为 2 的正方体", tutorial);
        Assert.Contains("S A-C1", tutorial);

        // 同一个完整示例里必须两种块都有，才能体现"它们可以共存于一份试卷"
        Assert.Contains("#geo{", tutorial);
        Assert.Contains("#geo3d{", tutorial);

        // 填空题示例不能被挤掉（曾经在补 3D 示例时误删过）
        Assert.Contains("## 三、填空题", tutorial);
    }

    /// <summary>
    /// 提示词必须写明 LaTeX 支持范围。
    ///
    /// <para>这是根因侧的修复：<c>\ </c>、<c>\quad</c>、<c>cases</c> 这些写法之所以出现在
    /// 用户看到的脚本里，是因为提示词从没说过支持边界。只修渲染器（加规范化层）能救回来一部分，
    /// 但 <c>matrix</c>/<c>array</c>/<c>cases</c> 这类环境**无法**用替换救回，
    /// 只能靠一开始就不生成。</para>
    /// </summary>
    [Fact]
    public void 系统提示词必须写明LaTeX支持范围()
    {
        var prompt = InvokeBuildSystemPrompt();

        // 完全无法渲染的环境必须点名（这些无法用规范化救回）
        foreach (var banned in new[] { "matrix", "bmatrix", "vmatrix", "array", "cases", "aligned", "equation" })
            Assert.Contains(banned, prompt);

        // 实际影响最大的一条写法必须点名
        Assert.Contains("反斜杠+空格", prompt);

        // 分段函数不能用 cases，必须给出替代做法
        Assert.Contains("分情况", prompt);

        // 推荐写法要成体系地给出
        Assert.Contains(@"\dfrac", prompt);
        Assert.Contains(@"\Rightarrow", prompt);
        Assert.Contains("pmatrix", prompt);
    }

    /// <summary>
    /// <b>提示词推荐的写法必须真的能渲染。</b>
    ///
    /// <para>这是一条交叉一致性检查：提示词与渲染器是两处独立维护的支持范围清单，
    /// 一旦提示词推荐了渲染器不认识的命令，AI 会稳定地生成渲染失败的公式，
    /// 而两边各自的测试都是绿的 —— 只有把两者对起来测才能发现。</para>
    /// </summary>
    [Fact]
    public void 提示词推荐的命令都能渲染()
    {
        var recommended = new[]
        {
            @"\frac{a}{b}", @"\dfrac{a}{b}", @"\binom{n}{k}", @"\sqrt{a}", @"\sqrt[3]{a}",
            @"a \ge b", @"a \geq b", @"a \le b", @"a \leq b", @"a \ne b", @"a \neq b",
            @"a \approx b", @"a \equiv b", @"a \pm b", @"a \mp b", @"a \times b",
            @"a \div b", @"a \cdot b",
            @"A \cup B", @"A \cap B", @"A \subset B", @"A \subseteq B", @"A \supset B",
            @"A \supseteq B", @"a \in A", @"a \notin A", @"\emptyset", @"A \setminus B",
            @"a \to b", @"a \rightarrow b", @"a \leftarrow b", @"a \leftrightarrow b",
            @"a \Rightarrow b", @"a \Leftarrow b", @"a \Leftrightarrow b",
            @"\angle ABC", @"\triangle ABC", @"AB \perp CD", @"a \parallel b",
            @"a \sim b", @"a \cong b", @"\odot O", @"90^{\circ}",
            @"\sum_{i=1}^{n} i", @"\prod_{i=1}^{n} i", @"\int_{0}^{1} f(x) dx", @"\lim_{x \to 0} f(x)",
            @"\overline{AB}", @"\underline{AB}", @"\vec{a}", @"\hat{a}", @"\bar{a}", @"\widehat{ABC}",
            @"\lfloor x \rfloor", @"\lceil x \rceil", @"a \cdots b", @"a \ldots b",
            @"\alpha", @"\beta", @"\theta", @"\pi", @"\lambda",
            @"\left( \frac{a}{b} \right)", @"\text{当且仅当}", @"\mathrm{d}x",
            @"\begin{pmatrix} a & b \\ c & d \end{pmatrix}",
            @"\begin{align} a &= b \\ c &= d \end{align}",
        };

        var failures = new List<string>();

        foreach (var latex in recommended)
        {
            if (!LatexRenderService.TryParse(latex, out var normalized, out var error, out var repairs))
                failures.Add($"{latex}\n        原因：{error}\n        规范化后：{normalized}");
            else if (repairs.Count > 0)
                failures.Add($"{latex}\n        该写法只靠降级才渲染出来（产生了 [?] 占位）："
                             + string.Join("、", repairs));
        }

        Assert.True(failures.Count == 0,
            "提示词推荐了渲染器不认识的命令（AI 会稳定地生成渲染失败的公式）：\n  "
            + string.Join("\n  ", failures));
    }

    /// <summary>
    /// 通过反射调用私有的 <c>BuildSystemPrompt</c>。
    ///
    /// <para>静态方法不需要构造窗口实例，因此这个测试不需要 Application 宿主，
    /// 也不会受窗口 XAML 资源解析的影响。</para>
    /// </summary>
    private static string InvokeBuildSystemPrompt()
    {
        return DocScriptPrompt.BuildSystemPrompt();
    }
}
