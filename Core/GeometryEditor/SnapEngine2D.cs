using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 2D 吸附类型。枚举顺序即默认优先级（越靠前越优先）。
/// </summary>
public enum GeoSnapKind
{
    None = 0,
    /// <summary>吸附到已有点（复用该点对象，而不是新建一个重合点）。</summary>
    Point = 1,
    /// <summary>两条线/圆的交点。</summary>
    Intersection = 2,
    /// <summary>线段/向量的中点。</summary>
    Midpoint = 3,
    /// <summary>线段上的最近点。</summary>
    OnSegment = 4,
    /// <summary>射线上的最近点。</summary>
    OnRay = 5,
    /// <summary>向量上的最近点。</summary>
    OnVector = 6,
    /// <summary>圆上的最近点。</summary>
    OnCircle = 7,
    /// <summary>椭圆上的最近点。</summary>
    OnEllipse = 8,
}

/// <summary>
/// 一次吸附命中的结果。
///
/// <para><see cref="Position"/> 与画布内几何对象处于同一坐标空间（屏幕坐标或数学坐标），
/// 调用方直接拿来建点即可。<see cref="Target"/>/<see cref="Parameter"/> 用于建立"附着"关系：
/// 线性对象上为参数 t（线段/向量 0~1，射线 ≥0），圆/椭圆上为中心角（弧度）。</para>
/// </summary>
public sealed class GeoSnapResult
{
    public GeoSnapKind Kind { get; init; }
    public Point Position { get; init; }
    /// <summary>命中"已有点"时，被复用的那个点对象。</summary>
    public GeoPoint? ExistingPoint { get; init; }
    /// <summary>命中的几何对象（线段/射线/向量/圆/椭圆）。</summary>
    public GeoObject? Target { get; init; }
    /// <summary>附着参数，含义见类型说明。</summary>
    public double Parameter { get; init; }
    /// <summary>给编辑器的提示文字（如"中点""圆上"）。</summary>
    public string Hint { get; init; } = "";
}

/// <summary>
/// 平台无关的 2D 吸附引擎。
///
/// <para><b>为什么需要独立引擎</b>：改造前每个工具各写一份"点附近的判断"，
/// 结果只有"已有点"能吸住——点到线上、圆上、交点、中点都不行，
/// 而且线段起点在鼠标按下时吸住了、松开时又忘了（起点吸附被丢弃）。
/// 把候选生成与排序收敛到一处后，所有工具共用同一套规则，行为一致且可单测。</para>
///
/// <para>候选及其优先级（与 GeoGebra 的自动吸附思路一致）：
/// 已有点 → 交点 → 中点 → 对象上的投影点。同级取屏幕距离最近者。
/// 距离阈值以**像素**给出，通过 <c>unitsPerPixel</c> 换算到模型单位，
/// 因此画布缩放不会改变手感。</para>
/// </summary>
public sealed class GeoSnapEngine2D
{
    /// <summary>吸附半径（像素）。</summary>
    public double TolerancePixels { get; set; } = 12;

    public bool SnapToPoints { get; set; } = true;
    public bool SnapToIntersections { get; set; } = true;
    public bool SnapToMidpoints { get; set; } = true;
    public bool SnapToObjects { get; set; } = true;

