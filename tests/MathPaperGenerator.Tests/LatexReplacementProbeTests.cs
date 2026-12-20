using System.Collections.Generic;
using MathPaperGenerator.Services;
using Xunit;
using Xunit.Abstractions;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 候选替身探针：为每一条"不支持"的写法找出一个**确实可用**的等价写法。
///
/// <para>规范化层最容易犯的错误，是把不支持的写法替换成**另一个也不支持**的写法 ——
/// 结果是错误信息从"不认识 \quad"变成"不认识 \hspace"，用户完全得不到改善。
/// 因此每一条映射都必须先在这里实测通过，才允许写进规范化表。</para>
/// </summary>
public class LatexReplacementProbeTests
{
    private readonly ITestOutputHelper _output;

    public LatexReplacementProbeTests(ITestOutputHelper output) => _output = output;

    private static IEnumerable<(string Name, string Snippet)> Candidates()
    {
        // 空格：\quad / \qquad 的替身
        yield return ("字面空格", @"a b");
        yield return ("\\; 厚空格", @"a\;b");
        yield return ("\\; 双写", @"a\;\;b");

        // 转义下划线
        yield return ("\\text{_}", @"\text{_}");
        yield return ("\\text{a_1}", @"\text{a_1}");

        // 向量箭头
        yield return ("\\vec{AB}", @"\vec{AB}");
        yield return ("\\overline{AB}", @"\overline{AB}");

        // 括号尺寸前缀的替身（直接去掉前缀）
        yield return ("去掉 \\big 前缀", @"(a)");

        // 矩阵环境：WpfMath 支持哪些？
        yield return ("pmatrix", @"\begin{pmatrix} a & b \\ c & d \end{pmatrix}");
        yield return ("bmatrix", @"\begin{bmatrix} a & b \\ c & d \end{bmatrix}");
        yield return ("Bmatrix", @"\begin{Bmatrix} a & b \\ c & d \end{Bmatrix}");
        yield return ("vmatrix", @"\begin{vmatrix} a & b \\ c & d \end{vmatrix}");
        yield return ("array", @"\begin{array}{cc} a & b \\ c & d \end{array}");
        yield return ("array(无列说明)", @"\begin{array} a & b \\ c & d \end{array}");
        yield return ("aligned", @"\begin{aligned} a &= b \\ c &= d \end{aligned}");
        yield return ("align", @"\begin{align} a &= b \end{align}");
        yield return ("equation", @"\begin{equation} a=b \end{equation}");

        // 降级标记与转义标点：\text{} 里能否放标点
        yield return ("\\text{[?]}", @"a\text{[?]}b");
        yield return ("\\text{?}", @"a\text{?}b");
        yield return ("\\text{$}", @"\text{$}");
        yield return ("\\text{\\#}", @"\text{\#}");
        yield return ("\\text{&}", @"\text{&}");
        yield return ("\\text{\\&}", @"\text{\&}");
        yield return ("\\text{No.}", @"\text{No.}");

        // 落单的反斜杠：各种"整条公式失败"的形态
        yield return ("结尾单个 \\", @"a=1\");
        yield return ("整条只有一个 \\", @"\");
        yield return ("\\ 后跟未知字母命令", @"a\b");
        yield return ("\\ 后跟数字", @"a\1");
        yield return ("\\ 后跟右括号", @"\left(a\)");
        yield return ("\\$ 转义美元", @"\$");
        yield return ("\\# 转义井号", @"\#");
        yield return ("\\& 转义和号", @"\&");
        yield return ("\\ 后跟 ] ", @"a\]");
        yield return ("公式尾部的 \\ （会被 Trim 吃掉空格）", @"a=1\ ");

        // \notin 的替身（由"提示词推荐命令都能渲染"的交叉检查抓出：\notin 不被支持）
        yield return ("\\not\\in", @"a \not\in A");
        yield return ("\\not \\in（带空格）", @"a \not \in A");
        yield return ("\\not", @"a \not b");
        yield return ("\\overline{\\in}", @"a \overline{\in} A");
        yield return ("\\in 加斜杠文本", @"a \in A 的反面");

        // 其它可能用上的
        yield return ("\\mathrm{tg}", @"\mathrm{tg}\,x");
        yield return ("\\text{当且仅当}", @"\text{当且仅当}");
        yield return ("\\substack", @"\sum_{\substack{i=1}} i");
        yield return ("\\begin{matrix} 空", @"\begin{matrix} a \end{matrix}");
    }

    /// <summary>打印候选替身的支持情况（始终通过，仅用于诊断）。</summary>
    [Fact]
    public void 探针_打印候选替身的支持情况()
    {
        foreach (var (name, snippet) in Candidates())
        {
            var ok = LatexRenderService.TryParse(snippet, out var normalized, out var error);

            _output.WriteLine(ok
                ? $"[OK]   {name,-22} {snippet}"
                : $"[FAIL] {name,-22} {snippet}\n       原因：{error}");

            if (!ok && normalized != snippet)
                _output.WriteLine($"       规范化后：{normalized}");
        }
    }
}
