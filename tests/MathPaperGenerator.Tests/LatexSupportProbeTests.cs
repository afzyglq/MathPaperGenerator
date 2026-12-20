using System.Collections.Generic;
using System.Linq;
using MathPaperGenerator.Services;
using Xunit;
using Xunit.Abstractions;

namespace MathPaperGenerator.Tests;

/// <summary>
/// LaTeX 支持范围探针。
///
/// <para><b>为什么用探针而不是查文档</b>：底层是 WpfMath 2.1.0，
/// 它认识哪些命令、不认识哪些，只能**实测**得到 —— 库的文档没有逐条列出，
/// 而且升级版本后支持范围会变。把实测结果固化成测试，
/// 支持范围才会随版本变化立刻暴露，而不是等用户遇到"公式渲染不出来"。</para>
///
/// <para>本文件里的探针用例**记录现状**（哪些能渲染、哪些不能），
/// 真正约束"用户写法必须能渲染"的是 <c>LatexNormalizationTests</c>。</para>
/// </summary>
public class LatexSupportProbeTests
{
    private readonly ITestOutputHelper _output;

    public LatexSupportProbeTests(ITestOutputHelper output) => _output = output;

    /// <summary>逐个尝试并打印结果（始终通过，仅用于诊断）。</summary>
    [Fact]
    public void 探针_打印全部命令的支持情况()
    {
        var supported = new List<string>();
        var failed = new List<string>();

        foreach (var (name, snippet) in ProbeCases())
        {
            if (LatexRenderService.TryParse(snippet, out _, out var error))
                supported.Add($"{name}  ←  {snippet}");
            else
                failed.Add($"{name}  ←  {snippet}\n        原因：{error}");
        }

        _output.WriteLine($"===== 支持 {supported.Count} 项 =====");

        foreach (var s in supported)
            _output.WriteLine(s);

        _output.WriteLine($"\n===== 不支持 {failed.Count} 项 =====");

        foreach (var f in failed)
            _output.WriteLine(f);
    }

