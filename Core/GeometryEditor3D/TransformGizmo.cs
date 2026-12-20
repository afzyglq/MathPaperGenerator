using System;
using System.Collections.Generic;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>变换手柄的三种模式。</summary>
public enum GizmoMode
{
    /// <summary>平移：轴向箭头。</summary>
    Translate,

    /// <summary>旋转：三个圆环。</summary>
    Rotate,

    /// <summary>缩放：轴向方块。</summary>
    Scale,
}

/// <summary>手柄的轴。</summary>
public enum GizmoAxis
{
    None,
    X,
    Y,
    Z,
}

/// <summary>一次手柄拖动会话（按下 → 移动 → 抬起）。</summary>
public sealed class GizmoDragSession
{
    public GizmoMode Mode { get; init; }

    public GizmoAxis Axis { get; init; }

    /// <summary>轴方向（单位向量）。</summary>
    public Vector3D AxisDirection { get; init; }

    /// <summary>拖动开始时对象的位置（**不随拖动改变**，是计算增量的基准）。</summary>
    public Point3D Origin { get; init; }

    /// <summary>拖动开始时，鼠标射线在轴上的投影标量。</summary>
    public double StartScalar { get; init; }

    /// <summary>拖动开始时，鼠标射线在旋转平面上的角度（度）。</summary>
    public double StartAngle { get; init; }

    /// <summary>拖动起点的屏幕坐标（平移用屏幕位移换算，不从射线反推）。</summary>
    public Point StartScreen { get; init; }

    /// <summary>轴在屏幕上的单位方向（由手柄原点指向轴端）。</summary>
    public Vector ScreenAxisDirection { get; init; }

    /// <summary>
    /// 轴上"每世界单位"对应的屏幕像素数，也就是该轴在屏幕上的投影比例。
    ///
    /// <para>它同时是灵敏度指标：这个值越小说明轴越"正对"视线、拖动越容易失真。</para>
    /// </summary>
    public double PixelsPerWorldUnit { get; init; }

    /// <summary>实时回显值：平移为位移量、旋转为角度、缩放为系数。</summary>
    public double CurrentValue { get; set; }

    /// <summary>本次拖动是否已经产生过有效更新（用于判断是否要压入撤销栈）。</summary>
    public bool HasChanged { get; set; }
}

/// <summary>拖动一帧的结果。</summary>
public readonly struct GizmoUpdate
{
    /// <summary>平移增量（世界空间）。</summary>
    public Vector3D Translation { get; init; }

    /// <summary>旋转角度（度，绕 <see cref="GizmoDragSession.AxisDirection"/>）。</summary>
    public double AngleDegrees { get; init; }

    /// <summary>缩放系数。</summary>
    public double ScaleFactor { get; init; }

    /// <summary>用于状态栏/数值面板回显的文本值。</summary>
    public double DisplayValue { get; init; }
}

/// <summary>手柄某个轴在屏幕上的线段（供视口绘制与命中测试复用同一份几何）。</summary>
public readonly struct GizmoScreenAxis
{
    public GizmoAxis Axis { get; init; }

    public Point Origin { get; init; }

    public Point Tip { get; init; }
}

/// <summary>
/// 变换手柄：轴向箭头（平移）、圆环（旋转）、轴向方块（缩放）。
///
/// <para><b>为什么手柄的几何要先算成屏幕线段再用</b>：绘制与命中测试若各算一套，
/// 就会出现"箭头画在这里、但要点偏一点才抓得住"的错位。这里让
/// <see cref="BuildScreenAxes"/> / <see cref="BuildScreenRings"/> 同时充当
/// 绘制数据源与命中判据，两者天然一致。</para>
///
/// <para><b>拖动为何用"射线投影"而不是鼠标像素增量</b>：像素增量随视角变化，
/// 转一下视角同样的拖动距离就会对应不同的世界位移；而把射线投影到轴上得到的是
/// 真实的世界位移，且在开启吸附时可以精确落到整数格点。</para>
/// </summary>
public sealed class TransformGizmo
{
    /// <summary>轴线的屏幕长度（像素）。用像素而非世界单位，保证近处远处手柄一样好抓。</summary>
    public double LengthPixels { get; set; } = 88;