    /// <summary>
    /// 在给定对象集合中查找光标附近的吸附点。
    /// </summary>
    /// <param name="objects">当前画布的全部几何对象。</param>
    /// <param name="cursor">光标位置（与对象同一坐标空间）。</param>
    /// <param name="unitsPerPixel">一个像素对应多少模型单位；屏幕坐标模式下为 1。</param>
    /// <param name="exclude">需要排除的对象（例如正在拖动的点本身）。</param>
    /// <param name="attachmentsOnly">
    /// 只返回"对象上"的投影（用于拖动点时把点贴到线/圆上，不吸附到其它点或交点，
    /// 避免两个顶点被拖到重合而看不出问题）。
    /// </param>
    public GeoSnapResult? Snap(
        IReadOnlyList<GeoObject> objects,
        Point cursor,
        double unitsPerPixel = 1,
        GeoObject? exclude = null,
        bool attachmentsOnly = false)
    {
        if (objects == null || objects.Count == 0) return null;
        if (!double.IsFinite(unitsPerPixel) || unitsPerPixel <= 0) unitsPerPixel = 1;

        var tolerance = TolerancePixels * unitsPerPixel;
        if (!(tolerance > 0)) return null;

        GeoSnapResult? best = null;
        var bestPriority = int.MaxValue;
        var bestDistance = double.MaxValue;

        void Consider(GeoSnapResult candidate, int priority)
        {
            var distance = (candidate.Position - cursor).Length;
            if (distance > tolerance) return;

            if (priority < bestPriority || (priority == bestPriority && distance < bestDistance))
            {
                best = candidate;
                bestPriority = priority;
                bestDistance = distance;
            }
        }

        // 1. 已有点：必须复用对象本身，否则顶点会被复制成互不相干的两个点
        if (!attachmentsOnly && SnapToPoints)
        {
            foreach (var obj in objects)
            {
                if (obj is not GeoPoint point || ReferenceEquals(point, exclude)) continue;

                Consider(new GeoSnapResult
                {
                    Kind = GeoSnapKind.Point,
                    Position = point.Position,
                    ExistingPoint = point,
                    Hint = string.IsNullOrEmpty(point.Label) ? "已有点" : $"点 {point.Label}",
                }, 1);
            }
        }

        // 先把光标附近的"曲线类"对象找出来。交点一定落在两个对象附近，
        // 因此只需在这些对象之间求交，避免每帧做 O(n²) 的全量运算。
        var near = new List<ObjectProximity>();
        foreach (var obj in objects)
        {
            if (obj is GeoPoint || ReferenceEquals(obj, exclude)) continue;
            if (!GeoAttachment2D.TryGetProximity(obj, cursor, out var closest, out var parameter, out var distance)) continue;
            if (distance <= tolerance)
                near.Add(new ObjectProximity(obj, closest, parameter, distance));
        }

        // 2. 交点
        if (!attachmentsOnly && SnapToIntersections)
        {
            for (var i = 0; i < near.Count; i++)
            {
                for (var j = i + 1; j < near.Count; j++)
                {
                    foreach (var hit in Intersections(near[i].Object, near[j].Object))
                    {
                        Consider(new GeoSnapResult
                        {
                            Kind = GeoSnapKind.Intersection,
                            Position = hit,
                            Hint = "交点",
                        }, 2);
                    }
                }
            }
        }

        // 3. 中点（附着参数 0.5，线段缩放后中点仍然成立）
        if (!attachmentsOnly && SnapToMidpoints)
        {
            foreach (var item in near)
            {
                if (item.Object is not GeoSegment && item.Object is not GeoVector) continue;

                var mid = GeoAttachment2D.ComputePosition(item.Object, 0.5);
                Consider(new GeoSnapResult
                {
                    Kind = GeoSnapKind.Midpoint,
                    Position = mid,
                    Target = item.Object,
                    Parameter = 0.5,
                    Hint = "中点",
                }, 3);
            }
        }

        // 4. 对象上的投影点
        if (SnapToObjects)
        {
            foreach (var item in near)
            {
                var kind = KindOf(item.Object);
                if (kind == GeoSnapKind.None) continue;

                Consider(new GeoSnapResult
                {
                    Kind = kind,
                    Position = item.Closest,
                    Target = item.Object,
                    Parameter = item.Parameter,
                    Hint = HintOf(kind),
                }, 4);
            }
        }

        return best;
    }

    private readonly record struct ObjectProximity(
        GeoObject Object, Point Closest, double Parameter, double Distance);

