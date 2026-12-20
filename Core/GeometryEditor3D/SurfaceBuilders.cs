using System;
using System.Collections.Generic;
using System.Threading;
using MathPaperGenerator.GeometryEditor;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>曲面/曲线的构建结果。</summary>
/// <remarks>
/// 刻意不只返回网格：网格"少了一块"是这类构建最常见的失败形态
/// （表达式在部分区域发散、达到面数上限被截断），
/// 若不把原因一并带出来，用户看到的就只是"图没画全"而无从判断为什么。
/// </remarks>
public sealed class SurfaceBuildResult
{
    public GeoMesh3D? Mesh { get; init; }

    public GeoCurve3D? Curve { get; init; }

    /// <summary>因取值非有限（如 tan 在 π/2 附近发散）而被跳过的网格单元数。</summary>
    public int OmittedCells { get; init; }

    /// <summary>是否因触达面数上限而提前停止（结果不完整）。</summary>
    public bool Truncated { get; init; }

    /// <summary>给用户看的一句话说明（无异常情况时为 null）。</summary>
    public string? Note { get; init; }

    public bool Succeeded => Mesh != null || Curve != null;

    public static SurfaceBuildResult Failed(string note) => new() { Note = note };
}

/// <summary>
/// 曲面与曲线的构建器：显函数曲面 <c>z=f(x,y)</c>、参数曲线、参数曲面、隐函数曲面 <c>F(x,y,z)=0</c>。
///
/// <para><b>性能护栏（本类的核心职责之一）</b>：网格规模随分辨率成立方增长。
/// 分辨率 32 时约 3.3 万个采样点，64 时约 26 万个——求值器每次调用都要重新分词，
/// 因此分辨率必须封顶（默认 32、上限 64），并且**构建要能被取消**，
/// 否则一次误输入就会让界面僵住几十秒。</para>
///
/// <para><b>隐函数曲面用的是 Marching Tetrahedra 而不是经典 Marching Cubes</b>：
/// 两者输出同类三角网格，但经典 MC 需要一张 256 项的查表（手工书写极易出错且难以复核），
/// 而四面体法只需按每个四面体内部顶点的符号个数分 3 种情形处理，逻辑短到可以逐行检查。
/// 代价是三角面数大约翻倍，因此<b>面数上限</b>在这里比在 MC 下更关键。</para>
/// </summary>
public static class SurfaceBuilders
{
    /// <summary>分辨率下限：再低就只剩几个大三角，看不出曲面形状。</summary>
    public const int MinResolution = 8;

    /// <summary>默认分辨率。</summary>
    public const int DefaultResolution = 32;

    /// <summary>分辨率上限。再高会明显卡顿（求值器每次调用都要分词）。</summary>
    public const int MaxResolution = 64;

    /// <summary>参数曲线采样段数上限。</summary>
    public const int MaxCurveSamples = 4000;

    /// <summary>三角面数上限。超出即停止构建并标记"结果不完整"。</summary>
    public const int MaxTriangles = 200_000;

    /// <summary>曲面的最大 |z| 倍数（相对坐标范围的 Z 跨度）。超过即认为该处发散并跳过。</summary>
    private const double DivergenceGuardFactor = 20;

    /// <summary>把分辨率夹到可用区间。</summary>
    public static int ClampResolution(int value) => Math.Clamp(value, MinResolution, MaxResolution);

    /// <summary>把采样段数夹到可用区间。</summary>
    public static int ClampSamples(int value) => Math.Clamp(value, 16, MaxCurveSamples);

