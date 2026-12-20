using System;
using System.Linq;
using System.Threading;
using System.Windows.Media.Media3D;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="SurfaceBuilders"/> 的回归测试。
///
/// <para>这里的断言刻意选了**可以精确验证**的量，而不是"网格非空"这类弱断言：</para>
/// <list type="bullet">
/// <item>隐函数的顶点必须真的落在等值面上（<c>|F|</c> 足够小）——这是"等值面提取对了"的唯一证据；</item>
/// <item>线性函数（平面）的插值是**精确**的，因此可以要求 <c>|F| ≈ 0</c> 到 1e-9，
/// 一旦插值系数或四面体分解写错就必然失败；</item>
/// <item>单位球参数曲面的顶点必须**恰好**满足 <c>x²+y²+z² = 1</c>，可以直接断言到 1e-9。</item>
/// </list>
/// </summary>
public class SurfaceBuildersTests
{
    // ===== 显函数曲面 =====

    [Fact]
    public void 显函数曲面_网格规模与取值正确()
    {
        var result = SurfaceBuilders.BuildExplicitSurface("x^2+y^2", -2, 2, -2, 2, resolution: 8,
            zSpanForGuard: 4);

        var mesh = Assert.IsType<GeoMesh3D>(result.Mesh);

        // 每个单元独立生成 4 个顶点、6 个索引（不做顶点共享，实现简单且不会出现索引错接）
        Assert.Equal(8 * 8 * 4, mesh.Vertices.Count);
        Assert.Equal(8 * 8 * 6, mesh.Indices.Count);
        Assert.Equal(0, result.OmittedCells);

        // 角点 (2,2) 处 z = 2²+2² = 8 必须真的出现在网格里
        Assert.Contains(mesh.Vertices, v =>
            Math.Abs(v.X - 2) < 1e-9 && Math.Abs(v.Y - 2) < 1e-9 && Math.Abs(v.Z - 8) < 1e-9);
    }

    [Fact]
    public void 显函数曲面_索引都在顶点范围内()
    {
        var mesh = Assert.IsType<GeoMesh3D>(
            SurfaceBuilders.BuildExplicitSurface("sin(x)*cos(y)", -3, 3, -3, 3, 12, 6).Mesh);

        Assert.All(mesh.Indices, i => Assert.InRange(i, 0, mesh.Vertices.Count - 1));
        Assert.Equal(0, mesh.Indices.Count % 3);
    }

    /// <summary>
    /// 发散的区域必须被跳过并如实报告，而不是把无穷大塞进网格。
    ///
    /// <para>若把 ±∞ 或 NaN 顶点放进网格，投影会算出 NaN，表现为**整块曲面直接消失**；
    /// 而"跳过了几块"这个信息必须回传给用户，否则他只会看到图少了一块却不知道为什么。</para>
    /// </summary>
    [Fact]
    public void 显函数曲面_发散区域被跳过并报告()
    {
        var result = SurfaceBuilders.BuildExplicitSurface("1/x", -2, 2, -2, 2, 16, zSpanForGuard: 4);
        var mesh = Assert.IsType<GeoMesh3D>(result.Mesh);

        Assert.True(result.OmittedCells > 0, "1/x 在 x=0 附近发散，应当有单元被跳过");
        Assert.NotNull(result.Note);

        Assert.All(mesh.Vertices, v => Assert.True(double.IsFinite(v.Z)));
    }

    [Fact]
    public void 显函数曲面_范围无效时报错()
    {
        var result = SurfaceBuilders.BuildExplicitSurface("x+y", 2, -2, 0, 1, 8, 4);

        Assert.False(result.Succeeded);
        Assert.Contains("范围无效", result.Note!);
    }

    // ===== 参数曲线 =====

    [Fact]
    public void 参数曲线_点落在抛物线上()
    {
        var result = SurfaceBuilders.BuildParametricCurve("t", "t^2", "0", 0, 2, samples: 100);
        var curve = Assert.IsType<GeoCurve3D>(result.Curve);

        Assert.Equal(101, curve.Points.Count);

        // 每个采样点都必须严格满足 y = x²（表达式是精确的，因此可以断言到 1e-9）
        Assert.All(curve.Points, p => Assert.Equal(p.X * p.X, p.Y, 9));
    }

    [Fact]
    public void 参数曲线_t表达式支持隐式乘法()
    {
        // 2t 这种写法必须与 2*t 等价（求值器支持隐式乘法，改名逻辑不能把它破坏掉）
        var result = SurfaceBuilders.BuildParametricCurve("2t", "3t", "0", 0, 1, 4);

        var curve = Assert.IsType<GeoCurve3D>(result.Curve);
        Assert.Equal(2, curve.Points[^1].X, 6);
        Assert.Equal(3, curve.Points[^1].Y, 6);
    }

    // ===== 参数曲面 =====