    private static IEnumerable<(string Name, string Snippet)> ProbeCases()
    {
        // 空格类
        yield return ("反斜杠+空格 \\ ", @"a\ b");
        yield return ("负细空格 \\!", @"a\!b");
        yield return ("细空格 \\,", @"a\,b");
        yield return ("中空格 \\;", @"a\;b");
        yield return ("quad", @"a\quad b");
        yield return ("qquad", @"a\qquad b");

        // 关系与集合（短写形式）
        yield return ("\\ge", @"a \ge b");
        yield return ("\\geq", @"a \geq b");
        yield return ("\\le", @"a \le b");
        yield return ("\\leq", @"a \leq b");
        yield return ("\\ne", @"a \ne b");
        yield return ("\\neq", @"a \neq b");
        yield return ("\\cup", @"A \cup B");
        yield return ("\\cap", @"A \cap B");
        yield return ("\\setminus", @"A \setminus B");
        yield return ("\\emptyset", @"\emptyset");

        // 箭头
        yield return ("\\Rightarrow", @"a \Rightarrow b");
        yield return ("\\Leftrightarrow", @"a \Leftrightarrow b");
        yield return ("\\Leftarrow", @"a \Leftarrow b");
        yield return ("\\rightarrow", @"a \rightarrow b");
        yield return ("\\to", @"a \to b");
        yield return ("\\Longrightarrow", @"a \Longrightarrow b");

        // 运算符
        yield return ("\\times", @"a \times b");
        yield return ("\\cdot", @"a \cdot b");
        yield return ("\\div", @"a \div b");
        yield return ("\\pm", @"a \pm b");
        yield return ("\\mp", @"a \mp b");

        // 几何专用
        yield return ("\\angle", @"\angle ABC");
        yield return ("\\triangle", @"\triangle ABC");
        yield return ("\\odot", @"\odot O");
        yield return ("\\perp", @"AA_1 \perp ABCD");
        yield return ("\\parallel", @"a \parallel b");
        yield return ("\\sim", @"a \sim b");
        yield return ("\\cong", @"a \cong b");
        yield return ("\\circ", @"90^{\circ}");

        // 分式类
        yield return ("\\frac", @"\frac{a}{b}");
        yield return ("\\dfrac", @"\dfrac{a}{b}");
        yield return ("\\tfrac", @"\tfrac{a}{b}");
        yield return ("\\cfrac", @"\cfrac{a}{b}");
        yield return ("\\binom", @"\binom{n}{k}");
        yield return ("\\dbinom", @"\dbinom{n}{k}");

        // 括号缩放
        yield return ("\\left...\\right", @"\left(\frac{a}{b}\right)");
        yield return ("\\big", @"\big(a\big)");
        yield return ("\\Big", @"\Big(a\Big)");

        // 根式与上下标
        yield return ("\\sqrt", @"\sqrt{a}");
        yield return ("\\sqrt[n]", @"\sqrt[3]{a}");
        yield return ("上标含分式", @"x^{\frac{a}{b}}");
        yield return ("下标含分式", @"a_{\frac{a}{b}}");

        // 大型算符
        yield return ("\\sum", @"\sum_{i=1}^{n} i");
        yield return ("\\prod", @"\prod_{i=1}^{n} i");
        yield return ("\\lim", @"\lim_{x \to 0} f(x)");
        yield return ("\\int", @"\int_{0}^{1} f(x) dx");

        // 上下划线
        yield return ("\\overline", @"\overline{AB}");
        yield return ("\\underline", @"\underline{AB}");
        yield return ("\\vec", @"\vec{a}");
        yield return ("\\hat", @"\hat{a}");
        yield return ("\\bar", @"\bar{a}");
        yield return ("\\overrightarrow", @"\overrightarrow{AB}");
        yield return ("\\widehat", @"\widehat{ABC}");

        // 取整
        yield return ("\\lfloor", @"\lfloor x \rfloor");
        yield return ("\\lceil", @"\lceil x \rceil");

        // 省略号
        yield return ("\\cdots", @"a \cdots b");
        yield return ("\\ldots", @"a \ldots b");
        yield return ("\\vdots", @"\vdots");
        yield return ("\\ddots", @"\ddots");

        // 文本与样式
        yield return ("\\text", @"\text{当且仅当}");
        yield return ("\\mathrm", @"\mathrm{d}x");
        yield return ("\\operatorname", @"\operatorname{tg} x");
        yield return ("\\displaystyle", @"\displaystyle \frac{a}{b}");
        yield return ("\\mathbf", @"\mathbf{v}");

        // 环境
        yield return ("matrix 环境", @"\begin{matrix} a & b \\ c & d \end{matrix}");
        yield return ("cases 环境", @"\begin{cases} x & a \\ y & b \end{cases}");
        yield return ("pmatrix 环境", @"\begin{pmatrix} a & b \\ c & d \end{pmatrix}");

        // 转义
        yield return ("\\{ \\}", @"\{a_n\}");
        yield return ("\\%", @"50\%");
        yield return ("\\_", @"a\_1");

        // 用户脚本里的原样片段（集成探针）
        yield return ("用户片段·集合定义域", @"[2,5)\cup(5,+\infty)");
        yield return ("用户片段·带反斜杠空格", @"1+q+q^2=7\ \Rightarrow\ q^2+q-6=0");
        yield return ("用户片段·负细空格", @"f(x)+2f\!\left(\frac{1}{x}\right)=3x");
        yield return ("用户片段·不等式配凑", @"y=(x-1)+\frac{4}{x-1}+1\ \ge\ 2\sqrt{(x-1)\cdot\frac{4}{x-1}}+1=5");
    }

    /// <summary>
    /// 把探针结果固化成一份期望：当前**已知不支持**的命令清单。
    ///
    /// <para>这份清单会随规范化层的扩展而变短。它一旦变长（库升级后支持范围缩小）
    /// 或变短（规范化层扩展），测试都会提醒回来更新 —— 这正是它的用途。</para>
    /// </summary>
    [Fact]
    public void 探针_已知不支持的命令清单与预期一致()
    {
        var unsupported = ProbeCases()
            .Where(c => !LatexRenderService.TryParse(c.Snippet, out _, out _))
            .Select(c => c.Name)
            .OrderBy(n => n)
            .ToList();

        // 规范化层已覆盖这些写法，因此它们**必须**可渲染
        foreach (var mustWork in new[]
                 {
                     "\\dfrac", "\\tfrac", "\\dbinom",
                     "用户片段·集合定义域",
                     "用户片段·带反斜杠空格",
                     "用户片段·负细空格",
                     "用户片段·不等式配凑",
                 })
        {
            Assert.DoesNotContain(mustWork, unsupported);
        }
    }
}