    /// <summary>
    /// 按函数定义构建几何对象（脚本解析结果 → 可放进场景的对象）。
    ///
    /// <para>是这里而不是解析器负责"求值"：解析只回答"表达式合法吗、范围是什么"，
    /// 而采样几千个点既慢又需要进度与取消，属于构建阶段的事。</para>
    /// </summary>
    public static SurfaceBuildResult Build(FuncDef3D def, CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        if (def == null) return SurfaceBuildResult.Failed("函数定义为空");

        switch (def.Kind)
        {
            case FuncKind3D.Surface:
            {
                if (string.IsNullOrWhiteSpace(def.SurfaceExpression))
                    return SurfaceBuildResult.Failed("曲面缺少表达式");

                // 发散护栏的尺度取自定义域大小：z = x^2 在 x∈[-5,5] 上到 25 属于正常，
                // 而 1/x 在 0 附近会冲到 1e15，两者必须能被区分开
                var extent = Math.Max(Math.Abs(def.UMax - def.UMin), Math.Abs(def.VMax - def.VMin));

                return BuildExplicitSurface(def.SurfaceExpression!, def.UMin, def.UMax,
                    def.VMin, def.VMax, def.Resolution, extent, cancellationToken);
            }

            case FuncKind3D.ParametricCurve:
                return BuildParametricCurve(def.CurveX ?? string.Empty, def.CurveY ?? string.Empty,
                    def.CurveZ ?? "0", def.UMin, def.UMax, def.Resolution * 4, cancellationToken);

            case FuncKind3D.ParametricSurface:
                return BuildParametricSurface(def.CurveX ?? string.Empty, def.CurveY ?? string.Empty,
                    def.CurveZ ?? string.Empty, def.UMin, def.UMax, def.VMin, def.VMax,
                    def.Resolution, cancellationToken);

            case FuncKind3D.ImplicitSurface:
            {
                if (string.IsNullOrWhiteSpace(def.SurfaceExpression))
                    return SurfaceBuildResult.Failed("隐函数曲面缺少表达式");

                return BuildImplicitSurface(def.SurfaceExpression!, def.UMin, def.UMax,
                    def.VMin, def.VMax, def.ZMin, def.ZMax, def.Resolution,
                    cancellationToken, progress);
            }

            default:
                return SurfaceBuildResult.Failed($"暂不支持的函数种类：{def.Kind}");
        }
    }

    /// <summary>把构建结果套用函数定义里的样式（线型、线宽、颜色）。</summary>
    public static void ApplyStyle(SurfaceBuildResult result, FuncDef3D def)
    {
        if (result.Curve != null)
        {
            result.Curve.Style = def.Style;
            result.Curve.OverrideColor = def.OverrideColor;
        }

        if (result.Mesh != null && def.OverrideColor.HasValue)
        {
            var color = def.OverrideColor.Value;
            result.Mesh.FaceColor = color;
        }
    }

    /// <summary>构建显函数曲面 <c>z=f(x,y)</c>。</summary>
    public static SurfaceBuildResult BuildExplicitSurface(string expression, double xMin, double xMax,
        double yMin, double yMax, int resolution, double zSpanForGuard,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return SurfaceBuildResult.Failed("曲面表达式为空");

        if (!(xMin < xMax) || !(yMin < yMax))
            return SurfaceBuildResult.Failed("曲面的 x/y 范围无效（下界必须小于上界）");

        var n = ClampResolution(resolution);
        var guard = Math.Max(Math.Abs(zSpanForGuard), 1) * DivergenceGuardFactor;

        // 先求值到二维数组：网格构建需要反复访问同一批值，
        // 边算边建会让每个点被求值两次以上
        var values = new double[n + 1, n + 1];
        var valid = new bool[n + 1, n + 1];
        var omitted = 0;

        for (var i = 0; i <= n; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                return SurfaceBuildResult.Failed("已取消");

            var x = xMin + (xMax - xMin) * i / n;

            for (var j = 0; j <= n; j++)
            {
                var y = yMin + (yMax - yMin) * j / n;

                try
                {
                    var z = FunctionEvaluator.Evaluate(expression, x, y);

                    // 非有限值与"明显发散"的点都不能进网格：
                    // 一个 NaN 顶点会让整块曲面在投影时变成 NaN 而整体消失
                    if (double.IsFinite(z) && Math.Abs(z) <= guard)
                    {
                        values[i, j] = z;
                        valid[i, j] = true;
                    }
                }
                catch (Exception)
                {
                    // 个别点求值失败不应中断整张曲面
                }
            }
        }

        var mesh = new GeoMesh3D { ShowEdges = false, FaceAlpha = SurfaceAlpha };

        void Vertex(double x, double y, double z)
        {
            mesh.Vertices.Add(new Point3D(x, y, z));
        }

        for (var i = 0; i < n; i++)
        {
            var x0 = xMin + (xMax - xMin) * i / n;
            var x1 = xMin + (xMax - xMin) * (i + 1) / n;

            for (var j = 0; j < n; j++)
            {
                var y0 = yMin + (yMax - yMin) * j / n;
                var y1 = yMin + (yMax - yMin) * (j + 1) / n;

                if (!valid[i, j] || !valid[i + 1, j] || !valid[i + 1, j + 1] || !valid[i, j + 1])
                {
                    omitted++;
                    continue;
                }

                var start = mesh.Vertices.Count;

                Vertex(x0, y0, values[i, j]);
                Vertex(x1, y0, values[i + 1, j]);
                Vertex(x1, y1, values[i + 1, j + 1]);
                Vertex(x0, y1, values[i, j + 1]);

                // 绕序 (i,j) → (i+1,j) → (i+1,j+1) 使法线朝 +Z（图的上方）
                mesh.Indices.Add(start);
                mesh.Indices.Add(start + 1);
                mesh.Indices.Add(start + 2);

                mesh.Indices.Add(start);
                mesh.Indices.Add(start + 2);
                mesh.Indices.Add(start + 3);
            }
        }

        if (mesh.Indices.Count == 0)
            return SurfaceBuildResult.Failed("曲面在该范围内没有可绘制的点（表达式可能处处无定义）");

        return new SurfaceBuildResult
        {
            Mesh = mesh,
            OmittedCells = omitted,
            Note = omitted > 0
                ? $"曲面有 {omitted} 块区域因取值发散或无定义被跳过（例如 tan 在 π/2 附近）"
                : null,
        };
    }