    /// <summary>
    /// 单位球参数曲面的顶点必须**恰好**在球面上——这是参数曲面求值（u/v 改名）正确的强证据。
    /// </summary>
    [Fact]
    public void 参数曲面_球面顶点严格在球面上()
    {
        var result = SurfaceBuilders.BuildParametricSurface(
            "sin(u)*cos(v)", "sin(u)*sin(v)", "cos(u)",
            0, Math.PI, 0, 2 * Math.PI, resolution: 12);

        var mesh = Assert.IsType<GeoMesh3D>(result.Mesh);
        Assert.NotEmpty(mesh.Vertices);

        Assert.All(mesh.Vertices, v =>
        {
            var radiusSquared = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
            Assert.Equal(1.0, radiusSquared, 9);
        });

        Assert.Equal(0, mesh.Indices.Count % 3);
        Assert.All(mesh.Indices, i => Assert.InRange(i, 0, mesh.Vertices.Count - 1));
    }

    [Fact]
    public void 参数曲面_缺少分量时报错()
    {
        var result = SurfaceBuilders.BuildParametricSurface("u", "v", "", 0, 1, 0, 1, 8);

        Assert.False(result.Succeeded);
    }

    // ===== 隐函数曲面 =====

    /// <summary>
    /// 线性隐函数（平面）的插值是精确的，因此顶点上的 <c>|F|</c> 必须接近 0。
    /// 这一条能同时抓住"插值系数错了"和"四面体分解漏了边"两类缺陷。
    /// </summary>
    [Fact]
    public void 隐函数曲面_平面_顶点精确落在等值面上()
    {
        // F = z，等值面就是 z = 0 平面
        var result = SurfaceBuilders.BuildImplicitSurface("z", -1, 1, -1, 1, -1, 1, resolution: 10);

        var mesh = Assert.IsType<GeoMesh3D>(result.Mesh);
        Assert.NotEmpty(mesh.Vertices);

        Assert.All(mesh.Vertices, v => Assert.Equal(0.0, v.Z, 9));
    }

    /// <summary>
    /// 单位球面：顶点应聚在 r = 1 上。
    /// 用"半径均值"而不只是逐点 |F| 上界——均值对"整体偏离"很敏感，又不像逐点上界那样依赖网格步长。
    /// </summary>
    [Fact]
    public void 隐函数曲面_球面顶点聚在单位球上()
    {
        var result = SurfaceBuilders.BuildImplicitSurface(
            "x^2+y^2+z^2-1", -2, 2, -2, 2, -2, 2, resolution: 16);

        var mesh = Assert.IsType<GeoMesh3D>(result.Mesh);
        Assert.NotEmpty(mesh.Vertices);

        var radii = mesh.Vertices
            .Select(v => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z))
            .ToList();

        // 逼近的固有偏差：顶点落在球面的**弦**上，因此半径系统性地略小于 1
        // （步长 4/16 = 0.25 时约偏 1%）。这是多面体逼近的精度问题，不是缺陷。
        Assert.InRange(radii.Average(), 0.97, 1.0);

        // 更强的性质：对 F = r²-1 这样的凸函数，线性插值的零点必然落在 F ≤ 0 一侧，
        // 因此顶点**不可能越出球面**。若等值面方向判断反了，这条会立刻失败。
        Assert.All(radii, r => Assert.True(r <= 1.0 + 1e-9,
            "凸函数线性插值的零点不应越出球面"));