    /// <summary>缩放模式下方块中心距原点的比例（略短于平移箭头，便于区分两种手柄）。</summary>
    public double ScaleHandleRatio { get; set; } = 0.78;

    /// <summary>命中容差（像素）。</summary>
    public double HitTolerance { get; set; } = 8;

    /// <summary>圆环离散段数。</summary>
    public int RingSegments { get; set; } = 48;

    public GizmoMode Mode { get; set; } = GizmoMode.Translate;

    /// <summary>当前悬停的轴（用于高亮）。</summary>
    public GizmoAxis HoverAxis { get; set; } = GizmoAxis.None;

    /// <summary>
    /// 计算轴的世界长度：按当前视口的"每像素世界单位"换算，
    /// 使手柄在屏幕上的长度恒定（否则拉远视角手柄会缩成一个点，根本点不中）。
    /// </summary>
    public double GetWorldLength(RenderContext3D ctx) =>
        Math.Max(ctx.Camera.WorldUnitsPerPixel(ctx.Viewport.Height) * LengthPixels, 1e-6);

    public static Vector3D AxisVector(GizmoAxis axis) => axis switch
    {
        GizmoAxis.X => new Vector3D(1, 0, 0),
        GizmoAxis.Y => new Vector3D(0, 1, 0),
        GizmoAxis.Z => new Vector3D(0, 0, 1),
        _ => new Vector3D(0, 0, 0),
    };

    /// <summary>轴的颜色（手柄是界面装饰，用与坐标系一致的辨识色）。</summary>
    public static Color AxisColor(GizmoAxis axis) => axis switch
    {
        GizmoAxis.X => Color.FromRgb(0xF0, 0x62, 0x62),
        GizmoAxis.Y => Color.FromRgb(0x7C, 0xD8, 0x5A),
        GizmoAxis.Z => Color.FromRgb(0x5A, 0xA8, 0xFF),
        _ => Color.FromRgb(0xB0, 0xB0, 0xB0),
    };

    /// <summary>高亮色（悬停或正在拖动的轴）。</summary>
    public static readonly Color HighlightColor = Color.FromRgb(0xFF, 0xD2, 0x4A);

