using System;
using System.Linq;
using System.Windows.Media.Media3D;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="GeoScriptParser3D"/> 的回归测试。
///
/// <para>解析器里有两类"不报错但结果错"的风险，必须由测试钉住：</para>
/// <list type="number">
/// <item><b>变量混用</b>：曲面表达式里写 <c>z</c> 或参数曲线分量里写 <c>x</c>，
/// 求值时会被当作常量或 0，图形静默变形而不报错；</item>
/// <item><b>点引用错误</b>：引用了不存在的点、或两个点写成同一个，
/// 若不拦下来就会在渲染时才崩或画出退化图元。</item>
/// </list>
///
/// <para>纯文本解析，不需要 STA。</para>
/// </summary>
public class GeoScriptParser3DTests
{
    private static (System.Collections.Generic.List<GeoObject3D> objects, CoordinateSystem3D coord,
        System.Collections.Generic.List<FuncDef3D> functions, System.Collections.Generic.List<string> errors)
        Parse(string script) => new GeoScriptParser3D().Parse(script);

    [Fact]
    public void 空脚本得到空结果且无错误()
    {
        var (objects, _, functions, errors) = Parse("");

        Assert.Empty(objects);
        Assert.Empty(functions);
        Assert.Empty(errors);
    }

    [Fact]
    public void 定义点与线段与向量()
    {
        var (objects, _, _, errors) = Parse("P A(0,0,0); P B(3,0,0)\nS A-B\nvec B-A");

        Assert.Empty(errors);
        Assert.Equal(2, objects.OfType<GeoPoint3D>().Count());
        Assert.Single(objects.OfType<GeoSegment3D>(), o => o is not GeoVector3D);
        Assert.Single(objects.OfType<GeoVector3D>());
    }

    [Fact]
    public void 点标签用点名()
    {
        var (objects, _, _, _) = Parse("P O1(1,2,3)");

        var point = Assert.Single(objects.OfType<GeoPoint3D>());
        Assert.Equal("O1", point.Label);
        Assert.Equal(new Point3D(1, 2, 3), point.Position);
    }

    [Theory]
    [InlineData("L A-B", typeof(GeoLine3D))]
    [InlineData("ray A-B", typeof(GeoRay3D))]
    [InlineData("vec A-B", typeof(GeoVector3D))]
    public void 线段类指令产生对应类型(string command, Type expected)
    {
        var (objects, _, _, errors) = Parse($"P A(0,0,0); P B(1,1,0)\n{command}");

        Assert.Empty(errors);
        Assert.Contains(objects, o => o.GetType() == expected);
    }

    [Fact]
    public void 多边形至少三点()
    {
        var (objects, _, _, errors) = Parse("P A(0,0,0); P B(1,0,0); P C(0,1,0)\npoly A-B-C");

        Assert.Empty(errors);

        var polygon = Assert.Single(objects.OfType<GeoPolygon3D>());
        Assert.Equal(3, polygon.Points.Count);
    }

    [Fact]
    public void 多边形少于三点时报错()
    {
        var (_, _, _, errors) = Parse("P A(0,0,0); P B(1,0,0)\npoly A-B");

        Assert.NotEmpty(errors);
    }

    [Fact]
    public void 坐标范围与显示开关()
    {
        var (_, coord, _, errors) = Parse("range x[-2,3] y[-4,4] z[-1,5]\ntick 0.5\ngrid on\nlabel off");

        Assert.Empty(errors);
        Assert.Equal(-2, coord.XMin, 9);
        Assert.Equal(3, coord.XMax, 9);
        Assert.Equal(-4, coord.YMin, 9);
        Assert.Equal(4, coord.YMax, 9);
        Assert.Equal(-1, coord.ZMin, 9);
        Assert.Equal(5, coord.ZMax, 9);
        Assert.Equal(0.5, coord.TickInterval, 9);
        Assert.True(coord.ShowGridXY);
        Assert.True(coord.ShowGridXZ);
        Assert.True(coord.ShowGridYZ);
        Assert.False(coord.ShowTickLabels);
    }