    internal static GeoSnapKind KindOf(GeoObject obj) => obj switch
    {
        GeoSegment => GeoSnapKind.OnSegment,
        GeoRay => GeoSnapKind.OnRay,
        GeoVector => GeoSnapKind.OnVector,
        GeoCircle => GeoSnapKind.OnCircle,
        GeoEllipse => GeoSnapKind.OnEllipse,
        _ => GeoSnapKind.None,
    };

    internal static string HintOf(GeoSnapKind kind) => kind switch
    {
        GeoSnapKind.Point => "已有点",
        GeoSnapKind.Intersection => "交点",
        GeoSnapKind.Midpoint => "中点",
        GeoSnapKind.OnSegment => "线段上",
        GeoSnapKind.OnRay => "射线上",
        GeoSnapKind.OnVector => "向量上",
        GeoSnapKind.OnCircle => "圆上",
        GeoSnapKind.OnEllipse => "椭圆上",
        _ => "",
    };

    // ===== 交点 =====

    private static IEnumerable<Point> Intersections(GeoObject a, GeoObject b)
    {
        if (a is GeoCircle circleA && b is GeoCircle circleB)
        {
            foreach (var p in CircleCircleIntersections(circleA, circleB)) yield return p;
            yield break;
        }

        if (a is GeoCircle circle && TryGetLine(b, out var startB, out var dirB, out var minB, out var maxB))
        {
            foreach (var p in LineCircleIntersections(startB, dirB, minB, maxB, circle)) yield return p;
            yield break;
        }

        if (b is GeoCircle circle2 && TryGetLine(a, out var startA, out var dirA, out var minA, out var maxA))
        {
            foreach (var p in LineCircleIntersections(startA, dirA, minA, maxA, circle2)) yield return p;
            yield break;
        }

        if (TryGetLine(a, out var p1, out var d1, out var t1Min, out var t1Max)
            && TryGetLine(b, out var p2, out var d2, out var t2Min, out var t2Max))
        {
            foreach (var p in LineLineIntersections(p1, d1, t1Min, t1Max, p2, d2, t2Min, t2Max))
                yield return p;
        }
    }

    /// <summary>把线段/射线/向量统一成"起点 + 方向 + 参数范围"。</summary>
    private static bool TryGetLine(
        GeoObject obj, out Point start, out Vector direction, out double minT, out double maxT)
    {
        switch (obj)
        {
            case GeoSegment segment:
                start = segment.Start.Position;
                direction = segment.End.Position - segment.Start.Position;
                minT = 0;
                maxT = 1;
                return true;
            case GeoVector vector:
                start = vector.Start.Position;
                direction = vector.End.Position - vector.Start.Position;
                minT = 0;
                maxT = 1;
                return true;
            case GeoRay ray:
                start = ray.Start.Position;
                direction = ray.End.Position - ray.Start.Position;
                minT = 0;
                maxT = double.PositiveInfinity;
                return true;
            default:
                start = default;
                direction = default;
                minT = 0;
                maxT = 0;
                return false;
        }
    }

    private static bool InDomain(double t, double minT, double maxT) =>
        t >= minT - 1e-9 && t <= maxT + 1e-9;

    private static double Cross(Vector a, Vector b) => a.X * b.Y - a.Y * b.X;

    private static IEnumerable<Point> LineLineIntersections(
        Point p1, Vector d1, double min1, double max1,
        Point p2, Vector d2, double min2, double max2)
    {
        var denominator = Cross(d1, d2);
        if (Math.Abs(denominator) < 1e-9) yield break;

        var qp = p2 - p1;
        var t1 = Cross(qp, d2) / denominator;
        var t2 = Cross(qp, d1) / denominator;

        if (!InDomain(t1, min1, max1) || !InDomain(t2, min2, max2)) yield break;

        yield return p1 + d1 * t1;
    }

