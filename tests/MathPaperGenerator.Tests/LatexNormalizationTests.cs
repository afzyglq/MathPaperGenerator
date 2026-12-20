using System.Collections.Generic;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// LaTeX 规范化层的验收测试。
///
/// <para><b>数据来源</b>：<see cref="UserReportedFormulas"/> 里的每一条都是
/// AI 实际生成、用户实际遇到"渲染不出来"的原文（摘自一份高联一试练习卷）。
/// 用真实失败输入做验收，比自造用例更能说明问题是否真的解决。</para>
///
/// <para>这批公式失败的唯一原因是 <c>\ </c>（反斜杠+空格）—— 它出现在几乎每个
/// 带 <c>\Rightarrow</c> 的长等式里，而 WpfMath 不认这个命令。
/// 整条公式解析失败后会回退成源码显示，用户看到的就是"公式没渲染出来"。</para>
/// </summary>
public class LatexNormalizationTests
{
    /// <summary>用户脚本中实际无法渲染的公式（原文照抄，含 \ 与 \! 等写法）。</summary>
    public static IEnumerable<object[]> UserReportedFormulas()
    {
        yield return new object[] { @"1+q+q^2=7\ \Rightarrow\ q^2+q-6=0\ \Rightarrow\ (q-2)(q+3)=0," };
        yield return new object[] { @"y=(x-1)+\frac{4}{x-1}+1\ \ge\ 2\sqrt{(x-1)\cdot\frac{4}{x-1}}+1=4+1=5." };
        yield return new object[] { @"\frac{|0-0+b|}{\sqrt{1^2+(-1)^2}}=\frac{|b|}{\sqrt{2}}=2\ \Rightarrow\ |b|=2\sqrt{2}," };
        yield return new object[] { @"3f(x)=\frac{6}{x}-3x\ \Rightarrow\ f(x)=\frac{2}{x}-x." };
        yield return new object[] { @"\frac{1}{a_n}=1+(n-1)\times 2=2n-1\ \Rightarrow\ a_n=\frac{1}{2n-1}." };
        yield return new object[] { @"\cos\alpha=\sqrt{1-\left(\tfrac{3}{5}\right)^2}=\frac{4}{5}." };
        yield return new object[] { @"f(x)+2f\!\left(\frac{1}{x}\right)=3x," };
        yield return new object[] { @"f\!\left(\tfrac{1}{x}\right)+2f(x)=\frac{3}{x}." };
        yield return new object[] { @"a_{n+1}=\dfrac{a_n}{2a_n+1}" };
        yield return new object[] { @"a_n=\dfrac{1}{2n-1}" };
        yield return new object[] { @"\tan\angle C_1AC=\frac{\sqrt{2}}{2}" };
        yield return new object[] { @"\tan\angle C_1AC=\frac{CC_1}{AC}=\frac{2}{2\sqrt{2}}=\frac{\sqrt{2}}{2}" };
        yield return new object[] { @"[2,5)\cup(5,+\infty)" };
        yield return new object[] { @"\alpha\in\left(0,\frac{\pi}{2}\right)" };
        yield return new object[] { @"\sin 2\alpha=2\sin\alpha\cos\alpha=2\times\frac{3}{5}\times\frac{4}{5}=\frac{24}{25}" };
        yield return new object[] { @"f(x)=\frac{\sqrt{x-2}}{x-5}" };
        yield return new object[] { @"S_{10}=\frac{10(a_1+a_{10})}{2}=\frac{10(2+29)}{2}=155" };
        yield return new object[] { @"\{a_n\}" };
    }