    /// <summary>构建参数曲线 <c>(x(t), y(t), z(t))</c>。</summary>
    public static SurfaceBuildResult BuildParametricCurve(string xExpr, string yExpr, string zExpr,
        double tMin, double tMax, int samples, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(xExpr) || string.IsNullOrWhiteSpace(yExpr))
            return SurfaceBuildResult.Failed("参数曲线至少需要 x 与 y 两个分量");

        if (!(tMin < tMax))
            return SurfaceBuildResult.Failed("参数曲线的 t 范围无效（下界必须小于上界）");

        var n = ClampSamples(samples);
        var curve = new GeoCurve3D { Thickness = 2.0 };

        for (var i = 0; i <= n; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                return SurfaceBuildResult.Failed("已取消");

            var t = tMin + (tMax - tMin) * i / n;

            try
            {
                var x = FuncExpr3D.TryEvaluateCurve(xExpr, t, out var vx) ? vx : double.NaN;
                var y = FuncExpr3D.TryEvaluateCurve(yExpr, t, out var vy) ? vy : double.NaN;
                var z = string.IsNullOrWhiteSpace(zExpr)
                    ? 0
                    : FuncExpr3D.TryEvaluateCurve(zExpr!, t, out var vz) ? vz : double.NaN;

                if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                {
                    // 断点处断开而不是连过去：连过去会画出一条并不存在的直线段
                    curve.Points.Add(new Point3D(double.NaN, double.NaN, double.NaN));
                    continue;
                }

                curve.Points.Add(new Point3D(x, y, z));
            }
            catch (Exception)
            {
                curve.Points.Add(new Point3D(double.NaN, double.NaN, double.NaN));
            }
        }

        var usable = 0;
        foreach (var point in curve.Points)
        {
            if (double.IsFinite(point.X)) usable++;
        }

        if (usable < 2)
            return SurfaceBuildResult.Failed("参数曲线在给定范围内没有可绘制的点");