    private static IEnumerable<Point> LineCircleIntersections(
        Point start, Vector direction, double minT, double maxT, GeoCircle circle)
    {
        var radius = circle.Radius;
        if (radius < 1e-6) yield break;

        var center = circle.Center.Position;
        var fx = start.X - center.X;
        var fy = start.Y - center.Y;

        var a = direction.LengthSquared;
        if (a < 1e-12) yield break;

        var b = 2 * (fx * direction.X + fy * direction.Y);
        var c = fx * fx + fy * fy - radius * radius;
        var discriminant = b * b - 4 * a * c;
        if (discriminant < 0) yield break;

        var root = Math.Sqrt(discriminant);
        var t1 = (-b - root) / (2 * a);
        var t2 = (-b + root) / (2 * a);

        if (InDomain(t1, minT, maxT)) yield return start + direction * t1;
        if (Math.Abs(t2 - t1) > 1e-9 && InDomain(t2, minT, maxT))
            yield return start + direction * t2;
    }

    private static IEnumerable<Point> CircleCircleIntersections(GeoCircle first, GeoCircle second)
    {
        var r1 = first.Radius;
        var r2 = second.Radius;
        if (r1 < 1e-6 || r2 < 1e-6) yield break;

        var delta = second.Center.Position - first.Center.Position;
        var distance = delta.Length;
        if (distance < 1e-9) yield break;
        if (distance > r1 + r2 + 1e-9) yield break;
        if (distance < Math.Abs(r1 - r2) - 1e-9) yield break;

        var a = (r1 * r1 - r2 * r2 + distance * distance) / (2 * distance);
        var hSquared = r1 * r1 - a * a;
        if (hSquared < 0) hSquared = 0;
        var h = Math.Sqrt(hSquared);

        var basePoint = first.Center.Position + delta * (a / distance);
        var perpendicular = new Vector(-delta.Y / distance, delta.X / distance);

        yield return basePoint + perpendicular * h;
        if (h > 1e-9) yield return basePoint - perpendicular * h;
    }
}

/// <summary>
/// 对象与点之间的投影/附着运算。
///
/// <para>参数约定：线段与向量为 t∈[0,1]（起点 0、终点 1），射线为 t≥0；
/// 圆与椭圆为以圆心为中心、沿 +x 轴为 0 的极角（弧度）。
/// 吸附引擎与画布的"附着点跟随"共用这里的定义，避免两边各写一套。</para>
/// </summary>
public static class GeoAttachment2D
{
    /// <summary>该吸附类型是否可以建立"附着"关系。</summary>
    public static bool IsAttachable(GeoSnapKind kind) => kind is
        GeoSnapKind.Midpoint or GeoSnapKind.OnSegment or GeoSnapKind.OnRay
        or GeoSnapKind.OnVector or GeoSnapKind.OnCircle or GeoSnapKind.OnEllipse;