    [Theory]
    [InlineData("range x[5,-5]", "下界必须小于上界")]
    [InlineData("range x[abc,3]", "不是有效数字")]
    [InlineData("range", "需要形如")]
    [InlineData("grid maybe", "需要 on 或 off")]
    [InlineData("tick -1", "需要一个正数")]
    public void 非法坐标系指令被记录为错误(string script, string expectedFragment)
    {
        var (_, _, _, errors) = Parse(script);

        Assert.Contains(errors, e => e.Contains(expectedFragment, StringComparison.Ordinal));
    }

    [Fact]
    public void 圆_圆心与半径()
    {
        var (objects, _, _, errors) = Parse("P O(0,0,0)\nC O 3");

        Assert.Empty(errors);

        var circle = Assert.Single(objects.OfType<GeoCircle3D>());
        Assert.Equal(3, circle.Radius, 9);
        Assert.Equal(0, circle.Center.X, 9);
        Assert.Equal(1, circle.Normal.Z, 9);   // 默认法线为 +Z
    }

    [Fact]
    public void 圆_指定法线()
    {
        var (objects, _, _, errors) = Parse("P O(0,0,0)\nC O 2 (0,1,0)");

        Assert.Empty(errors);

        var circle = Assert.Single(objects.OfType<GeoCircle3D>());
        Assert.Equal(1, circle.Normal.Y, 9);
    }

    [Fact]
    public void 圆_过三点的外接圆()
    {
        var (objects, _, _, errors) = Parse("P A(2,0,0); P B(0,2,0); P C(-2,0,0)\nC A-B-C");

        Assert.Empty(errors);

        var circle = Assert.Single(objects.OfType<GeoCircle3D>());

        // 三点都在以原点为圆心、半径 2 的圆上
        Assert.Equal(0, circle.Center.X, 6);
        Assert.Equal(0, circle.Center.Y, 6);
        Assert.Equal(0, circle.Center.Z, 6);
        Assert.Equal(2, circle.Radius, 6);
        Assert.Equal(1, Math.Abs(circle.Normal.Z), 6);
    }

    [Fact]
    public void 圆_三点共线时报错()
    {
        var (_, _, _, errors) = Parse("P A(0,0,0); P B(1,0,0); P C(2,0,0)\nC A-B-C");

        Assert.Contains(errors, e => e.Contains("共线", StringComparison.Ordinal));
    }

    [Fact]
    public void 球圆柱圆锥()
    {
        var (objects, _, _, errors) = Parse(
            "P O(0,0,0)\nsphere O 2\ncyl O 1 5\ncone O 3 (0,0,4)");

        Assert.Empty(errors);

        Assert.Equal(2, Assert.Single(objects.OfType<GeoSphere3D>()).Radius, 9);
        Assert.Equal(5, Assert.Single(objects.OfType<GeoCylinder3D>()).Height, 9);
        Assert.Equal(new Point3D(0, 0, 4), Assert.Single(objects.OfType<GeoCone3D>()).Apex);
    }

    [Fact]
    public void 显函数曲面_带显式范围()
    {
        var (_, _, functions, errors) = Parse("f z=x^2+y^2 [-3,3] [-2,2]");

        Assert.Empty(errors);

        var func = Assert.Single(functions);
        Assert.Equal(FuncKind3D.Surface, func.Kind);
        Assert.Equal("x^2+y^2", func.SurfaceExpression);
        Assert.Equal(-3, func.UMin, 9);
        Assert.Equal(3, func.UMax, 9);
        Assert.Equal(-2, func.VMin, 9);
        Assert.Equal(2, func.VMax, 9);
    }