        // 逐点的等值面误差：受网格步长限制，给一个与步长同量级的宽松上界
        Assert.All(mesh.Vertices, v =>
            Assert.True(Math.Abs(v.X * v.X + v.Y * v.Y + v.Z * v.Z - 1) < 0.3,
                "顶点偏离等值面过多，等值面提取或插值有误"));
    }

    [Fact]
    public void 隐函数曲面_圆柱面()
    {
        // 不含 z 的隐函数是柱面：等值面沿 z 方向拉伸
        var result = SurfaceBuilders.BuildImplicitSurface(
            "x^2+y^2-1", -2, 2, -2, 2, -1, 1, resolution: 16);

        var mesh = Assert.IsType<GeoMesh3D>(result.Mesh);
        Assert.NotEmpty(mesh.Vertices);

        Assert.All(mesh.Vertices, v =>
            Assert.Equal(1.0, v.X * v.X + v.Y * v.Y, 1));
    }

    [Fact]
    public void 隐函数曲面_无解时给出可操作的提示()
    {
        // x²+y²+z²+1 = 0 在实数范围内无解
        var result = SurfaceBuilders.BuildImplicitSurface(
            "x^2+y^2+z^2+1", -2, 2, -2, 2, -2, 2, 8);

        Assert.False(result.Succeeded);
        Assert.Contains("没有找到", result.Note!);
    }

    [Fact]
    public void 隐函数曲面_取消后立即返回()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var result = SurfaceBuilders.BuildImplicitSurface(
            "x^2+y^2+z^2-1", -2, 2, -2, 2, -2, 2, 32, source.Token);

        Assert.False(result.Succeeded);
        Assert.Equal("已取消", result.Note);
    }

    [Fact]
    public void 隐函数曲面_报告进度且终值为一()
    {
        var reports = new System.Collections.Generic.List<double>();
        var progress = new Progress<double>(reports.Add);

        // Progress<T> 在同步测试里是异步回投的，因此这里用一个直接记录的实现
        var recorder = new RecordingProgress();
        SurfaceBuilders.BuildImplicitSurface("x^2+y^2+z^2-1", -2, 2, -2, 2, -2, 2, 8,
            CancellationToken.None, recorder);

        Assert.NotEmpty(recorder.Values);
        Assert.Equal(1.0, recorder.Values[^1], 6);
    }

    private sealed class RecordingProgress : IProgress<double>
    {
        public System.Collections.Generic.List<double> Values { get; } = new();

        public void Report(double value) => Values.Add(value);
    }

    // ===== 护栏 =====

    [Theory]
    [InlineData(1, SurfaceBuilders.MinResolution)]
    [InlineData(-5, SurfaceBuilders.MinResolution)]
    [InlineData(32, 32)]
    [InlineData(500, SurfaceBuilders.MaxResolution)]
    public void 分辨率被夹在允许区间(int input, int expected)
    {
        Assert.Equal(expected, SurfaceBuilders.ClampResolution(input));
    }

    [Fact]
    public void 采样段数被夹在允许区间()
    {
        Assert.Equal(16, SurfaceBuilders.ClampSamples(0));
        Assert.Equal(SurfaceBuilders.MaxCurveSamples, SurfaceBuilders.ClampSamples(int.MaxValue));
    }

    // ===== 函数定义桥接 =====

    [Fact]
    public void 按函数定义构建显函数曲面()
    {
        var def = new FuncDef3D
        {
            Kind = FuncKind3D.Surface,
            SurfaceExpression = "x+y",
            UMin = 0,
            UMax = 2,
            VMin = 0,
            VMax = 2,
            Resolution = 8,
        };

        var result = SurfaceBuilders.Build(def);
        Assert.True(result.Succeeded);

        var mesh = Assert.IsType<GeoMesh3D>(result.Mesh);
        Assert.All(mesh.Vertices, v => Assert.Equal(v.X + v.Y, v.Z, 9));
    }

    [Fact]
    public void 按函数定义构建隐函数曲面()
    {
        var def = new FuncDef3D
        {
            Kind = FuncKind3D.ImplicitSurface,
            // 解析器已把等号化成左式减右式
            SurfaceExpression = "(x^2+y^2+z^2)-(1)",
            UMin = -2,
            UMax = 2,
            VMin = -2,
            VMax = 2,
            ZMin = -2,
            ZMax = 2,
            Resolution = 10,
        };

        var result = SurfaceBuilders.Build(def);
        Assert.True(result.Succeeded);
        Assert.NotEmpty(result.Mesh!.Vertices);
    }

    // ===== 参数曲面/隐函数的表达式适配 =====

    [Theory]
    [InlineData("u*v", 2, 3, 6)]
    [InlineData("u+v", 2, 3, 5)]
    [InlineData("cos(u)", 0, 5, 1)]
    public void 参数曲面分量求值(string expression, double u, double v, double expected)
    {
        Assert.True(FuncExpr3D.TryEvaluateSurfaceComponent(expression, u, v, out var value));
        Assert.Equal(expected, value, 6);
    }

    [Theory]
    [InlineData("u*v", true)]
    [InlineData("sin(u)+cos(v)", true)]
    [InlineData("u*x", false)]      // 混入 x 会被求值当作 0
    [InlineData("u*t", false)]
    public void 参数曲面分量只认u与v(string expression, bool expected)
    {
        Assert.Equal(expected, FuncExpr3D.UsesOnlyUv(expression));
    }

    /// <summary>三变量求值是隐函数曲面的基础，且不能影响既有的双变量行为。</summary>
    [Fact]
    public void 三变量求值可用且双变量行为不变()
    {
        // 三变量：x+y+z
        Assert.Equal(6.0, MathPaperGenerator.GeometryEditor.FunctionEvaluator
            .Evaluate("x+y+z", 1, 2, 3), 9);

        // 双变量调用时 z 恒为 0，因此结果与只含 x/y 的表达式一致
        Assert.Equal(3.0, MathPaperGenerator.GeometryEditor.FunctionEvaluator
            .Evaluate("x+y", 1, 2), 9);

        Assert.Equal(3.0, MathPaperGenerator.GeometryEditor.FunctionEvaluator
            .Evaluate("x+y+z", 1, 2), 9);
    }
}