    /// <summary>求光标到对象的最近点、对应参数与距离。</summary>
    public static bool TryGetProximity(
        GeoObject obj, Point point, out Point closest, out double parameter, out double distance)
    {
        closest = default;
        parameter = 0;
        distance = double.PositiveInfinity;

        switch (obj)
        {
            case GeoSegment segment:
                return TryClosestOnLine(point, segment.Start.Position, segment.End.Position, 0, 1,
                    out closest, out parameter, out distance);

            case GeoVector vector:
                return TryClosestOnLine(point, vector.Start.Position, vector.End.Position, 0, 1,
                    out closest, out parameter, out distance);

            case GeoRay ray:
                return TryClosestOnLine(point, ray.Start.Position, ray.End.Position, 0, double.PositiveInfinity,
                    out closest, out parameter, out distance);

            case GeoCircle circle:
            {
                var radius = circle.Radius;
                if (radius < 1e-6) return false;

                var center = circle.Center.Position;
                var delta = point - center;
                var length = delta.Length;
                if (length < 1e-9) return false;

                parameter = Math.Atan2(delta.Y, delta.X);
                closest = center + new Vector(Math.Cos(parameter), Math.Sin(parameter)) * radius;
                distance = Math.Abs(length - radius);
                return true;
            }

            case GeoEllipse ellipse:
            {
                var rx = ellipse.RadiusX;
                var ry = ellipse.RadiusY;
                if (rx < 1e-6 || ry < 1e-6) return false;

                var center = ellipse.Center.Position;
                parameter = Math.Atan2((point.Y - center.Y) / ry, (point.X - center.X) / rx);
                closest = new Point(
                    center.X + rx * Math.Cos(parameter),
                    center.Y + ry * Math.Sin(parameter));
                distance = (point - closest).Length;
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>按参数求对象上的点；参数对线段/向量/射线做范围钳制。</summary>
    public static Point ComputePosition(GeoObject obj, double parameter)
    {
        switch (obj)
        {
            case GeoSegment segment:
                return Lerp(segment.Start.Position, segment.End.Position, parameter, 0, 1);
            case GeoVector vector:
                return Lerp(vector.Start.Position, vector.End.Position, parameter, 0, 1);
            case GeoRay ray:
                return Lerp(ray.Start.Position, ray.End.Position, parameter, 0, double.PositiveInfinity);
            case GeoCircle circle:
            {
                var center = circle.Center.Position;
                return center + new Vector(Math.Cos(parameter), Math.Sin(parameter)) * circle.Radius;
            }
            case GeoEllipse ellipse:
            {
                var center = ellipse.Center.Position;
                return new Point(
                    center.X + ellipse.RadiusX * Math.Cos(parameter),
                    center.Y + ellipse.RadiusY * Math.Sin(parameter));
            }
            default:
                return default;
        }
    }

    /// <summary>按 Id 找到附着目标；找不到（对象已删除）时返回 null。</summary>
    public static GeoObject? FindTarget(IReadOnlyList<GeoObject> objects, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;

        foreach (var obj in objects)
        {
            if (obj.Id == id) return obj;
        }
        return null;
    }

    /// <summary>
    /// 重新计算所有附着点的位置。
    ///
    /// <para>在端点/圆心/半轴点被拖动、线段或圆整体平移之后调用：
    /// 附着点保存的是参数而不是坐标，因此能自动跟着对象走，
    /// 不会出现"拖动图形后吸附点留在原地"的断裂。</para>
    ///
    /// <para>目标对象已被删除的附着点会退化为普通自由点，避免留下悬空引用。</para>
    /// </summary>
    public static void RefreshAttachedPoints(IReadOnlyList<GeoObject> objects)
    {
        if (objects == null || objects.Count == 0) return;

        Dictionary<string, GeoObject>? lookup = null;

        foreach (var obj in objects)
        {
            if (obj is not GeoPoint point || !point.IsInterpolated) continue;

            lookup ??= BuildLookup(objects);

            if (point.AttachedObjectId != null
                && lookup.TryGetValue(point.AttachedObjectId, out var target)
                && target is not GeoPoint)
            {
                point.Position = ComputePosition(target, point.AttachedParameter);
            }
            else
            {
                point.IsInterpolated = false;
                point.AttachedObjectId = null;
            }
        }
    }

    private static Dictionary<string, GeoObject> BuildLookup(IReadOnlyList<GeoObject> objects)
    {
        var lookup = new Dictionary<string, GeoObject>(objects.Count);
        foreach (var obj in objects)
            lookup[obj.Id] = obj;
        return lookup;
    }

    private static bool TryClosestOnLine(
        Point point, Point start, Point end, double minT, double maxT,
        out Point closest, out double parameter, out double distance)
    {
        var direction = end - start;
        var lengthSquared = direction.LengthSquared;

        if (lengthSquared < 1e-12)
        {
            closest = start;
            parameter = 0;
            distance = (point - start).Length;
            return true;
        }

        var t = (point - start).DotProduct(direction) / lengthSquared;
        t = Math.Clamp(t, minT, maxT);

        closest = start + direction * t;
        parameter = t;
        distance = (point - closest).Length;
        return true;
    }

    private static Point Lerp(Point start, Point end, double t, double minT, double maxT)
    {
        t = Math.Clamp(t, minT, maxT);
        return start + (end - start) * t;
    }
}