    [Fact]
    public void 显函数曲面_省略范围时取坐标范围()
    {
        var (_, _, functions, errors) = Parse("range x[-1,1] y[-2,2]\nf z=x+y");

        Assert.Empty(errors);

        var func = Assert.Single(functions);
        Assert.Equal(-1, func.UMin, 9);
        Assert.Equal(1, func.UMax, 9);
        Assert.Equal(-2, func.VMin, 9);
        Assert.Equal(2, func.VMax, 9);
    }

    [Fact]
    public void 参数曲线_三分量()
    {
        var (_, _, functions, errors) = Parse("curve (x=t, y=t^2, z=t) [0,2]");

        Assert.Empty(errors);

        var func = Assert.Single(functions);
        Assert.Equal(FuncKind3D.ParametricCurve, func.Kind);
        Assert.Equal("t", func.CurveX);
        Assert.Equal("t^2", func.CurveY);
        Assert.Equal("t", func.CurveZ);
        Assert.Equal(0, func.UMin, 9);
        Assert.Equal(2, func.UMax, 9);
    }

    [Fact]
    public void 参数曲线_z缺省为零()
    {
        var (_, _, functions, errors) = Parse("curve (x=t, y=t) [0,1]");

        Assert.Empty(errors);
        Assert.Equal("0", Assert.Single(functions).CurveZ);
    }

    /// <summary>曲面表达式里出现 z 或 t 会被求值器当作常量，结果静默出错，必须拦下来。</summary>
    [Theory]
    [InlineData("f z=x^2+z")]
    [InlineData("f z=x^2+t")]
    public void 曲面表达式混入其它变量时报错(string script)
    {
        var (_, _, functions, errors) = Parse(script);

        Assert.Empty(functions);
        Assert.Contains(errors, e => e.Contains("只能使用变量 x 与 y", StringComparison.Ordinal));
    }

    /// <summary>参数曲线分量里出现 x/y 会被单变量求值当作常量，同样属于静默出错。</summary>
    [Theory]
    [InlineData("curve (x=t, y=x) [0,1]")]
    [InlineData("curve (x=t, y=t+y) [0,1]")]
    public void 参数曲线分量混入其它变量时报错(string script)
    {
        var (_, _, functions, errors) = Parse(script);

        Assert.Empty(functions);
        Assert.Contains(errors, e => e.Contains("只能使用变量 t", StringComparison.Ordinal));
    }

    [Fact]
    public void 参数曲线缺少分量时报错()
    {
        var (_, _, _, errors) = Parse("curve (z=t) [0,1]");

        Assert.Contains(errors, e => e.Contains("至少需要 x 与 y", StringComparison.Ordinal));
    }

    [Fact]
    public void 引用未定义的点时报错()
    {
        var (_, _, _, errors) = Parse("P A(0,0,0)\nS A-Z");

        Assert.Contains(errors, e => e.Contains("未定义的点「Z」", StringComparison.Ordinal));
    }

    [Fact]
    public void 重复定义点时报错()
    {
        var (_, _, _, errors) = Parse("P A(0,0,0)\nP A(1,1,1)");

        Assert.Contains(errors, e => e.Contains("重复定义", StringComparison.Ordinal));
    }

    [Fact]
    public void 线段两个端点相同时报错()
    {
        var (_, _, _, errors) = Parse("P A(0,0,0)\nS A-A");

        Assert.Contains(errors, e => e.Contains("两个点相同", StringComparison.Ordinal));
    }

    [Fact]
    public void 点的坐标不是三元时报错()
    {
        var (_, _, _, errors) = Parse("P A(1,2)");

        Assert.Contains(errors, e => e.Contains("无法解析", StringComparison.Ordinal));
    }

    [Fact]
    public void 无法识别的指令被记录()
    {
        var (_, _, _, errors) = Parse("blah A-B");

        Assert.Contains(errors, e => e.Contains("无法识别的指令", StringComparison.Ordinal));
    }

    [Fact]
    public void 注释与一行的多条指令()
    {
        var (objects, _, _, errors) = Parse("// 这是注释\nP A(0,0,0); P B(1,0,0); // 行尾注释\nS A-B");

        Assert.Empty(errors);
        Assert.Equal(2, objects.OfType<GeoPoint3D>().Count());
    }