    /// <summary>
    /// <b>核心验收</b>：用户脚本里的公式现在必须全部能渲染。
    ///
    /// <para>这条用例在扩展规范化层之前会失败 —— 失败清单就是"哪些公式渲染不出来"的答案。</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(UserReportedFormulas))]
    public void 用户报告过的公式都能渲染(string latex)
    {
        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"公式仍然无法渲染：{latex}\n规范化后：{normalized}\n原因：{error}");
    }

    /// <summary>
    /// 用户报告的公式必须是**原生渲染**成功，而不是靠降级蒙混过去。
    ///
    /// <para>这条测试的作用是防止降级机制掩盖真实缺口：降级会把不支持的写法换成 <c>[?]</c>，
    /// 使"能渲染"这个断言变得容易满足。若不加这条，规范化层失效了测试也照样绿 ——
    /// 而用户拿到的是一张带 <c>[?]</c> 的残图。</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(UserReportedFormulas))]
    public void 用户报告的公式不需要任何降级(string latex)
    {
        Assert.True(
            LatexRenderService.TryParse(latex, out var normalized, out var error, out var repairs),
            $"原因：{error}");

        Assert.True(repairs.Count == 0,
            $"公式本应原生渲染，却发生了降级：{string.Join("、", repairs)}\n规范化后：{normalized}");
    }

    /// <summary>
    /// 落单的反斜杠必须被清掉 —— 这是「单个 <c>\</c> 让整条公式渲染成源码」的根因。
    ///
    /// <para>它最常见的产生方式不是手写，而是**公式结尾的空格被 Trim 吃掉**：
    /// <c>$a=1\ $</c> 在剥掉定界符与首尾空白后变成 <c>a=1\</c>，
    /// 于是报 Unfinished escape sequence，整条公式回退成源码。
    /// 反斜杠不承载数学内容，去掉不会算错。</para>
    /// </summary>
    [Theory]
    [InlineData(@"a=1\", "a=1")]
    [InlineData(@"\", "")]
    [InlineData(@"a=1\ ", "a=1")]
    [InlineData(@"$a=1\ $", "a=1")]
    [InlineData(@"a\1", "a1")]
    [InlineData(@"a\]", "a]")]
    public void 落单的反斜杠被清除(string latex, string expected)
    {
        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"原因：{error}");

        Assert.Equal(expected, normalized);
    }

    /// <summary>
    /// 标准 LaTeX 的转义标点 <c>\$ \# \&</c> 均不被 WpfMath 支持，
    /// 必须走文本模式，而不是只把反斜杠去掉（那样会留下裸字符，照样失败）。
    /// </summary>
    [Theory]
    [InlineData(@"\$", @"\text{$}")]
    [InlineData(@"\#", @"\text{#}")]
    [InlineData(@"\&", @"\text{&}")]
    public void 转义标点走文本模式(string latex, string expected)
    {
        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"原因：{error}");

        Assert.Equal(expected, normalized);
    }

    /// <summary>
    /// 一个无法识别的写法**不能毁掉整条公式**：替换成可见标记 <c>[?]</c>，其余部分照常排版，
    /// 并通过 <c>repairs</c> 明确报出降级了什么。
    /// </summary>
    [Theory]
    [InlineData(@"x=\alpha+\unknowncmd", @"\unknowncmd")]
    [InlineData(@"a\b c", @"\b")]
    [InlineData(@"\begin{matrix} a & b \end{matrix}", "matrix 环境")]
    [InlineData(@"\begin{cases} x & a \end{cases}", "cases 环境")]
    public void 不支持的写法被可见降级(string latex, string expectedRepair)
    {
        var ok = LatexRenderService.TryParse(latex, out var normalized, out var error, out var repairs);

        Assert.True(ok, $"降级后应能渲染，原因：{error}");
        Assert.Contains(expectedRepair, repairs);

        // 降级必须看得见：缺失处用标记占位，而不是悄悄删掉（静默删除会改变数学含义）
        Assert.Contains(@"[?]", normalized);
    }

    /// <summary>
    /// 正常公式不应产生任何降级 —— 降级是异常路径，不能变成默认路径。
    /// </summary>
    [Theory]
    [InlineData(@"x=\frac{1}{2}")]
    [InlineData(@"\sin^2\alpha+\cos^2\alpha=1")]
    [InlineData(@"\int_0^1 x^2\,dx=\frac{1}{3}")]
    public void 正常公式不产生降级(string latex)
    {
        Assert.True(
            LatexRenderService.TryParse(latex, out _, out var error, out var repairs),
            $"原因：{error}");

        Assert.Empty(repairs);
    }

    /// <summary>
    /// 降级重试必须有上限，不能因为病态输入变成死循环。
    ///
    /// <para>注意输入必须用**互不相同的纯字母命令名**：LaTeX 的命令名只由字母组成，
    /// <c>\badcmd0</c> 会被解析成命令 <c>\badcmd</c> 加上一个字面 <c>0</c>，
    /// 于是 40 个"不同"的名字其实归并成同一次降级 —— 那样测不出上限。</para>
    /// </summary>
    [Fact]
    public void 降级重试有上限()
    {
        const int distinctCommands = 26;
        var latex = string.Join("+", EnumEnumerable());

        var ok = LatexRenderService.TryParse(latex, out _, out var error, out var repairs);

        // 超过上限后应放弃并如实报错，而不是无限重试
        Assert.False(ok);
        Assert.NotNull(error);

        Assert.True(repairs.Count < distinctCommands,
            $"应当在上限处放弃，而不是修完所有 {distinctCommands} 处（实际修了 {repairs.Count} 处）");

        static IEnumerable<string> EnumEnumerable() =>
            Enumerable.Range(0, distinctCommands).Select(i => @"\bad" + (char)('a' + i));
    }

    /// <summary>每一条映射都必须真的生效：规范化后的文本里不该再留有不支持的命令。</summary>
    [Theory]
    [InlineData(@"a\ b", @"\ ")]
    [InlineData(@"a\quad b", @"\quad")]
    [InlineData(@"a\qquad b", @"\qquad")]
    [InlineData(@"\big(a\big)", @"\big")]
    [InlineData(@"\Big(a\Big)", @"\Big")]
    [InlineData(@"\cfrac{a}{b}", @"\cfrac")]
    [InlineData(@"a\Longrightarrow b", @"\Longrightarrow")]
    [InlineData(@"\overrightarrow{AB}", @"\overrightarrow")]
    [InlineData(@"\operatorname{tg} x", @"\operatorname")]
    [InlineData(@"\mathbf{v}", @"\mathbf")]
    [InlineData(@"\displaystyle\frac{a}{b}", @"\displaystyle")]
    [InlineData(@"\vdots", @"\vdots")]
    [InlineData(@"a\_1", @"\_")]
    public void 不支持的命令被规范化掉(string latex, string bannedCommand)
    {
        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"规范化后仍无法渲染：{latex}\n规范化后：{normalized}\n原因：{error}");

        Assert.DoesNotContain(bannedCommand, normalized);
    }

    /// <summary>
    /// <c>\ </c> 的替换不能破坏行分隔符 <c>\\</c>：
    /// <c>\\</c> 后面常常紧跟一个空格（<c>a \\ b</c> 这种写法），
    /// 若不加负向后行断言，<c>\\</c> 会被拆成 <c>\ b</c>，矩阵与 align 直接废掉。
    /// </summary>
    [Fact]
    public void 行分隔符不被破坏()
    {
        // align 环境是实测确认可用的（matrix/array/cases 都不支持）
        const string latex = @"\begin{align} a &= b \\ c &= d \end{align}";

        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"align 环境应可渲染，原因：{error}");

        // 行分隔符必须还在
        Assert.Contains(@"\\", normalized);
    }

    /// <summary>
    /// <b>Unicode 数学符号替换表必须整表可用。</b>
    ///
    /// <para>这张表把 <c>∉</c> 之类的符号折算成 LaTeX 命令。它的隐患是：
    /// 只要某个条目映射到了**渲染器不认识**的命令，用户输入该符号就会渲染失败 ——
    /// 而这一条在表里看起来和正确的条目毫无区别。</para>
    ///
    /// <para>这不是假想问题：实测发现 <c>∉ → \notin</c> 就是坏的（<c>\notin</c> 不被支持），
    /// 也就是说输入 <c>∉</c> 会渲染失败。因此这里逐个符号验证整张表。</para>
    /// </summary>
    [Theory]
    [InlineData("°", @"90°")]
    [InlineData("×", @"2×3")]
    [InlineData("÷", @"6÷2")]
    [InlineData("±", @"a±b")]
    [InlineData("∓", @"a∓b")]
    [InlineData("·", @"a·b")]
    [InlineData("≤", @"a≤b")]
    [InlineData("≥", @"a≥b")]
    [InlineData("≠", @"a≠b")]
    [InlineData("≈", @"a≈b")]
    [InlineData("≡", @"a≡b")]
    [InlineData("∝", @"a∝b")]
    [InlineData("∈", @"a∈A")]
    [InlineData("∉", @"a∉A")]
    [InlineData("⊆", @"A⊆B")]
    [InlineData("⊂", @"A⊂B")]
    [InlineData("⊇", @"A⊇B")]
    [InlineData("⊃", @"A⊃B")]
    [InlineData("∪", @"A∪B")]
    [InlineData("∩", @"A∩B")]
    [InlineData("∅", @"∅")]
    [InlineData("→", @"a→b")]
    [InlineData("←", @"a←b")]
    [InlineData("⇒", @"a⇒b")]
    [InlineData("⇐", @"a⇐b")]
    [InlineData("↔", @"a↔b")]
    [InlineData("Δ", @"ΔABC")]
    [InlineData("Σ", @"Σ")]
    [InlineData("Π", @"Π")]
    [InlineData("Ω", @"Ω")]
    [InlineData("Γ", @"Γ")]
    [InlineData("Θ", @"Θ")]
    [InlineData("Λ", @"Λ")]
    [InlineData("Φ", @"Φ")]
    [InlineData("∞", @"∞")]
    [InlineData("∂", @"∂")]
    [InlineData("∇", @"∇")]
    [InlineData("√", @"√2")]
    [InlineData("…", @"a…b")]
    [InlineData("⋯", @"a⋯b")]
    [InlineData("⋮", @"⋮")]
    [InlineData("⋱", @"⋱")]
    [InlineData("α", @"α")]
    [InlineData("β", @"β")]
    [InlineData("γ", @"γ")]
    [InlineData("δ", @"δ")]
    [InlineData("ε", @"ε")]
    [InlineData("θ", @"θ")]
    [InlineData("λ", @"λ")]
    [InlineData("μ", @"μ")]
    [InlineData("π", @"π")]
    [InlineData("ρ", @"ρ")]
    [InlineData("σ", @"σ")]
    [InlineData("τ", @"τ")]
    [InlineData("φ", @"φ")]
    [InlineData("ω", @"ω")]
    [InlineData("η", @"η")]
    [InlineData("ζ", @"ζ")]
    [InlineData("ν", @"ν")]
    [InlineData("ξ", @"ξ")]
    [InlineData("ψ", @"ψ")]
    [InlineData("κ", @"κ")]
    [InlineData("ι", @"ι")]
    [InlineData("χ", @"χ")]
    public void Unicode数学符号都能渲染(string symbol, string latex)
    {
        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"输入「{symbol}」后无法渲染：{latex}\n规范化后：{normalized}\n原因：{error}");
    }

    /// <summary>定界符应被剥离，且剥离后仍能解析。</summary>
    [Theory]
    [InlineData(@"$x^2$", "x^2")]
    [InlineData(@"$$x^2$$", "x^2")]
    [InlineData(@" $x^2$ ", "x^2")]
    public void 定界符被剥离(string latex, string expected)
    {
        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"原因：{error}");

        Assert.Equal(expected, normalized);
    }

    /// <summary>
    /// 规范化必须是**幂等**的：同一条公式解析两次结果必须相同。
    ///
    /// <para>实时预览会对同一段文本反复解析，若规范化不幂等，
    /// 第二次的输入已经被改写过，结果会与第一次不同（表现为"输入时公式跳变"）。</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(UserReportedFormulas))]
    public void 规范化是幂等的(string latex)
    {
        Assert.True(LatexRenderService.TryParse(latex, out var once, out _));
        Assert.True(LatexRenderService.TryParse(once, out var twice, out _));

        Assert.Equal(once, twice);
    }

    /// <summary>
    /// 规范化后的结果**不能**再引入新的不支持命令 ——
    /// 这正是"替身必须实测"要防的错：替换成另一个也不认识的写法，
    /// 用户只会看到错误信息换了个名字。
    /// </summary>
    [Fact]
    public void 规范化后的文本本身可再次解析()
    {
        // 含多种被替换命令的复合公式
        const string latex = @"\displaystyle y=\quad\frac{\big(a\big)}{2}\ \Rightarrow\ \vdots";

        Assert.True(LatexRenderService.TryParse(latex, out var normalized, out var error),
            $"原因：{error}");

        // 规范化后的文本必须同样可解析（说明替身本身是合法的）
        Assert.True(LatexRenderService.TryParse(normalized, out _, out var secondError),
            $"规范化产生的文本无法解析：{normalized}\n原因：{secondError}");
    }
}