    /// <summary>平移与缩放手柄的屏幕轴线。</summary>
    public List<GizmoScreenAxis> BuildScreenAxes(Point3D origin, RenderContext3D ctx)
    {
        var result = new List<GizmoScreenAxis>(3);

        if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, origin, out var screenOrigin, out _))
            return result;

        var worldLength = GetWorldLength(ctx);
        var ratio = Mode == GizmoMode.Scale ? ScaleHandleRatio : 1.0;

        foreach (var axis in new[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z })
        {
            var tip = origin + AxisVector(axis) * (worldLength * ratio);

            if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, tip, out var screenTip, out _))
                continue;

            result.Add(new GizmoScreenAxis { Axis = axis, Origin = screenOrigin, Tip = screenTip });
        }

        return result;
    }

    /// <summary>旋转手柄的三个圆环（屏幕折线）。</summary>
    public List<(GizmoAxis Axis, Point[] Points)> BuildScreenRings(Point3D origin, RenderContext3D ctx)
    {
        var result = new List<(GizmoAxis, Point[])>(3);
        var worldLength = GetWorldLength(ctx);

        foreach (var axis in new[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z })
        {
            var normal = AxisVector(axis);
            var world = GeoMath3D.TessellateCircle(origin, normal, worldLength, RingSegments);

            var screen = new List<Point>(world.Count);
            var usable = true;

            foreach (var point in world)
            {
                if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, point, out var sp, out _))
                {
                    usable = false;
                    break;
                }

                screen.Add(sp);
            }

            // 圆环只要有任意一点落到相机背后就整体跳过：
            // 只画半圈会让用户以为"这个轴转了但没显示全"，比不画更容易误解
            if (usable && screen.Count >= 3)
                result.Add((axis, screen.ToArray()));
        }

        return result;
    }

    /// <summary>命中测试：返回鼠标下方的轴（无则 <see cref="GizmoAxis.None"/>）。</summary>
    public GizmoAxis HitTest(Point screenPoint, Point3D origin, RenderContext3D ctx)
    {
        var best = GizmoAxis.None;
        var bestDistance = double.MaxValue;

        if (Mode == GizmoMode.Rotate)
        {
            foreach (var (axis, points) in BuildScreenRings(origin, ctx))
            {
                var distance = DistanceToPolyline(screenPoint, points, closed: true);
                if (distance <= HitTolerance && distance < bestDistance)
                {
                    bestDistance = distance;
                    best = axis;
                }
            }

            return best;
        }

        foreach (var axisLine in BuildScreenAxes(origin, ctx))
        {
            var distance = Mode == GizmoMode.Scale
                // 缩放手柄只在方块附近可抓：整条轴线都能抓的话，
                // 靠近原点处会与"选中对象本身"的点击冲突
                ? Distance(screenPoint, axisLine.Tip)
                : DistanceToSegment(screenPoint, axisLine.Origin, axisLine.Tip);

            if (distance <= HitTolerance && distance < bestDistance)
            {
                bestDistance = distance;
                best = axisLine.Axis;
            }
        }

        return best;
    }

    /// <summary>按下时建立拖动会话。返回 null 表示没有抓到手柄（应当交给选择/放置逻辑）。</summary>
    public GizmoDragSession? TryBeginDrag(Point screenPoint, Point3D origin, RenderContext3D ctx)
    {
        var axis = HitTest(screenPoint, origin, ctx);
        if (axis == GizmoAxis.None) return null;

        var axisDirection = AxisVector(axis);
        var ray = Projection3D.CreateRay(ctx.Camera, ctx.Viewport, screenPoint);

        // 记录轴在屏幕上的方向与投影比例，供平移按"屏幕位移沿轴分量"换算
        var screenAxis = new Vector(1, 0);
        var pixelsPerUnit = 0.0;

        foreach (var item in BuildScreenAxes(origin, ctx))
        {
            if (item.Axis != axis) continue;

            screenAxis = item.Tip - item.Origin;
            var worldLength = GetWorldLength(ctx);

            if (worldLength > 1e-9)
                pixelsPerUnit = screenAxis.Length / worldLength;

            if (screenAxis.Length > 1e-9)
                screenAxis.Normalize();

            break;
        }

        var session = new GizmoDragSession
        {
            Mode = Mode,
            Axis = axis,
            AxisDirection = axisDirection,
            Origin = origin,
            StartScalar = TryScalarOnAxis(ray, origin, axisDirection, out var scalar) ? scalar : 0,
            StartAngle = TryAngleAroundAxis(ray, origin, axisDirection, out var angle) ? angle : 0,
            StartScreen = screenPoint,
            ScreenAxisDirection = screenAxis,
            PixelsPerWorldUnit = pixelsPerUnit,
        };

        return session;
    }

    /// <summary>
    /// 轴在屏幕上至少要有这么多像素/世界单位，才认为拖动是可靠的。
    ///
    /// <para>低于此值说明轴几乎正对视线，此时任何换算都会被放大几十倍，
    /// 用户会感到"轻轻一拖就飞出去"。这里宁可拒绝本次更新也不给出乱跳的结果，
    /// 由调用方提示用户换个视角或用数值面板。</para>
    /// </summary>
    public const double MinPixelsPerWorldUnit = 8;

    /// <summary>
    /// 拖动时的吸附半径（像素）。
    ///
    /// <para>约 10 像素是"能精确对上格点"与"不会觉得被粘住"之间的常见取值：
    /// 小于它几乎对不准，大于它拖动会明显发涩。</para>
    /// </summary>
    public const double MagneticPixels = 10;

    /// <summary>拖动中：由当前鼠标位置算出本次变换的增量。</summary>
    public bool TryUpdate(GizmoDragSession session, Point screenPoint, RenderContext3D ctx,
        SnapSettings snap, out GizmoUpdate update)
    {
        update = default;

        var ray = Projection3D.CreateRay(ctx.Camera, ctx.Viewport, screenPoint);
        var axis = session.AxisDirection;

        switch (session.Mode)
        {
            case GizmoMode.Translate:
            {
                // 用"屏幕位移沿轴方向的分量"换算世界位移，而不是把鼠标射线投到轴上。
                //
                // 射线投影的换算里有一个 1/(1-(轴·视线)²) 的分母：轴一旦接近正对视线，
                // 分母趋近 0、标量发散 —— 表现就是"轻轻一拖就飞出去"（实测放大几十倍）。
                // 而且射线投影对**垂直于箭头**的移动同样有响应，物体跟着乱走。
                //
                // 屏幕分量法则没有这些问题：顺着箭头拖 1:1 跟手，垂直方向拖完全不动，
                // 也不依赖视角缩放（因为已按该轴的屏幕投影比例做了归一化）。
                if (session.PixelsPerWorldUnit < MinPixelsPerWorldUnit)
                    return false;

                var screenDelta = screenPoint - session.StartScreen;

                var along = screenDelta.X * session.ScreenAxisDirection.X
                            + screenDelta.Y * session.ScreenAxisDirection.Y;

                var worldDelta = along / session.PixelsPerWorldUnit;

                // 吸附半径按像素给定再换算成世界单位：这样"吸住"的手感与缩放级别无关。
                // 若按世界单位给死（例如固定 0.25），放大后会变成巨大的死区。
                var magneticRadius = session.PixelsPerWorldUnit > 1e-9
                    ? MagneticPixels / session.PixelsPerWorldUnit
                    : 0;

                // 只吸附**拖动轴**上的绝对坐标，其余两轴一律保持原值：
                // 若三轴都吸，物体会被从拖动轴上"拉偏"，而轴约束拖动的前提正是另外两轴不变。
                var originOnAxis = AxisComponent((Vector3D)session.Origin, session.Axis);
                var targetOnAxis = originOnAxis + worldDelta;
                var snappedOnAxis = snap.SnapValueMagnetic(targetOnAxis, magneticRadius);

                var translation = axis * (snappedOnAxis - originOnAxis);

                session.CurrentValue = worldDelta;
                session.HasChanged = true;

                update = new GizmoUpdate
                {
                    Translation = translation,
                    DisplayValue = AxisComponent(translation, session.Axis),
                };

                return true;
            }

            case GizmoMode.Rotate:
            {
                if (!TryAngleAroundAxis(ray, session.Origin, axis, out var angle))
                    return false;

                var delta = NormalizeDelta(angle - session.StartAngle);
                var snapped = snap.SnapAngle(delta);

                session.CurrentValue = snapped;
                session.HasChanged = true;

                update = new GizmoUpdate
                {
                    AngleDegrees = snapped,
                    DisplayValue = snapped,
                };

                return true;
            }

            case GizmoMode.Scale:
            {
                if (!TryScalarOnAxis(ray, session.Origin, axis, out var scalar))
                    return false;

                // 用"沿轴的投影标量之比"而不是距离之比：
                // 距离之比在抓点落在原点附近时会爆掉，标量之比则始终稳定
                if (Math.Abs(session.StartScalar) < 1e-6) return false;

                var factor = scalar / session.StartScalar;
                if (!double.IsFinite(factor) || Math.Abs(factor) < 1e-3) return false;

                var snapped = snap.SnapScale(factor);

                session.CurrentValue = snapped;
                session.HasChanged = true;

                update = new GizmoUpdate
                {
                    ScaleFactor = snapped,
                    DisplayValue = snapped,
                };

                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>取平移/缩放手柄在某轴上的投影标量（射线与轴线最近点的轴参数）。</summary>
    private static bool TryScalarOnAxis(Ray3D ray, Point3D origin, Vector3D axis, out double scalar)
    {
        scalar = 0;

        var w0 = origin - ray.Origin;

        var b = Vector3D.DotProduct(axis, ray.Direction);
        var d = Vector3D.DotProduct(axis, w0);
        var e = Vector3D.DotProduct(ray.Direction, w0);

        // 轴与视线近乎平行时无解：此时该轴在屏幕上退化成一个点，无法判断用户想拖多少。
        // 按 UE 的习惯这里直接放弃本次更新（保留原值），而不是给出一个乱跳的结果。
        var denominator = 1 - b * b;

        // 完全没有解：轴与视线严格平行
        if (Math.Abs(denominator) < 1e-9) return false;

        // 分母过小意味着"轴几乎正对视线"。此时标量会被放大到几十倍，
        // 直接把分母夹到下限，把最大放大倍数限制在约 4 倍以内 ——
        // 既不会让结果乱跳，也仍然允许用户把这一轴拖到位（而不是点下去毫无反应）。
        const double MinDenominator = 0.25;

        if (Math.Abs(denominator) < MinDenominator)
            denominator = Math.Sign(denominator) * MinDenominator;

        scalar = (b * e - d) / denominator;
        return double.IsFinite(scalar);
    }

    /// <summary>取旋转手柄的当前角度：把射线投到垂直于轴的平面上，量出它在平面基下的方位角。</summary>
    private static bool TryAngleAroundAxis(Ray3D ray, Point3D origin, Vector3D axis, out double angleDegrees)
    {
        angleDegrees = 0;

        var denominator = Vector3D.DotProduct(axis, ray.Direction);
        if (Math.Abs(denominator) < 1e-9) return false;   // 射线与旋转平面平行，无交点

        var t = Vector3D.DotProduct(axis, origin - ray.Origin) / denominator;
        if (t <= 0) return false;                          // 交点在相机背后

        var hit = ray.At(t);
        var radial = hit - origin;

        if (radial.LengthSquared < 1e-12) return false;

        GeoMath3D.BuildPlaneBasis(axis, out var u, out var v);

        angleDegrees = Math.Atan2(
            Vector3D.DotProduct(radial, v),
            Vector3D.DotProduct(radial, u)) * 180.0 / Math.PI;

        return double.IsFinite(angleDegrees);
    }

    /// <summary>把角度差归一到 (-180, 180]，避免跨过 ±180 时数值突跳。</summary>
    private static double NormalizeDelta(double degrees)
    {
        while (degrees > 180) degrees -= 360;
        while (degrees <= -180) degrees += 360;

        return degrees;
    }

    /// <summary>取出向量在指定轴上的分量（数值面板只显示被拖动的那一维）。</summary>
    private static double AxisComponent(Vector3D vector, GizmoAxis axis) => axis switch
    {
        GizmoAxis.X => vector.X,
        GizmoAxis.Y => vector.Y,
        GizmoAxis.Z => vector.Z,
        _ => 0,
    };

    internal static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    internal static double DistanceToSegment(Point point, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = dx * dx + dy * dy;

        if (lengthSquared < 1e-12) return Distance(point, a);

        var t = Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);

        return Distance(point, new Point(a.X + t * dx, a.Y + t * dy));
    }

    internal static double DistanceToPolyline(Point point, IReadOnlyList<Point> points, bool closed)
    {
        if (points.Count == 0) return double.MaxValue;
        if (points.Count == 1) return Distance(point, points[0]);

        var best = double.MaxValue;
        var count = closed ? points.Count : points.Count - 1;

        for (var i = 0; i < count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            best = Math.Min(best, DistanceToSegment(point, a, b));
        }

        return best;
    }
}
