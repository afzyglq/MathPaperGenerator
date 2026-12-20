using System;
using MathPaperGenerator.GeometryEditor;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="FunctionEvaluator"/>（表达式词法/语法求值器）的回归测试。
///
/// <para>为什么优先补这一块：它是纯计算、历史上真出过问题（见修复说明第 20 条"LaTeX 求值正确性"），
/// 而且一旦算错，表现是"函数图象画歪了"——很难一眼看出是求值器的错。</para>
///
/// <para>不涉及 WPF 视觉元素，因此不需要 STA 线程。</para>
/// </summary>
public class FunctionEvaluatorTests
{
    [Theory]
    [InlineData("1+2*3", 7)]          // 乘法优先于加法
    [InlineData("(1+2)*3", 9)]        // 括号改变优先级
    [InlineData("2^3", 8)]            // 幂
    [InlineData("10-2-3", 5)]         // 同级左结合
    [InlineData("8/2/2", 2)]          // 同级左结合（除法）
    public void 运算符与优先级(string expr, double expected)
    {
        Assert.Equal(expected, FunctionEvaluator.Evaluate(expr, 0), 6);
    }

    [Theory]
    [InlineData("sin(0)", 0)]
    [InlineData("cos(0)", 1)]
    [InlineData("sqrt(9)", 3)]
    [InlineData("abs(-2)", 2)]
    [InlineData("ln(e)", 1)]
    [InlineData("floor(2.7)", 2)]
    [InlineData("ceil(2.1)", 3)]
    public void 内置函数(string expr, double expected)
    {
        Assert.Equal(expected, FunctionEvaluator.Evaluate(expr, 0), 6);
    }

    [Fact]
    public void 常量pi与e()
    {
        Assert.Equal(Math.PI, FunctionEvaluator.Evaluate("pi", 0), 6);
        Assert.Equal(Math.E, FunctionEvaluator.Evaluate("e", 0), 6);
    }

    [Fact]
    public void 单变量代入()
    {
        Assert.Equal(9, FunctionEvaluator.Evaluate("x^2", 3), 6);
        Assert.Equal(1, FunctionEvaluator.Evaluate("sin(pi/2)", 0), 6);
    }

    [Fact]
    public void 双变量代入()
    {
        Assert.Equal(3, FunctionEvaluator.Evaluate("x+y", 1, 2), 6);
    }

    [Fact]
    public void 隐式乘法()
    {
        // 脚本里用户与 AI 都习惯写 2x 而不是 2*x
        Assert.Equal(6, FunctionEvaluator.Evaluate("2x", 3), 6);
        Assert.Equal(2 * Math.PI, FunctionEvaluator.Evaluate("2pi", 0), 4);
    }

    [Fact]
    public void 一元负号()
    {
        Assert.Equal(-2, FunctionEvaluator.Evaluate("-x", 2), 6);
        Assert.Equal(-6, FunctionEvaluator.Evaluate("-(2*3)", 0), 6);
    }

    /// <summary>
    /// 深度护栏：求值器带 <c>MaxParseDepth = 64</c>，超深表达式必须被**拒绝**，
    /// 而不是把栈撑爆（进程崩溃会让用户丢掉整份试卷）。
    /// 这里允许"抛异常"或"算出正确结果"两种结果，但绝不允许崩溃。
    /// </summary>
    [Fact]
    public void 超深嵌套不导致栈溢出()
    {
        var deep = new string('(', 200) + "x" + new string(')', 200);

        Exception? failure = null;
        double value = double.NaN;
        try
        {
            value = FunctionEvaluator.Evaluate(deep, 1);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        Assert.True(
            failure != null || Math.Abs(value - 1) < 1e-9,
            $"超深表达式既没有被拒绝，也没有算出正确结果（得到 {value}）");
    }
}