        return new SurfaceBuildResult { Curve = curve };
    }

    /// <summary>构建参数曲面。</summary>
    public static SurfaceBuildResult BuildParametricSurface(string xExpr, string yExpr, string zExpr,
        double uMin, double uMax, double vMin, double vMax, int resolution,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(xExpr) || string.IsNullOrWhiteSpace(yExpr) ||
            string.IsNullOrWhiteSpace(zExpr))
            return SurfaceBuildResult.Failed("参数曲面需要 x / y / z 三个分量");

        if (!(uMin < uMax) || !(vMin < vMax))
            return SurfaceBuildResult.Failed("参数曲面的 u/v 范围无效（下界必须小于上界）");

        var n = ClampResolution(resolution);
        var mesh = new GeoMesh3D { FaceAlpha = SurfaceAlpha };

        // 先生成点阵并标记可用性，再连三角形：与显函数曲面同样的两遍结构
        var grid = new int[n + 1, n + 1];

        for (var i = 0; i <= n; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                return SurfaceBuildResult.Failed("已取消");

            var u = uMin + (uMax - uMin) * i / n;

            for (var j = 0; j <= n; j++)
            {
                var v = vMin + (vMax - vMin) * j / n;

                // 用 &（非短路）而不是 &&：三个分量都要算出来，
                // 短路会让后两个变量处于"可能未赋值"状态，而且局部成功也没有意义
                var ok = FuncExpr3D.TryEvaluateSurfaceComponent(xExpr, u, v, out var px);
                ok &= FuncExpr3D.TryEvaluateSurfaceComponent(yExpr, u, v, out var py);
                ok &= FuncExpr3D.TryEvaluateSurfaceComponent(zExpr, u, v, out var pz);

                if (ok)
                {
                    grid[i, j] = mesh.Vertices.Count;
                    mesh.Vertices.Add(new Point3D(px, py, pz));
                    continue;
                }

                // 该点无定义：标记为不可用，相邻的四边形会被整体跳过而不是连出虚假的平面
                grid[i, j] = -1;
            }
        }

        var omitted = 0;

        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                var a = grid[i, j];
                var b = grid[i + 1, j];
                var c = grid[i + 1, j + 1];
                var d = grid[i, j + 1];

                if (a < 0 || b < 0 || c < 0 || d < 0)
                {
                    omitted++;
                    continue;
                }

                mesh.Indices.Add(a);
                mesh.Indices.Add(b);
                mesh.Indices.Add(c);

                mesh.Indices.Add(a);
                mesh.Indices.Add(c);
                mesh.Indices.Add(d);
            }
        }

        if (mesh.Indices.Count == 0)
            return SurfaceBuildResult.Failed("参数曲面在该范围内没有可绘制的点");

        return new SurfaceBuildResult
        {
            Mesh = mesh,
            OmittedCells = omitted,
            Note = omitted > 0 ? $"参数曲面有 {omitted} 块区域无定义被跳过" : null,
        };
    }

    /// <summary>
    /// 构建隐函数曲面 <c>F(x,y,z)=0</c>（Marching Tetrahedra）。
    /// </summary>
    /// <param name="progress">进度回显（0~1）。采样阶段占据绝大部分耗时，是最需要反馈的部分。</param>
    public static SurfaceBuildResult BuildImplicitSurface(string expression,
        double xMin, double xMax, double yMin, double yMax, double zMin, double zMax,
        int resolution, CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return SurfaceBuildResult.Failed("隐函数表达式为空");

        if (!(xMin < xMax) || !(yMin < yMax) || !(zMin < zMax))
            return SurfaceBuildResult.Failed("隐函数曲面的范围无效（下界必须小于上界）");

        var n = ClampResolution(resolution);

        // 先在整个包围盒上采样符号场。这一步是耗时主体，也是唯一能报告进度的地方
        var samples = new double[n + 1, n + 1, n + 1];

        for (var i = 0; i <= n; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                return SurfaceBuildResult.Failed("已取消");

            var x = xMin + (xMax - xMin) * i / n;

            for (var j = 0; j <= n; j++)
            {
                var y = yMin + (yMax - yMin) * j / n;

                for (var k = 0; k <= n; k++)
                {
                    var z = zMin + (zMax - zMin) * k / n;

                    try
                    {
                        samples[i, j, k] = FunctionEvaluator.Evaluate(expression, x, y, z);
                    }
                    catch (Exception)
                    {
                        samples[i, j, k] = double.NaN;
                    }
                }
            }

            progress?.Report((i + 1) / (double)(n + 1) * 0.85);
        }

        var mesh = new GeoMesh3D { FaceAlpha = SurfaceAlpha };
        var truncated = false;

        var corners = new Point3D[8];
        var cornerValues = new double[8];

        for (var i = 0; i < n && !truncated; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                return SurfaceBuildResult.Failed("已取消");

            for (var j = 0; j < n && !truncated; j++)
            {
                for (var k = 0; k < n; k++)
                {
                    if (mesh.Indices.Count / 3 >= MaxTriangles)
                    {
                        truncated = true;
                        break;
                    }

                    // 单元八个角（索引与下面的四面体分解一一对应）
                    FillCubeCorners(corners, cornerValues, samples, i, j, k,
                        xMin, xMax, yMin, yMax, zMin, zMax, n);

                    MarchCell(mesh, corners, cornerValues, expression);
                }
            }
        }

        if (mesh.Indices.Count == 0)
        {
            return SurfaceBuildResult.Failed(
                "在给定范围内没有找到 F=0 的点。可尝试放大坐标范围，或确认方程两侧已移到同一边（写成 F(x,y,z)=0 的左边）。");
        }

        progress?.Report(1.0);

        // 法线统一朝向 F 增大的方向：四面体法的三角面绕序随情形变化，
        // 不统一就会看到"一半亮一半暗"的斑驳曲面
        OrientNormalsOutward(mesh, expression);

        return new SurfaceBuildResult
        {
            Mesh = mesh,
            Truncated = truncated,
            Note = truncated
                ? $"曲面过于复杂，已达 {MaxTriangles} 个三角面的上限，结果不完整（可降低分辨率或缩小范围）"
                : null,
        };
    }

    /// <summary>曲面的默认面透明度。</summary>
    /// <remarks>
    /// 刻意<b>不设为 255</b>：网格在 255 时会启用背面剔除，于是从下方看曲面会整片消失。
    /// 数学作图里从背面观察曲面是常态，因此这里用轻微透明来换取"两面都可见"。
    ///
    /// <para>取值与 <see cref="GeoMesh3D.ShadingAlpha"/> 一致：明暗已足够表达立体感，
    /// 更透明一些可以让被挡住的线仍可见，打印时也不至于糊成一块黑。</para>
    /// </remarks>
    private const byte SurfaceAlpha = GeoMesh3D.ShadingAlpha;

    // ===== Marching Tetrahedra =====

    /// <summary>
    /// 单元八个角的位置与取值。
    ///
    /// 角点编号约定（与 <c>MarchCell</c> 的四面体分解必须一致）：
    /// 0=(0,0,0) 1=(1,0,0) 2=(1,1,0) 3=(0,1,0) 4=(0,0,1) 5=(1,0,1) 6=(1,1,1) 7=(0,1,1)
    /// </summary>
    private static void FillCubeCorners(Point3D[] corners, double[] values, double[,,] samples,
        int i, int j, int k, double xMin, double xMax, double yMin, double yMax, double zMin,
        double zMax, int n)
    {
        for (var c = 0; c < 8; c++)
        {
            var dx = c & 1;
            var dy = (c >> 1) & 1;
            var dz = (c >> 2) & 1;

            var x = xMin + (xMax - xMin) * (i + dx) / n;
            var y = yMin + (yMax - yMin) * (j + dy) / n;
            var z = zMin + (zMax - zMin) * (k + dz) / n;

            corners[c] = new Point3D(x, y, z);
            values[c] = samples[i + dx, j + dy, k + dz];
        }
    }

    /// <summary>一个立方体内六个四面体的角点索引（共用主对角线 0-6，正好铺满立方体）。</summary>
    private static readonly int[][] Tetrahedra =
    {
        new[] { 0, 1, 2, 6 },
        new[] { 0, 2, 3, 6 },
        new[] { 0, 3, 7, 6 },
        new[] { 0, 7, 4, 6 },
        new[] { 0, 4, 5, 6 },
        new[] { 0, 5, 1, 6 },
    };

    /// <summary>四面体的六条棱（角点索引对）。</summary>
    private static readonly int[][] TetraEdges =
    {
        new[] { 0, 1 }, new[] { 0, 2 }, new[] { 0, 3 },
        new[] { 1, 2 }, new[] { 1, 3 }, new[] { 2, 3 },
    };

    /// <summary>对单个立方体做四面体分解并收集三角面。</summary>
    private static void MarchCell(GeoMesh3D mesh, Point3D[] corners, double[] values, string expression)
    {
        var tetCorners = new Point3D[4];
        var tetValues = new double[4];

        foreach (var tet in Tetrahedra)
        {
            for (var t = 0; t < 4; t++)
            {
                tetCorners[t] = corners[tet[t]];
                tetValues[t] = values[tet[t]];
            }

            // 任一顶点取非有限值时整个四面体跳过：插值点会变成 NaN
            var usable = true;
            for (var t = 0; t < 4; t++)
            {
                if (!double.IsFinite(tetValues[t])) usable = false;
            }

            if (!usable) continue;

            MarchTetrahedron(mesh, tetCorners, tetValues, expression);
        }
    }

    /// <summary>
    /// 单个四面体与等值面的交。
    /// 按"内部顶点个数"分三种情形：1 个 → 1 个三角面；2 个 → 2 个（四边形切成两半）；3 个 → 1 个。
    /// </summary>
    private static void MarchTetrahedron(GeoMesh3D mesh, Point3D[] corners, double[] values,
        string expression)
    {
        var insideCount = 0;
        for (var t = 0; t < 4; t++)
        {
            if (values[t] <= 0) insideCount++;
        }

        // 全内或全外：没有交线
        if (insideCount == 0 || insideCount == 4) return;

        // 收集所有"符号跨越零"的棱及其上的插值点
        var points = new List<Point3D>(4);

        foreach (var edge in TetraEdges)
        {
            var a = edge[0];
            var b = edge[1];

            var va = values[a];
            var vb = values[b];

            if ((va <= 0) == (vb <= 0)) continue;

            var denominator = vb - va;
            if (Math.Abs(denominator) < 1e-18) continue;

            var t = -va / denominator;
            t = Math.Clamp(t, 0, 1);

            points.Add(new Point3D(
                corners[a].X + (corners[b].X - corners[a].X) * t,
                corners[a].Y + (corners[b].Y - corners[a].Y) * t,
                corners[a].Z + (corners[b].Z - corners[a].Z) * t));
        }

        if (points.Count == 3)
        {
            AddTriangle(mesh, points[0], points[1], points[2]);
            return;
        }

        if (points.Count == 4)
        {
            // 四边形切成两个三角形。切法固定，法线方向由
            // OrientNormalsOutward 的全局修正保证，不依赖这里的绕序
            AddTriangle(mesh, points[0], points[1], points[2]);
            AddTriangle(mesh, points[0], points[2], points[3]);
        }
    }

    private static void AddTriangle(GeoMesh3D mesh, Point3D a, Point3D b, Point3D c)
    {
        // 退化三角形（三点几乎共线）不产生面
        var normal = Vector3D.CrossProduct(b - a, c - a);
        if (normal.LengthSquared < 1e-20) return;

        var start = mesh.Vertices.Count;

        mesh.Vertices.Add(a);
        mesh.Vertices.Add(b);
        mesh.Vertices.Add(c);

        mesh.Indices.Add(start);
        mesh.Indices.Add(start + 1);
        mesh.Indices.Add(start + 2);
    }

    /// <summary>
    /// 把每个三角面的绕序统一到"法线朝向 F 增大的方向"。
    ///
    /// <para>为什么必须做这一步：四面体法的三角面绕序随"几个顶点在内部"而变化，
    /// 直接输出会让一半的面的法线朝里，光照一算就是明暗斑驳的碎面（而不是光滑曲面）。
    /// 用数量梯度判定朝向是精确的——F 的梯度天然指向 F 增大的方向，也就是曲面的外侧。</para>
    /// </summary>
    private static void OrientNormalsOutward(GeoMesh3D mesh, string expression)
    {
        var step = 1e-4;

        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var ia = mesh.Indices[i];
            var ib = mesh.Indices[i + 1];
            var ic = mesh.Indices[i + 2];

            if (ia >= mesh.Vertices.Count || ib >= mesh.Vertices.Count || ic >= mesh.Vertices.Count)
                continue;

            var a = mesh.Vertices[ia];
            var b = mesh.Vertices[ib];
            var c = mesh.Vertices[ic];

            var normal = Vector3D.CrossProduct(b - a, c - a);
            if (normal.LengthSquared < 1e-20) continue;

            var centroid = new Point3D((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3,
                (a.Z + b.Z + c.Z) / 3);

            if (!TryGradient(expression, centroid, step, out var gradient)) continue;

            if (Vector3D.DotProduct(normal, gradient) < 0)
            {
                mesh.Indices[i + 1] = ic;
                mesh.Indices[i + 2] = ib;
            }
        }
    }

    /// <summary>数值梯度（中心差分），用于判定曲面外侧方向。求值失败时返回 false。</summary>
    private static bool TryGradient(string expression, Point3D at, double step, out Vector3D gradient)
    {
        gradient = default;

        try
        {
            var dx = FunctionEvaluator.Evaluate(expression, at.X + step, at.Y, at.Z)
                     - FunctionEvaluator.Evaluate(expression, at.X - step, at.Y, at.Z);

            var dy = FunctionEvaluator.Evaluate(expression, at.X, at.Y + step, at.Z)
                     - FunctionEvaluator.Evaluate(expression, at.X, at.Y - step, at.Z);

            var dz = FunctionEvaluator.Evaluate(expression, at.X, at.Y, at.Z + step)
                     - FunctionEvaluator.Evaluate(expression, at.X, at.Y, at.Z - step);

            gradient = new Vector3D(dx, dy, dz);

            return double.IsFinite(gradient.X) && double.IsFinite(gradient.Y) &&
                   double.IsFinite(gradient.Z) && gradient.LengthSquared > 1e-24;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
