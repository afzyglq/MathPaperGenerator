using System;
using System.Collections.Generic;
using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 3D 场景的**投影与图元组装**（平台无关部分）。
///
/// <para>职责：把模型层发射的世界空间图元 <see cref="ScenePrimitive3D"/> 投影到屏幕、
/// 做背面剔除与画家算法排序，产出 <see cref="ProjectedPrimitive3D"/> 供各平台的后端绘制。</para>
///
/// <para><b>为什么不含任何绘制调用</b>：桌面用 WPF、手机用 Avalonia/Skia，
/// 两端的绘制 API 无法共用；而"投影、剔除、排序、着色、深度提示"这些**决策**是共用的。
/// 因此本类只做决策（图元 + 屏幕坐标 + 排序键），绘制交给各自的薄后端 ——
/// 这样"屏幕上看到的"与"手机上看到的"必然一致，而不是两套实现各画各的。</para>
///
/// <para>可视化后端见桌面端 <c>ScenePainter3D</c>（WPF）。</para>
/// </summary>
public static class SceneRenderer3D
{
    /// <summary>深度提示的强度：最远处保留多少线宽与不透明度。</summary>
    private const double FarWidthFactor = 0.7;
    private const double FarAlphaFactor = 0.55;
    /// <summary>Lambert 着色的环境光比例（保证背光面仍可看清）。</summary>
    private const double Ambient = 0.35;
    /// <summary>收集场景中全部对象发射的图元（公开以便测试直接校验，无需创建绘图上下文）。</summary>
    public static List<ScenePrimitive3D> CollectPrimitives(Scene3D scene, RenderContext3D ctx)
    {
        var primitives = new List<ScenePrimitive3D>();

        foreach (var obj in scene.RenderableObjects())
            obj.Collect(ctx, primitives);

        return primitives;
    }
    /// <summary>
    /// 投影全部图元并按深度排序（远→近），返回可绘制的有序列表。
    ///
    /// <para>排序键用图元的**最近点**而不是质心：相互穿插的面用质心排序时经常错位，
    /// 而"这个图元最近的部分有多近"更符合画家算法需要的次序。</para>
    ///
    /// <para>完全位于相机背后的图元在这里被丢弃；跨越近裁剪面的折线会被裁切成多段。</para>
    /// </summary>
    public static List<ProjectedPrimitive3D> ProjectAndSort(List<ScenePrimitive3D> primitives,
        RenderContext3D ctx)
    {
        var items = new List<ProjectedPrimitive3D>(primitives.Count);

        foreach (var primitive in primitives)
        {
            if (TryProject(primitive, ctx, out var item))
                items.Add(item);
        }

        // 远 → 近：NDC 深度越大越远
        items.Sort(static (a, b) => b.Depth.CompareTo(a.Depth));
        return items;
    }
    /// <summary>投影单个图元。返回 false 表示它完全不可见（在相机背后或被背面剔除）。</summary>
    private static bool TryProject(ScenePrimitive3D primitive, RenderContext3D ctx,
        out ProjectedPrimitive3D item)
    {
        item = null!;

        switch (primitive)
        {
            case LinePrimitive3D line:
            {
                var runs = ProjectPolyline(ctx, line.Points, line.Closed, out var depth);
                if (runs.Count == 0) return false;

                item = new ProjectedPrimitive3D(primitive, depth) { LineRuns = runs };
                return true;
            }

            case FacePrimitive3D face:
            {
                if (face.BackFaceCull && !IsFrontFacing(face, ctx)) return false;

                var screen = new Point[face.Vertices.Length];
                var depth = double.MaxValue;

                for (var i = 0; i < face.Vertices.Length; i++)
                {
                    if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, face.Vertices[i],
                            out var projected, out var pointDepth))
                    {
                        // 面跨越近裁剪面时直接跳过：近裁剪面在场景中极小，
                        // 逐个面做多边形裁剪的复杂度不值得。极端情况下的表现是
                        // "相机贴到物体表面时该面短暂消失"，不影响正常作图。
                        return false;
                    }

                    screen[i] = projected;
                    depth = Math.Min(depth, pointDepth);
                }

                item = new ProjectedPrimitive3D(primitive, depth) { ScreenPoints = screen };
                return true;
            }