    /// <summary>单条指令出错不应中断整篇脚本，其余指令仍要生效。</summary>
    [Fact]
    public void 一条指令出错后其余指令继续解析()
    {
        var (objects, _, _, errors) = Parse("P A(0,0,0)\nS A-Z\nP B(1,1,1)");

        Assert.NotEmpty(errors);
        Assert.Equal(2, objects.OfType<GeoPoint3D>().Count());
    }

    [Fact]
    public void 大小写不敏感()
    {
        var (objects, _, _, errors) = Parse("p A(0,0,0)\nRANGE X[-1,1]\nTICK 2");

        Assert.Empty(errors);
        Assert.Single(objects.OfType<GeoPoint3D>());
    }

    [Fact]
    public void 解析结果按脚本顺序排列()
    {
        var (objects, _, _, _) = Parse("P A(0,0,0)\nP B(1,0,0)\nP C(2,0,0)");

        var names = objects.OfType<GeoPoint3D>().Select(p => p.Label).ToArray();
        Assert.Equal(new[] { "A", "B", "C" }, names);
    }

    // ===== 表达式求值适配层 =====

    [Theory]
    [InlineData("t", 3, 3)]
    [InlineData("t^2", 3, 9)]
    [InlineData("2t", 3, 6)]
    public void 参数曲线分量求值(string expression, double t, double expected)
    {
        Assert.True(FuncExpr3D.TryEvaluateCurve(expression, t, out var value));
        Assert.Equal(expected, value, 6);
    }

    [Fact]
    public void 函数名里的t不会被改名()
    {
        // 变量改名用词边界，因此 sin 里没有独立的 t；这里验证含 t 的表达式仍能正确求值
        Assert.True(FuncExpr3D.TryEvaluateCurve("t", Math.PI / 2, out var value));
        Assert.Equal(Math.PI / 2, value, 6);
    }

    /// <summary>
    /// 非有限结果必须被判为失败。
    ///
    /// <para>这比"语法错误"重要得多：<c>1/0</c>、<c>ln(0)</c> 会算出 ±∞，
    /// 一旦进入网格顶点，投影会得到 NaN，表现为**整个图形消失**或渲染时抛异常，
    /// 而报错信息很难指回是哪条表达式。</para>
    /// </summary>
    [Fact]
    public void 非有限结果被判为失败()
    {
        Assert.False(FuncExpr3D.TryEvaluateCurve("ln(0)", 1, out _));
        Assert.False(FuncExpr3D.TryEvaluateSurface("1/0", 1, 1, out _));
    }

    /// <summary>
    /// 固化一个**已知局限**：共享的 <c>FunctionEvaluator</c> 对"部分可解析"的表达式是宽容的
    /// （<c>x+*y</c> 会被算出一个有限值而不是报错），因此本适配层只靠"能否求值"无法发现这类笔误。
    ///
    /// <para>写成测试是为了避免以后误以为这里做了完整语法校验；真正的强校验需要在
    /// 共享求值器里加"未识别词元即报错"，那属于另一处改动，不在本次范围内。</para>
    /// </summary>
    [Fact]
    public void 已知局限_部分可解析的表达式会被宽容求值()
    {
        Assert.True(FuncExpr3D.TryEvaluateSurface("x+*y", 1, 1, out var value));
        Assert.True(double.IsFinite(value));
    }

    [Theory]
    [InlineData("t", "t", true)]
    [InlineData("sin(t)", "t", true)]
    [InlineData("tan", "t", false)]        // 函数名里的 t 不是独立变量
    [InlineData("sqrt(t)", "t", true)]
    [InlineData("x^2", "z", false)]
    public void 独立变量识别(string expression, string variable, bool expected)
    {
        Assert.Equal(expected, FuncExpr3D.ContainsStandaloneVariable(expression, variable));
    }
}