            case MarkerPrimitive3D marker:
            {
                if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, marker.Center,
                        out var screen, out var depth))
                    return false;

                item = new ProjectedPrimitive3D(primitive, depth) { ScreenPoint = screen };
                return true;
            }

            case LabelPrimitive3D label:
            {
                if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, label.Anchor,
                        out var screen, out var depth))
                    return false;

                item = new ProjectedPrimitive3D(primitive, depth) { ScreenPoint = screen };
                return true;
            }

            default:
                return false;
        }
    }
    /// <summary>
    /// 投影折线，跨越近裁剪面的部分被裁成多段。
    /// 返回的每一段都是可直接连线的屏幕点序列。
    /// </summary>
    private static List<Point[]> ProjectPolyline(RenderContext3D ctx, Point3D[] points,
        bool closed, out double nearestDepth)
    {
        var runs = new List<Point[]>();
        nearestDepth = double.MaxValue;

        if (points.Length < 2) return runs;

        var count = closed ? points.Length : points.Length - 1;
        var current = new List<Point>();

        for (var i = 0; i < count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Length];

            if (Projection3D.TryProjectSegment(ctx.Camera, ctx.Viewport, a, b,
                    out var screenA, out var screenB, out var depth))
            {
                nearestDepth = Math.Min(nearestDepth, depth);

                if (current.Count == 0) current.Add(screenA);
                current.Add(screenB);
            }
            else if (current.Count > 0)
            {
                // 这一段在相机背后：把已累积的部分收尾，后续线段另起一段
                runs.Add(current.ToArray());
                current.Clear();
            }
        }

        if (current.Count > 1)
            runs.Add(current.ToArray());

        return runs;
    }
    /// <summary>
    /// 面是否朝向相机。透视下用"面的中心指向相机"判断；正交下用视线方向判断
    /// （正交投影没有透视中心，用视线方向才对）。
    /// </summary>
    private static bool IsFrontFacing(FacePrimitive3D face, RenderContext3D ctx)
    {
        var count = face.Vertices.Length;
        if (count == 0) return false;

        double cx = 0, cy = 0, cz = 0;
        foreach (var vertex in face.Vertices)
        {
            cx += vertex.X;
            cy += vertex.Y;
            cz += vertex.Z;
        }

        var center = new Point3D(cx / count, cy / count, cz / count);

        var viewDirection = ctx.Camera.IsOrthographic
            ? -ctx.Camera.Forward
            : ctx.Camera.Position - center;

        return Vector3D.DotProduct(face.Normal, viewDirection) > 0;
    }
    /// <summary>Lambert 着色：环境光 + 漫反射。</summary>
    public static Color Shade(Vector3D normal, Color baseColor, Vector3D lightDirection)
    {
        var intensity = Ambient;

        if (normal.LengthSquared > 1e-18)
        {
            var unit = normal;
            unit.Normalize();

            intensity += (1 - Ambient) * Math.Max(0, Vector3D.DotProduct(unit, lightDirection));
        }

        intensity = Math.Clamp(intensity, 0, 1);

        return Color.FromArgb(
            baseColor.A,
            (byte)(baseColor.R * intensity),
            (byte)(baseColor.G * intensity),
            (byte)(baseColor.B * intensity));
    }
    /// <summary>深度因子：把 NDC 深度映射为线宽与不透明度的缩放（近处为 1，远处最小）。</summary>
    internal static (double Width, double Alpha) DepthFactors(double depth)
    {
        // NDC 深度：-1 最近、+1 最远
        var t = Math.Clamp((depth + 1) / 2, 0, 1);

        return (
            1 - (1 - FarWidthFactor) * t,
            1 - (1 - FarAlphaFactor) * t);
    }
    internal static Color WithAlpha(Color color, double factor)
    {
        factor = Math.Clamp(factor, 0, 1);
        return Color.FromArgb((byte)(color.A * factor), color.R, color.G, color.B);
    }
    /// <summary>网格线的取值集合（复用刻度生成，因此"显示全部刻度"也会影响网格密度）。</summary>
    internal static IEnumerable<double> EnumerateGridValues(CoordinateSystem3D coord, Axis3D axis)
    {
        var (min, max) = coord.GetRange(axis);
        return CoordinateSystem3D.BuildTicks(
            min, max, coord.TickInterval, coord.GetCustomTicks(axis), coord.ShowAllTicks);
    }
    /// <summary>
    /// 由"平面法线 + 线方向轴 + 该轴上的位置 + 沿线轴的位置"构造世界坐标点。
    /// 剩下的那个分量（既非法线也非线方向）取 0，即线落在过原点的平面上。
    /// </summary>
    internal static Point3D PointOnPlane(Axis3D planeNormal, Axis3D lineAxis, double lineValue, double alongValue)
    {
        var remaining = (Axis3D)(3 - (int)planeNormal - (int)lineAxis);

        var result = new Point3D();
        SetComponent(ref result, lineAxis, lineValue);
        SetComponent(ref result, remaining, 0);
        return result;
    }
    internal static void SetComponent(ref Point3D point, Axis3D axis, double value)
    {
        switch (axis)
        {
            case Axis3D.X: point.X = value; break;
            case Axis3D.Y: point.Y = value; break;
            default: point.Z = value; break;
        }
    }
    /// <summary>
    /// 坐标轴颜色：与平面几何一致 —— **只用前景色**，不再区分 X 红 / Y 绿 / Z 蓝。
    ///
    /// <para>两条理由：一是立体几何图要嵌进试卷打印，而同一页上的平面几何图都是单色线稿，
    /// 彩色坐标轴会显得格格不入；二是打印与 PDF 导出本身就只输出深色，
    /// 彩色在黑白输出里只会退化成深浅不一的灰，反而失去辨识作用。</para>
    ///
    /// <para>三条轴改由**端点字母**（x / y / z）与视口左上角的坐标轴指示器区分 ——
    /// 这也正是教材里画空间直角坐标系的通行做法。</para>
    /// </summary>
    internal static Color AxisColor(Axis3D axis, RenderContext3D ctx) => ctx.Foreground;
    /// <summary>
    /// 网格颜色：由前景色派生的低透明度中性灰。
    ///
    /// <para>刻意不用固定的蓝灰：网格是背景，必须比图形本身更弱，
    /// 而"更弱"是相对**当前配色**而言的 —— 编辑器里是浅色线条、网格应更淡，
    /// 打印时是黑色线条、网格也应是淡灰。顺着前景色派生就自动满足这两种情形，
    /// 且不会在黑白输出里冒出一层带色相的灰。</para>
    /// </summary>
    internal static Color GridColor(RenderContext3D ctx) =>
        Color.FromArgb(0x38, ctx.Foreground.R, ctx.Foreground.G, ctx.Foreground.B);
}
/// <summary>已投影、可直接绘制的图元。</summary>
public sealed class ProjectedPrimitive3D
{
    public ScenePrimitive3D Primitive { get; }

    /// <summary>排序键（NDC 深度，越小越近）。</summary>
    public double Depth { get; }

    /// <summary>折线的屏幕坐标（可能被近裁剪面裁成多段；闭合折线补足收尾连线）。</summary>
    public List<Point[]> LineRuns { get; internal set; } = new();

    /// <summary>面的屏幕顶点。</summary>
    public Point[] ScreenPoints { get; internal set; } = Array.Empty<Point>();

    /// <summary>标记/标签的屏幕锚点。</summary>
    public Point ScreenPoint { get; internal set; }

    internal ProjectedPrimitive3D(ScenePrimitive3D primitive, double depth)
    {
        Primitive = primitive;
        Depth = depth;
    }
}
