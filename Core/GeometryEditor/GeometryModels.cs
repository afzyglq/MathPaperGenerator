using System.Text;
using System.Text.Json.Serialization;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 几何对象基类
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(GeoPoint), "point")]
[JsonDerivedType(typeof(GeoSegment), "segment")]
[JsonDerivedType(typeof(GeoCircle), "circle")]
[JsonDerivedType(typeof(GeoEllipse), "ellipse")]
[JsonDerivedType(typeof(GeoAngle), "angle")]
[JsonDerivedType(typeof(GeoPerpMark), "perp")]
[JsonDerivedType(typeof(GeoVector), "vector")]
[JsonDerivedType(typeof(GeoRay), "ray")]
[JsonDerivedType(typeof(GeoEqualMark), "eq")]
[JsonDerivedType(typeof(GeoParallelMark), "parmark")]
public abstract class GeoObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// 发射绘制图元（**唯一的渲染路径**，平台无关）。
    ///
    /// <para>对象只声明"要画什么、画在哪、什么颜色"，不接触任何绘制 API ——
    /// 这样同一份渲染逻辑才能在桌面（WPF）与手机（Avalonia/Skia）上共用。</para>
    ///
    /// <para>声明为抽象方法而不是空默认实现：漏实现会在编译期就暴露，
    /// 而不是在界面上表现为"这个对象莫名其妙画不出来"。</para>
    /// </summary>
    public abstract void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output);

    public virtual bool HitTest(Point p, double tolerance) => false;

    /// <summary>
    /// 2D 线型 → 内核线型（各对象发射图元时共用，避免各自写一份映射）。
    ///
    /// <para>迁移期两个枚举并存：模型侧的 <see cref="LineStyle"/> 随模型层一并迁入内核后可与之合并，
    /// 那时这个映射即可删除。</para>
    ///
    /// <para>用 <c>internal static</c> 而不是 <c>protected</c>：<see cref="FunctionDef"/> 与
    /// <see cref="CoordinateSystem"/> 是并列类型而非本类子类，但它们同样要发图元。</para>
    /// </summary>
    internal static GeoLineStyle2D MapStyle(LineStyle style) => style switch
    {
        LineStyle.Dashed => GeoLineStyle2D.Dashed,
        LineStyle.Dotted => GeoLineStyle2D.Dotted,
        _ => GeoLineStyle2D.Solid,
    };

    /// <summary>
    /// 判断对象是否完整、可安全渲染。
    /// 反序列化得到的对象可能缺少必要引用（如 GeoSegment 没有 Start/End），
    /// 直接渲染会抛 NullReferenceException；也可能是无法识别的类型。
    /// 因此加载工程/剪贴板数据时统一用它过滤。
    /// </summary>
    public static bool IsRenderable(GeoObject? obj) => obj switch
    {
        null => false,
        GeoPoint => true,
        GeoSegment s => s.Start != null && s.End != null,
        GeoCircle c => c.Center != null && c.RadiusPoint != null,
        GeoEllipse e => e.Center != null && e.RadiusXPoint != null && e.RadiusYPoint != null,
        GeoAngle a => a.Vertex != null && a.Point1 != null && a.Point2 != null,
        GeoPerpMark p => p.Vertex != null && p.Point1 != null && p.Point2 != null,
        GeoVector v => v.Start != null && v.End != null,
        GeoRay r => r.Start != null && r.End != null,
        GeoEqualMark m => m.Start != null && m.End != null,
        GeoParallelMark m => m.Start != null && m.End != null,
        _ => false,
    };
}

/// <summary>
/// 点 - 中高考数学中点大小为0（视觉上很小），圆心点稍大
/// </summary>
public class GeoPoint : GeoObject
{
    public Point Position { get; set; }
    public string Label { get; set; } = "";
    public LabelPosition LabelPos { get; set; } = LabelPosition.TopRight;
    public bool IsCircleCenter { get; set; }

    /// <summary>是否为吸附在其他对象上的附着点（拖动对象时保持吸附关系）。</summary>
    public bool IsInterpolated { get; set; }

    /// <summary>附着目标对象 Id（线段/射线/向量/圆/椭圆）。</summary>
    public string? AttachedObjectId { get; set; }

    /// <summary>
    /// 附着参数：线性对象为参数 t（线段/向量 0~1、射线 ≥0），圆/椭圆为中心角（弧度）。
    /// 存参数而不是坐标，对象移动/缩放后附着点才能跟着走。
    /// </summary>
    public double AttachedParameter { get; set; }

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoPoint() { }

    public GeoPoint(Point pos, string label = "", bool isCircleCenter = false)
    {
        Position = pos;
        Label = label;
        IsCircleCenter = isCircleCenter;
    }

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        // 半径是屏幕像素量：中高考数学里点标很小，圆心点稍大
        var radius = IsCircleCenter ? 2.5 : 1.5;
        var pos = ctx.ToScreen(Position.X, Position.Y);

        // 点本身 - 实心小圆（无描边：Thickness = 0 表示只填充）
        output.Add(new Ellipse2DPrimitive
        {
            Center = pos,
            RadiusX = radius,
            RadiusY = radius,
            Color = ctx.Foreground,
            Thickness = 0,
            FillColor = ctx.Foreground,
        });

        // 标签（由后端以矢量轮廓绘制，避免打印时嵌入字体）
        if (!string.IsNullOrEmpty(Label))
        {
            output.Add(new Label2DPrimitive
            {
                Text = Label,
                Anchor = pos,
                Placement = LabelPos switch
                {
                    LabelPosition.TopLeft => GeoLabelPlacement.TopLeft,
                    LabelPosition.TopRight => GeoLabelPlacement.TopRight,
                    LabelPosition.BottomLeft => GeoLabelPlacement.BottomLeft,
                    LabelPosition.BottomRight => GeoLabelPlacement.BottomRight,
                    LabelPosition.Left => GeoLabelPlacement.Left,
                    LabelPosition.Right => GeoLabelPlacement.Right,
                    _ => GeoLabelPlacement.TopRight,
                },
                // 图元携带**最终**字号：内核按显示缩放补偿一次，后端直接用，避免两端各乘一次
                FontSize = ctx.ScaledFontSize(ctx.FontSize),
                Color = ctx.Foreground,
                OutlineGlyphs = true,
                Thickness = 0,
            });
        }
    }

    public override bool HitTest(Point p, double tolerance)
    {
        double r = Math.Max(tolerance, 8);
        return (p - Position).Length <= r;
    }

    // 标签偏移的计算已移到绘制后端（GeoPainter2D）：它需要文字的实际宽高，
    // 那属于平台的字体度量，不能留在内核里 —— 详见 GeoLabelPlacement 的说明。
}

public enum LabelPosition
{
    TopLeft, TopRight, BottomLeft, BottomRight, Right, Left
}

/// <summary>
/// 线段
/// </summary>
public class GeoSegment : GeoObject
{
    /// <summary>
    /// 线段的两个端点。
    ///
    /// <para><b>关于 <c>= null!</c></b>：这些点属性由 JSON 反序列化填充，而
    /// <c>System.Text.Json</c> 要求类型有无参构造函数，编译器因此无法确认"构造后即已赋值"。
    /// 运行期的完整性由 <see cref="GeoObject.IsRenderable"/> 把关——加载工程、读取剪贴板、
    /// 脚本导入等**所有外部来源**都会先过滤掉引用残缺的对象，
    /// 所以这里用 null 包容运算符标注该不变式，而不是把类型改成可空：
    /// 改成可空会迫使全部使用点补空判断，改动面与回归风险都远大于收益。
    /// 也**不能**改成默认构造一个 (0,0) 点——那会让 IsRenderable 误判为完整，
    /// 从而渲染出多余的图形（行为变更）。</para>
    /// </summary>
    public GeoPoint Start { get; set; } = null!;   // 同 GeoSegment：由反序列化填充，完整性由 IsRenderable 把关 = null!;
    public GeoPoint End { get; set; } = null!;     // 同 GeoSegment = null!;
    public bool IsPerpendicular { get; set; }
    public bool IsParallel { get; set; }
    public string? BaseSegmentId { get; set; } // 垂线/平行线所基于的线段
    /// <summary>线段线型：实线/虚线/点线</summary>
    public LineStyle Style { get; set; } = LineStyle.Solid;

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoSegment() { }

    public GeoSegment(GeoPoint start, GeoPoint end)
    {
        Start = start;
        End = end;
    }

    public double Length => (End.Position - Start.Position).Length;
    public Vector Direction => (End.Position - Start.Position);

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        output.Add(new Polyline2DPrimitive
        {
            Points = new[]
            {
                ctx.ToScreen(Start.Position.X, Start.Position.Y),
                ctx.ToScreen(End.Position.X, End.Position.Y),
            },
            Color = ctx.Foreground,
            Thickness = ctx.ScaledThickness(1.2),
            Style = MapStyle(Style),
        });
    }

    public override bool HitTest(Point p, double tolerance)
    {
        return DistanceToSegment(p, Start.Position, End.Position) <= Math.Max(tolerance, 5);
    }

    public static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        var ap = p - a;
        double t = ap.DotProduct(ab) / ab.LengthSquared;
        t = Math.Clamp(t, 0, 1);
        var closest = a + t * ab;
        return (p - closest).Length;
    }
}

/// <summary>
/// 圆
/// </summary>
public class GeoCircle : GeoObject
{
    public GeoPoint Center { get; set; } = null!;  // 同 GeoSegment
    public GeoPoint RadiusPoint { get; set; } = null!;  // 同 GeoSegment
    public string Label { get; set; } = "";
    /// <summary>线段线型：实线/虚线/点线</summary>
    public LineStyle Style { get; set; } = LineStyle.Solid;

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoCircle() { }

    public GeoCircle(GeoPoint center, GeoPoint radiusPoint)
    {
        Center = center;
        RadiusPoint = radiusPoint;
        center.IsCircleCenter = true;
    }

    public double Radius => (RadiusPoint.Position - Center.Position).Length;

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        output.Add(new Ellipse2DPrimitive
        {
            Center = ctx.ToScreen(Center.Position.X, Center.Position.Y),
            RadiusX = ctx.ToScreenLength(Center.Position.X, Center.Position.Y, Radius),
            RadiusY = ctx.ToScreenLength(Center.Position.X, Center.Position.Y, Radius, alongX: false),
            Color = ctx.Foreground,
            Thickness = ctx.ScaledThickness(1.2),
            Style = MapStyle(Style),
        });
    }

    public override bool HitTest(Point p, double tolerance)
    {
        double dist = (p - Center.Position).Length;
        return Math.Abs(dist - Radius) <= Math.Max(tolerance, 6);
    }
}

/// <summary>
/// 椭圆 — 由圆心、X方向半轴点、Y方向半轴点定义。
/// 数学坐标下半轴长度 = 半轴点与圆心的距离。
/// 渲染时通过坐标系的 Scale 等比缩放。
/// </summary>
public class GeoEllipse : GeoObject
{
    public GeoPoint Center { get; set; } = null!;  // 同 GeoSegment
    /// <summary>X方向半轴端点（决定 rx）</summary>
    public GeoPoint RadiusXPoint { get; set; } = null!;  // 同 GeoSegment
    /// <summary>Y方向半轴端点（决定 ry）</summary>
    public GeoPoint RadiusYPoint { get; set; } = null!;  // 同 GeoSegment
    public string Label { get; set; } = "";
    /// <summary>线段线型：实线/虚线/点线</summary>
    public LineStyle Style { get; set; } = LineStyle.Solid;

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoEllipse() { }

    public GeoEllipse(GeoPoint center, GeoPoint radiusXPoint, GeoPoint radiusYPoint)
    {
        Center = center;
        RadiusXPoint = radiusXPoint;
        RadiusYPoint = radiusYPoint;
        center.IsCircleCenter = true;
    }

    /// <summary>X方向半轴长度（数学坐标）</summary>
    public double RadiusX => Math.Abs(RadiusXPoint.Position.X - Center.Position.X);
    /// <summary>Y方向半轴长度（数学坐标）</summary>
    public double RadiusY => Math.Abs(RadiusYPoint.Position.Y - Center.Position.Y);

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var rx = ctx.ToScreenLength(Center.Position.X, Center.Position.Y, RadiusX);
        var ry = ctx.ToScreenLength(Center.Position.X, Center.Position.Y, RadiusY, alongX: false);

        // 半轴小于 1 像素时退化为一条线，这里抬到 1 以保证仍然可见（与迁移前一致）
        if (rx < 1) rx = 1;
        if (ry < 1) ry = 1;

        output.Add(new Ellipse2DPrimitive
        {
            Center = ctx.ToScreen(Center.Position.X, Center.Position.Y),
            RadiusX = rx,
            RadiusY = ry,
            Color = ctx.Foreground,
            Thickness = ctx.ScaledThickness(1.2),
            Style = MapStyle(Style),
        });
    }

    public override bool HitTest(Point p, double tolerance)
    {
        // 椭圆方程：(dx/rx)^2 + (dy/ry)^2 = 1
        double dx = p.X - Center.Position.X;
        double dy = p.Y - Center.Position.Y;
        double rx = RadiusX;
        double ry = RadiusY;
        if (rx < 0.01 || ry < 0.01) return false;
        double val = (dx * dx) / (rx * rx) + (dy * dy) / (ry * ry);
        // 允许一定误差
        return Math.Abs(val - 1.0) < 0.15;
    }
}

/// <summary>
/// 角度标注（角弧 + 文本）
/// </summary>
public class GeoAngle : GeoObject
{
    public GeoPoint Vertex { get; set; } = null!;  // 同 GeoSegment
    public GeoPoint Point1 { get; set; } = null!;  // 同 GeoSegment
    public GeoPoint Point2 { get; set; } = null!;  // 同 GeoSegment
    public string Text { get; set; } = "";
    public bool IsAngleValue { get; set; } // true=角度值(如89°), false=角标(如∠1)
    public Point LabelOffset { get; set; } = new Point(0, 0);

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoAngle() { }

    public GeoAngle(GeoPoint vertex, GeoPoint p1, GeoPoint p2, string text, bool isAngleValue)
    {
        Vertex = vertex;
        Point1 = p1;
        Point2 = p2;
        Text = text;
        IsAngleValue = isAngleValue;
    }

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var v = ctx.ToScreen(Vertex.Position.X, Vertex.Position.Y);
        var p1Pos = ctx.ToScreen(Point1.Position.X, Point1.Position.Y);
        var p2Pos = ctx.ToScreen(Point2.Position.X, Point2.Position.Y);
        var d1 = p1Pos - v;
        var d2 = p2Pos - v;

        double len1 = d1.Length;
        double len2 = d2.Length;
        if (len1 < 1 || len2 < 1) return;

        double a1 = Math.Atan2(d1.Y, d1.X);
        double a2 = Math.Atan2(d2.Y, d2.X);

        // 角弧半径
        double arcRadius = Math.Min(len1, len2) * 0.3;
        arcRadius = Math.Min(arcRadius, 25);
        arcRadius = Math.Max(arcRadius, 10);

        // 确定弧的起止角度（画小弧）
        double diff = a2 - a1;
        while (diff > Math.PI) diff -= 2 * Math.PI;
        while (diff < -Math.PI) diff += 2 * Math.PI;

        double startAngle = a1;
        double sweepAngle = diff;

        // 角弧离散成折线（20 段，与迁移前的离散密度一致）
        const int arcSteps = 20;
        var arcPoints = new List<Point>(arcSteps + 1);

        for (var i = 0; i <= arcSteps; i++)
        {
            var angle = startAngle + sweepAngle * i / arcSteps;
            arcPoints.Add(new Point(
                v.X + arcRadius * Math.Cos(angle),
                v.Y + arcRadius * Math.Sin(angle)));
        }

        output.Add(new Polyline2DPrimitive
        {
            Points = arcPoints.ToArray(),
            Color = ctx.Foreground,
            Thickness = ctx.ScaledThickness(1.0),
        });

        // 标注文本：居中于弧的角平分线方向外侧
        if (!string.IsNullOrEmpty(Text))
        {
            double midAngle = startAngle + sweepAngle / 2;
            double labelDist = arcRadius + 12;

            output.Add(new Label2DPrimitive
            {
                Text = Text,
                Anchor = new Point(
                    v.X + labelDist * Math.Cos(midAngle) + LabelOffset.X,
                    v.Y + labelDist * Math.Sin(midAngle) + LabelOffset.Y),
                Placement = GeoLabelPlacement.Center,
                FontSize = ctx.ScaledFontSize(ctx.FontSize),
                Color = ctx.Foreground,
                OutlineGlyphs = true,
                Thickness = 0,
            });
        }
    }

    public override bool HitTest(Point p, double tolerance)
    {
        // 文本区域hittest
        var v = Vertex.Position;
        var d1 = Point1.Position - v;
        var d2 = Point2.Position - v;
        double a1 = Math.Atan2(d1.Y, d1.X);
        double a2 = Math.Atan2(d2.Y, d2.X);
        double diff = a2 - a1;
        while (diff > Math.PI) diff -= 2 * Math.PI;
        while (diff < -Math.PI) diff += 2 * Math.PI;

        double midAngle = a1 + diff / 2;
        double arcRadius = Math.Min(d1.Length, d2.Length) * 0.3;
        arcRadius = Math.Clamp(arcRadius, 10, 25);
        double labelDist = arcRadius + 12;
        Point labelPos = v + labelDist * new Vector(Math.Cos(midAngle), Math.Sin(midAngle));
        labelPos = new Point(labelPos.X + LabelOffset.X, labelPos.Y + LabelOffset.Y);

        return (p - labelPos).Length <= Math.Max(tolerance, 15);
    }
}

/// <summary>
/// 垂直符号标注
/// </summary>
public class GeoPerpMark : GeoObject
{
    public GeoPoint Vertex { get; set; } = null!;  // 同 GeoSegment
    public GeoPoint Point1 { get; set; } = null!;  // 同 GeoSegment
    public GeoPoint Point2 { get; set; } = null!;  // 同 GeoSegment

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoPerpMark() { }

    public GeoPerpMark(GeoPoint vertex, GeoPoint p1, GeoPoint p2)
    {
        Vertex = vertex;
        Point1 = p1;
        Point2 = p2;
    }

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var v = ctx.ToScreen(Vertex.Position.X, Vertex.Position.Y);
        var p1Pos = ctx.ToScreen(Point1.Position.X, Point1.Position.Y);
        var p2Pos = ctx.ToScreen(Point2.Position.X, Point2.Position.Y);

        var d1 = p1Pos - v;
        var d2 = p2Pos - v;

        // 长度为 0 的方向向量无法归一化（点重合时会出现），跳过而不是画出一个乱跳的符号
        if (d1.LengthSquared < double.Epsilon || d2.LengthSquared < double.Epsilon) return;

        d1.Normalize();
        d2.Normalize();

        const double size = 8;

        // 直角小方块：两条边折成一条 3 点折线（与迁移前两段线段的画法等效）
        output.Add(new Polyline2DPrimitive
        {
            Points = new[]
            {
                new Point(v.X + d1.X * size, v.Y + d1.Y * size),
                new Point(v.X + (d1.X + d2.X) * size, v.Y + (d1.Y + d2.Y) * size),
                new Point(v.X + d2.X * size, v.Y + d2.Y * size),
            },
            Color = ctx.Foreground,
            Thickness = ctx.ScaledThickness(1.2),
        });
    }

    public override bool HitTest(Point p, double tolerance)
    {
        var v = Vertex.Position;
        return (p - v).Length <= Math.Max(tolerance, 15);
    }
}

/// <summary>
/// 向量：带箭头的有向线段，从 Start 指向 End
/// </summary>
public class GeoVector : GeoObject
{
    public GeoPoint Start { get; set; } = null!;   // 同 GeoSegment：由反序列化填充，完整性由 IsRenderable 把关
    public GeoPoint End { get; set; } = null!;     // 同 GeoSegment
    public string Label { get; set; } = "";
    public LineStyle Style { get; set; } = LineStyle.Solid;

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoVector() { }

    public GeoVector(GeoPoint start, GeoPoint end)
    {
        Start = start;
        End = end;
    }

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var start = ctx.ToScreen(Start.Position.X, Start.Position.Y);
        var end = ctx.ToScreen(End.Position.X, End.Position.Y);

        var thickness = ctx.ScaledThickness(1.4);
        var style = MapStyle(Style);

        output.Add(new Polyline2DPrimitive
        {
            Points = new[] { start, end },
            Color = ctx.Foreground,
            Thickness = thickness,
            Style = style,
        });

        // 箭头位于终点
        GeoArrowHelper.CollectArrowhead(output, start, end, ctx.Foreground, thickness, style, 9);

        // 标签（默认位于向量上方中点）
        if (!string.IsNullOrEmpty(Label))
        {
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);

            if (length > 0.001)
            {
                var ux = dx / length;
                var uy = dy / length;

                output.Add(new Label2DPrimitive
                {
                    Text = Label,
                    Anchor = new Point(
                        (start.X + end.X) / 2 - uy * 10,
                        (start.Y + end.Y) / 2 + ux * 10),
                    Placement = GeoLabelPlacement.Center,
                    FontSize = ctx.ScaledFontSize(ctx.FontSize),
                    Color = ctx.Foreground,
                    OutlineGlyphs = true,
                    Thickness = 0,
                });
            }
        }
    }

    public override bool HitTest(Point p, double tolerance)
    {
        return GeoSegment.DistanceToSegment(p, Start.Position, End.Position) <= Math.Max(tolerance, 5);
    }
}

/// <summary>
/// 射线：从 Start 出发经过 End，延伸到坐标范围边界，末端带箭头
/// </summary>
public class GeoRay : GeoObject
{
    public GeoPoint Start { get; set; } = null!;   // 同 GeoSegment：由反序列化填充，完整性由 IsRenderable 把关
    public GeoPoint End { get; set; } = null!;     // 同 GeoSegment
    public LineStyle Style { get; set; } = LineStyle.Solid;

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoRay() { }

    public GeoRay(GeoPoint start, GeoPoint end)
    {
        Start = start;
        End = end;
    }

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var start = ctx.ToScreen(Start.Position.X, Start.Position.Y);
        var end = ctx.ToScreen(End.Position.X, End.Position.Y);

        // 沿方向延伸：延伸到画布边界
        var dirX = end.X - start.X;
        var dirY = end.Y - start.Y;
        var dirLength = Math.Sqrt(dirX * dirX + dirY * dirY);
        if (dirLength < 0.001) return;

        double w = ctx.Viewport.Width > 0 ? ctx.Viewport.Width : 800;
        double h = ctx.Viewport.Height > 0 ? ctx.Viewport.Height : 600;

        // 计算延伸到画布边界的参数 t（取最大值）
        double tMax = double.MaxValue;

        if (Math.Abs(dirX) > 1e-9)
        {
            double tx = (dirX > 0 ? w - start.X : -start.X) / dirX;
            if (tx > 0) tMax = Math.Min(tMax, tx);
        }

        if (Math.Abs(dirY) > 1e-9)
        {
            double ty = (dirY > 0 ? h - start.Y : -start.Y) / dirY;
            if (ty > 0) tMax = Math.Min(tMax, ty);
        }

        if (tMax == double.MaxValue) tMax = 1;

        var farEnd = new Point(start.X + tMax * dirX, start.Y + tMax * dirY);

        var thickness = ctx.ScaledThickness(1.2);
        var style = MapStyle(Style);

        output.Add(new Polyline2DPrimitive
        {
            Points = new[] { start, farEnd },
            Color = ctx.Foreground,
            Thickness = thickness,
            Style = style,
        });

        GeoArrowHelper.CollectArrowhead(output, start, farEnd, ctx.Foreground, thickness, style, 9);
    }

    public override bool HitTest(Point p, double tolerance)
    {
        // 判断点是否在射线方向上
        var s = Start.Position;
        var dir = End.Position - s;
        if (dir.Length < 0.001) return false;
        var sp = p - s;
        double dot = sp.DotProduct(dir);
        if (dot < 0) return false; // 在起点的反方向
        double proj = dot / dir.Length;
        var closest = s + (proj / dir.Length) * dir;
        return (p - closest).Length <= Math.Max(tolerance, 5);
    }
}

/// <summary>
/// 相等标记：在线段中点处绘制 1~3 道短横线（垂直于线段），表示等长
/// </summary>
public class GeoEqualMark : GeoObject
{
    public GeoPoint Start { get; set; } = null!;   // 同 GeoSegment：由反序列化填充，完整性由 IsRenderable 把关
    public GeoPoint End { get; set; } = null!;     // 同 GeoSegment
    /// <summary>标记道数：1=单道, 2=双道, 3=三道</summary>
    public int Count { get; set; } = 1;

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoEqualMark() { }

    public GeoEqualMark(GeoPoint start, GeoPoint end, int count = 1)
    {
        Start = start;
        End = end;
        Count = Math.Clamp(count, 1, 3);
    }

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var s = ctx.ToScreen(Start.Position.X, Start.Position.Y);
        var e = ctx.ToScreen(End.Position.X, End.Position.Y);

        var dx = e.X - s.X;
        var dy = e.Y - s.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001) return;

        var ux = dx / length;          // 单位方向
        var uy = dy / length;
        var px = -uy;                  // 单位法向（刻度垂直于线段）
        var py = ux;

        var midX = (s.X + e.X) / 2;
        var midY = (s.Y + e.Y) / 2;
        var thickness = ctx.ScaledThickness(1.2);

        const double tickLen = 7;
        const double gap = 3.5;

        if (Count == 1)
        {
            output.Add(CreateTick(midX, midY));
        }
        else
        {
            // 多道：沿线段方向均匀分布
            var offset = (Count - 1) * gap / 2;

            for (var i = 0; i < Count; i++)
            {
                var center = -offset + i * gap;
                output.Add(CreateTick(midX + ux * center, midY + uy * center));
            }
        }

        // 一道刻度 = 垂直于线段的一小段
        Polyline2DPrimitive CreateTick(double cx, double cy) => new()
        {
            Points = new[]
            {
                new Point(cx + px * tickLen, cy + py * tickLen),
                new Point(cx - px * tickLen, cy - py * tickLen),
            },
            Color = ctx.Foreground,
            Thickness = thickness,
        };
    }

    public override bool HitTest(Point p, double tolerance)
    {
        var mid = new Point((Start.Position.X + End.Position.X) / 2,
                            (Start.Position.Y + End.Position.Y) / 2);
        return (p - mid).Length <= Math.Max(tolerance, 12);
    }
}

/// <summary>
/// 平行符号：在线段中点处绘制 1~2 个箭头形符号，表示平行
/// </summary>
public class GeoParallelMark : GeoObject
{
    public GeoPoint Start { get; set; } = null!;   // 同 GeoSegment：由反序列化填充，完整性由 IsRenderable 把关
    public GeoPoint End { get; set; } = null!;     // 同 GeoSegment
    /// <summary>箭头数量：1=单箭头, 2=双箭头(默认)</summary>
    public int Count { get; set; } = 1;

    /// <summary>无参构造函数（JSON 反序列化用）</summary>
    public GeoParallelMark() { }

    public GeoParallelMark(GeoPoint start, GeoPoint end, int count = 1)
    {
        Start = start;
        End = end;
        Count = Math.Clamp(count, 1, 2);
    }

    public override void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var s = ctx.ToScreen(Start.Position.X, Start.Position.Y);
        var e = ctx.ToScreen(End.Position.X, End.Position.Y);

        var dx = e.X - s.X;
        var dy = e.Y - s.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001) return;

        var ux = dx / length;
        var uy = dy / length;
        var px = -uy;
        var py = ux;

        var midX = (s.X + e.X) / 2;
        var midY = (s.Y + e.Y) / 2;
        var thickness = ctx.ScaledThickness(1.2);

        // ">" 形符号，开口朝向起点方向
        const double size = 6;
        const double gap = 4;

        var n = Count;
        var startOffset = -(n - 1) * gap / 2;

        for (var i = 0; i < n; i++)
        {
            var offset = startOffset + i * gap;
            var cx = midX + ux * offset;
            var cy = midY + uy * offset;

            // 三个点：尖端朝向 +方向（与迁移前的两段线段等效，合成一条折线）
            output.Add(new Polyline2DPrimitive
            {
                Points = new[]
                {
                    new Point(cx - ux * size + px * size, cy - uy * size + py * size),
                    new Point(cx + ux * size, cy + uy * size),
                    new Point(cx - ux * size - px * size, cy - uy * size - py * size),
                },
                Color = ctx.Foreground,
                Thickness = thickness,
            });
        }
    }

    public override bool HitTest(Point p, double tolerance)
    {
        var mid = new Point((Start.Position.X + End.Position.X) / 2,
                            (Start.Position.Y + End.Position.Y) / 2);
        return (p - mid).Length <= Math.Max(tolerance, 12);
    }
}

/// <summary>
/// 绘制箭头（共享辅助方法）
/// </summary>
public static class GeoArrowHelper
{
    /// <summary>
    /// 把箭头（两条短斜线）加入图元列表。
    ///
    /// <para>与 <see cref="DrawArrowhead"/> 是同一几何的两条路径：后者是迁移前的直接绘制，
    /// 前者供已图元化的对象使用。两者数值完全一致（箭头长 8、张角系数 0.45）。</para>
    /// </summary>
    public static void CollectArrowhead(ICollection<GeoPrimitive2D> output, Point from, Point to,
        Color color, double thickness, GeoLineStyle2D style, double size = 8, double spread = 0.45)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001) return;

        var ux = dx / length;
        var uy = dy / length;
        var px = -uy;   // 单位法向
        var py = ux;

        var p1 = new Point(to.X - ux * size + px * size * spread, to.Y - uy * size + py * size * spread);
        var p2 = new Point(to.X - ux * size - px * size * spread, to.Y - uy * size - py * size * spread);

        output.Add(new Polyline2DPrimitive
        {
            Points = new[] { to, p1 },
            Color = color,
            Thickness = thickness,
            Style = style,
        });

        output.Add(new Polyline2DPrimitive
        {
            Points = new[] { p2, to },
            Color = color,
            Thickness = thickness,
            Style = style,
        });
    }

}

/// <summary>
/// 坐标系设置
/// </summary>
public class CoordinateSystem
{
    public bool Enabled { get; set; } = false;
    public Point Origin { get; set; } = new Point(300, 250);

    private double _scale = 40;

    /// <summary>
    /// 每单位像素。赋值时做合法性校验：NaN/Infinity/非正数会让坐标变换、
    /// 刻度计算与自动适配全部失真，这里统一回退为 1。
    /// </summary>
    public double Scale
    {
        get => _scale;
        set => _scale = (double.IsFinite(value) && value > 0) ? value : 1;
    }

    public bool ShowAllTicks { get; set; } = false;
    public bool ShowTickLabels { get; set; } = false;
    public List<double> CustomXTicks { get; set; } = new();
    public List<double> CustomYTicks { get; set; } = new();
    public double XMin { get; set; } = -10;
    public double XMax { get; set; } = 10;
    public double YMin { get; set; } = -7;
    public double YMax { get; set; } = 7;
    private double _tickInterval = 1;

    /// <summary>
    /// 刻度/网格间隔。必须为正数：若为 0 或负数，绘制循环的
    /// "x += TickInterval" 将永不结束，导致界面永久卡死，因此赋值时强制回退为 1。
    /// </summary>
    public double TickInterval
    {
        get => _tickInterval;
        set => _tickInterval = (double.IsFinite(value) && value > 0) ? value : 1;
    }

    public bool ShowGrid { get; set; } = false;
    public bool AutoFit { get; set; } = true; // 自动适配画布大小

    /// <summary>
    /// 复制一份坐标系设置。
    ///
    /// <para><b>为什么渲染方必须用副本</b>：渲染几何图时若 <see cref="AutoFit"/> 为 true，
    /// 会调用 <see cref="AutoFitToCanvas"/> 改写 <see cref="Origin"/> 与 <see cref="Scale"/>。
    /// 如果直接把工程数据／脚本解析结果里的坐标系交给渲染，导出、重绘就会**污染已保存的几何数据**
    /// （此前 <c>GeometryCanvas.RenderEditData</c> 与 <c>DocScriptParser</c> 都是直接共享同一个对象）。</para>
    /// </summary>
    public CoordinateSystem Clone()
    {
        return new CoordinateSystem
        {
            Enabled = Enabled,
            Origin = Origin,
            Scale = Scale,
            ShowAllTicks = ShowAllTicks,
            ShowTickLabels = ShowTickLabels,
            // 刻度列表必须复制为新列表：共享引用会让调用方的后续修改串到这边
            CustomXTicks = new List<double>(CustomXTicks ?? new List<double>()),
            CustomYTicks = new List<double>(CustomYTicks ?? new List<double>()),
            XMin = XMin,
            XMax = XMax,
            YMin = YMin,
            YMax = YMax,
            TickInterval = TickInterval,
            ShowGrid = ShowGrid,
            AutoFit = AutoFit,
        };
    }

    /// <summary>
    /// 根据画布大小自动计算原点位置和比例，使所有范围可见
    /// </summary>
    public void AutoFitToCanvas(double canvasWidth, double canvasHeight, double padding = 40)
    {
        double availW = canvasWidth - padding * 2;
        double availH = canvasHeight - padding * 2;
        double rangeX = XMax - XMin;
        double rangeY = YMax - YMin;
        if (rangeX <= 0) rangeX = 20;
        if (rangeY <= 0) rangeY = 14;

        // 计算让范围适配画布的比例
        double scaleX = availW / rangeX;
        double scaleY = availH / rangeY;
        double newScale = Math.Min(scaleX, scaleY);
        newScale = Math.Max(newScale, 5); // 最小比例
        Scale = newScale;

        // 原点放在范围的中心对应屏幕中心
        double mathCenterX = (XMin + XMax) / 2;
        double mathCenterY = (YMin + YMax) / 2;
        Origin = new Point(
            canvasWidth / 2 - mathCenterX * Scale,
            canvasHeight / 2 + mathCenterY * Scale);
    }

    public Point ToScreen(double mathX, double mathY)
    {
        return new Point(
            Origin.X + mathX * Scale,
            Origin.Y - mathY * Scale);
    }

    public (double x, double y) ToMath(Point screen)
    {
        return ((screen.X - Origin.X) / Scale, (Origin.Y - screen.Y) / Scale);
    }

    public void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        if (!Enabled) return;

        var foreground = ctx.Foreground;
        var thickness = ctx.ScaledThickness(1.0);

        // 网格：刻意**不**随内容缩放（与迁移前一致——网格是背景，放大导出时保持细线）
        if (ShowGrid)
        {
            var gridColor = Color.FromArgb(0x60, 0x99, 0x99, 0x99);
            const double gridThickness = 0.5;

            foreach (var x in BuildTicks(XMin, XMax, CustomXTicks, showAll: true, TickInterval))
                output.Add(Line(ToScreen(x, YMax), ToScreen(x, YMin), gridColor, gridThickness));

            foreach (var y in BuildTicks(YMin, YMax, CustomYTicks, showAll: true, TickInterval))
                output.Add(Line(ToScreen(XMin, y), ToScreen(XMax, y), gridColor, gridThickness));
        }

        // X 轴（含箭头与字母 x）
        const double axisExtent = 20; // 箭头延伸
        var xAxisEnd = ToScreen(XMax + axisExtent / Scale, 0);
        output.Add(Line(ToScreen(XMin, 0), xAxisEnd, foreground, thickness));
        GeoArrowHelper.CollectArrowhead(output, P(ToScreen(XMax, 0)), P(xAxisEnd),
            foreground, thickness, GeoLineStyle2D.Solid, 7, 0.4);

        // 字母 x：右对齐 + 垂直居中（Right 预设的 +6 再左移 2 = 原来的 +4）
        output.Add(Label("x", xAxisEnd, GeoLabelPlacement.Right, new Vector(-2, 0)));

        // Y 轴（含箭头与字母 y）
        var yAxisEnd = ToScreen(0, YMax + axisExtent / Scale);
        output.Add(Line(ToScreen(0, YMin), yAxisEnd, foreground, thickness));
        GeoArrowHelper.CollectArrowhead(output, P(ToScreen(0, YMax)), P(yAxisEnd),
            foreground, thickness, GeoLineStyle2D.Solid, 7, 0.4);

        output.Add(Label("y", yAxisEnd, GeoLabelPlacement.Above, default));

        // 原点 O：左下角（BottomLeft 预设的上边距为 2，再下移 2 = 原来的 +4）
        output.Add(Label("O", Origin, GeoLabelPlacement.BottomLeft, new Vector(0, 2)));

        // 刻度（x）
        if (ShowAllTicks || CustomXTicks.Count > 0)
        {
            foreach (var x in BuildTicks(XMin, XMax, CustomXTicks, ShowAllTicks, TickInterval))
            {
                if (Math.Abs(x) < 0.01) continue;

                var p = ToScreen(x, 0);
                output.Add(Line(new Point(p.X, p.Y - 3), new Point(p.X, p.Y + 3), foreground, thickness));

                if (ShowTickLabels)
                    output.Add(Label(x.ToString("G"), p, GeoLabelPlacement.Below, default, fontScale: 0.8));
            }
        }

        // 刻度（y）
        if (ShowAllTicks || CustomYTicks.Count > 0)
        {
            foreach (var y in BuildTicks(YMin, YMax, CustomYTicks, ShowAllTicks, TickInterval))
            {
                if (Math.Abs(y) < 0.01) continue;

                var p = ToScreen(0, y);
                output.Add(Line(new Point(p.X - 3, p.Y), new Point(p.X + 3, p.Y), foreground, thickness));

                if (ShowTickLabels)
                    // 左对齐（Left 预设的 -6 再右移 2 = 原来的 -4）
                    output.Add(Label(y.ToString("G"), p, GeoLabelPlacement.Left, new Vector(2, 0), fontScale: 0.8));
            }
        }

        // ===== 局部小工具：本类仍在桌面工程，坐标还是 WPF 类型，这里统一转成内核类型 =====
        static Point P(Point p) => new(p.X, p.Y);

        Polyline2DPrimitive Line(Point from, Point to, Color color, double lineThickness) => new()
        {
            Points = new[] { P(from), P(to) },
            Color = color,
            Thickness = lineThickness,
        };

        Label2DPrimitive Label(string text, Point anchor, GeoLabelPlacement placement,
            Vector offset, double fontScale = 1) => new()
        {
            Text = text,
            Anchor = P(anchor),
            Placement = placement,
            TextOffset = offset,
            FontSize = ctx.ScaledFontSize(ctx.FontSize * fontScale),
            Color = foreground,
            OutlineGlyphs = true,
            Thickness = 0,
        };
    }

    /// <summary>网格/刻度最多绘制的线条数，防止超大取值范围或非法间隔造成界面卡死/海量绘制。</summary>
    private const int MaxTickCount = 400;

    /// <summary>
    /// 安全地计算网格/刻度位置。
    ///
    /// 修复要点：
    ///  1. 原实现 `for (x = ...; x &lt;= XMax; x += TickInterval)` 在 TickInterval 为 0 时
    ///     会变成死循环，界面永久卡死；这里对非正/NaN 间隔统一回退为 1；
    ///  2. 原实现用 Enumerable.Range 一次性构造整个刻度列表，范围过大时（如 ±1000000）
    ///     会分配上百万元素并逐条绘制；这里限制总数并自动稀疏化；
    ///  3. 范围非法（NaN / max &lt;= min）时直接返回空，避免异常与无意义绘制。
    /// </summary>
    private static List<double> BuildTicks(double min, double max, IReadOnlyList<double> customTicks,
        bool showAll, double interval)
    {
        var result = new List<double>();
        if (double.IsNaN(min) || double.IsNaN(max) || max <= min) return result;

        if (!showAll)
        {
            // 仅使用自定义刻度，同样限制数量
            for (int i = 0; i < customTicks.Count && result.Count < MaxTickCount; i++)
            {
                double v = customTicks[i];
                if (double.IsFinite(v) && v > min && v < max) result.Add(v);
            }
            return result;
        }

        double step = (double.IsFinite(interval) && interval > 0) ? interval : 1;
        double span = max - min;

        // 刻度过多时自动放大步长（保证循环必然终止）
        double estimated = span / step;
        if (!double.IsFinite(estimated))
        {
            step = span / MaxTickCount;
        }
        else if (estimated > MaxTickCount)
        {
            step *= Math.Ceiling(estimated / MaxTickCount);
        }
        if (!double.IsFinite(step) || step <= 0)
            step = span / MaxTickCount;
        if (!double.IsFinite(step) || step <= 0)
            return result;

        double start = Math.Ceiling(min / step) * step;
        for (double v = start; v <= max && result.Count < MaxTickCount; v += step)
            result.Add(Math.Abs(v) < 1e-12 ? 0 : v);

        return result;
    }


}

/// <summary>
/// 线型枚举
/// </summary>
public enum LineStyle { Solid, Dashed, Dotted }

/// <summary>
/// 函数定义
/// 支持显函数（y=f(x)）和隐函数（F(x,y)=0）两种模式。
/// Equation 存储完整等式（如 "y=x^2" 或 "x^2+y^2=1"）；
/// Expression 保留向后兼容（旧数据只有 Expression，视为显函数表达式）。
/// </summary>
public class FunctionDef
{
    /// <summary>完整等式（如 y=x^2、x^2+y^2=1）。优先使用此字段。</summary>
    public string Equation { get; set; } = "";

    /// <summary>显函数表达式（旧版兼容，如 x^2）。Equation 为空时使用此字段。</summary>
    public string Expression { get; set; } = "";

    public double XMin { get; set; } = double.NegativeInfinity;
    public double XMax { get; set; } = double.PositiveInfinity;
    public LineStyle Style { get; set; } = LineStyle.Solid;
    public bool Visible { get; set; } = true;
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>是否为隐函数（等式中不以 y= 开头）</summary>
    public bool IsImplicit
    {
        get
        {
            var eq = GetEffectiveEquation();
            if (string.IsNullOrEmpty(eq)) return false;
            // 显函数形式：y=... 或 Y=...
            return !(eq.Length > 2 && (eq[0] == 'y' || eq[0] == 'Y') && eq[1] == '=');
        }
    }

    /// <summary>获取有效等式：优先 Equation，其次 Expression（旧数据）</summary>
    private string GetEffectiveEquation()
    {
        if (!string.IsNullOrEmpty(Equation)) return Equation.Trim();
        if (!string.IsNullOrEmpty(Expression)) return "y=" + Expression.Trim();
        return "";
    }

    /// <summary>显函数模式：在指定x处求函数值</summary>
    private double? EvaluateExplicit(double x)
    {
        try
        {
            var eq = GetEffectiveEquation();
            // 提取 y= 后面的表达式
            string expr = eq;
            if (eq.Length > 2 && (eq[0] == 'y' || eq[0] == 'Y') && eq[1] == '=')
                expr = eq[2..];
            return FunctionEvaluator.Evaluate(expr, x);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>隐函数模式：计算 F(x,y) = LHS - RHS 的值</summary>
    private double EvaluateImplicit(double x, double y)
    {
        try
        {
            var eq = GetEffectiveEquation();
            int eqIdx = eq.IndexOf('=');
            if (eqIdx < 0) return 0;
            string lhs = eq[..eqIdx];
            string rhs = eq[(eqIdx + 1)..];
            double lv = FunctionEvaluator.Evaluate(lhs, x, y);
            double rv = FunctionEvaluator.Evaluate(rhs, x, y);
            return lv - rv;
        }
        catch
        {
            return double.NaN;
        }
    }

    public void Collect(RenderContext2D ctx, ICollection<GeoPrimitive2D> output)
    {
        var eq = GetEffectiveEquation();
        if (!Visible || string.IsNullOrEmpty(eq)) return;

        // 采样范围与裁剪边界都来自坐标系的可见范围；没有它就无法正确绘制
        if (ctx.MathBounds is not { } bounds || !bounds.IsValid) return;

        // 裁剪到坐标系可见区域
        var effXMin = double.IsInfinity(XMin) ? bounds.MinX : Math.Max(XMin, bounds.MinX);
        var effXMax = double.IsInfinity(XMax) ? bounds.MaxX : Math.Min(XMax, bounds.MaxX);
        var effYMin = bounds.MinY;
        var effYMax = bounds.MaxY;

        var tl = ctx.MapMathToScreen(new Point(effXMin, effYMax));
        var br = ctx.MapMathToScreen(new Point(effXMax, effYMin));
        var clipX = Math.Min(tl.X, br.X);
        var clipY = Math.Min(tl.Y, br.Y);
        var clipW = Math.Abs(br.X - tl.X);
        var clipH = Math.Abs(br.Y - tl.Y);

        // 收集成**一个**路径图元再交给后端一次绘制：
        // 这样虚线作用于整条曲线，不会逐段重新起头（与迁移前一致）
        var path = new Path2DPrimitive
        {
            Color = ctx.Foreground,
            Thickness = ctx.ScaledThickness(1.5),
            Style = GeoObject.MapStyle(Style),
            Clip = new Rect2D(clipX, clipY, Math.Max(clipW, 1), Math.Max(clipH, 1)),
        };

        if (IsImplicit)
            CollectImplicitFigures(ctx, path, effXMin, effXMax, effYMin, effYMax);
        else
            CollectExplicitFigures(ctx, path, effXMin, effXMax, clipH);

        if (path.Figures.Count > 0) output.Add(path);
    }

    /// <summary>显函数采集：沿 x 轴采样，收集为路径图元中的连续折线</summary>

    /// <summary>显函数采集：沿 x 轴采样，收集为路径图元中的连续折线</summary>
    private void CollectExplicitFigures(RenderContext2D ctx, Path2DPrimitive path,
        double effXMin, double effXMax, double clipH)
    {
        double step = (effXMax - effXMin) / 500.0;
        if (step < 0.01) step = 0.01;

        var current = new List<Point>();

        for (double x = effXMin; x <= effXMax; x += step)
        {
            var y = EvaluateExplicit(x);
            if (y == null || double.IsNaN(y.Value) || double.IsInfinity(y.Value))
            {
                Flush();   // 断开曲线
                continue;
            }

            var sp = ctx.MapMathToScreen(new Point(x, y.Value));

            if (current.Count == 0)
            {
                current.Add(sp);
                continue;
            }

            // 判定基准与原实现一致：与**本段起点**的纵向距离
            var dy = Math.Abs(sp.Y - current[0].Y);

            if (dy < clipH)
            {
                current.Add(sp);
            }
            else
            {
                // 垂直跳跃过大，断开曲线避免跨过渐近线
                Flush();
                current.Add(sp);
            }
        }

        Flush();

        void Flush()
        {
            if (current.Count >= 2) path.AddFigure(current.ToArray());
            current = new List<Point>();
        }
    }

    /// <summary>隐函数采集：Marching Squares 算法追踪 F(x,y)=0 的等值线，收集为路径图元</summary>
    private void CollectImplicitFigures(RenderContext2D ctx, Path2DPrimitive path,
        double xMin, double xMax, double yMin, double yMax)
    {
        // 网格分辨率：x方向和y方向的网格数
        int gridW = 200;
        int gridH = 200;
        double dx = (xMax - xMin) / gridW;
        double dy = (yMax - yMin) / gridH;
        if (dx <= 0 || dy <= 0) return;

        // 预计算所有网格点的 F(x,y) 值
        var grid = new double[gridW + 1, gridH + 1];
        for (int i = 0; i <= gridW; i++)
        {
            double x = xMin + i * dx;
            for (int j = 0; j <= gridH; j++)
            {
                double y = yMin + j * dy;
                grid[i, j] = EvaluateImplicit(x, y);
            }
        }

        // 遍历每个网格单元，用 Marching Squares 提取等值线段
        for (int i = 0; i < gridW; i++)
        {
            for (int j = 0; j < gridH; j++)
            {
                // 四个角点的 F 值（数学坐标）
                double fx0y0 = grid[i, j];           // 左下 (i, j)
                double fx1y0 = grid[i + 1, j];       // 右下 (i+1, j)
                double fx0y1 = grid[i, j + 1];       // 左上 (i, j+1)
                double fx1y1 = grid[i + 1, j + 1];   // 右上 (i+1, j+1)

                // 跳过含 NaN 的单元
                if (double.IsNaN(fx0y0) || double.IsNaN(fx1y0) || double.IsNaN(fx0y1) || double.IsNaN(fx1y1))
                    continue;

                // 四个角点的数学坐标
                double x0 = xMin + i * dx;
                double x1 = x0 + dx;
                double y0 = yMin + j * dy;
                double y1 = y0 + dy;

                // 16种情况的类型码
                int code = 0;
                if (fx0y0 >= 0) code |= 1;
                if (fx1y0 >= 0) code |= 2;
                if (fx1y1 >= 0) code |= 4;
                if (fx0y1 >= 0) code |= 8;

                if (code == 0 || code == 15) continue;

                // 四条边上的交点（线性插值 F=0）
                // 底边: (x0,y0)-(x1,y0)
                Point? pBottom = IntersectEdge(x0, y0, fx0y0, x1, y0, fx1y0);
                // 右边: (x1,y0)-(x1,y1)
                Point? pRight = IntersectEdge(x1, y0, fx1y0, x1, y1, fx1y1);
                // 顶边: (x0,y1)-(x1,y1)
                Point? pTop = IntersectEdge(x0, y1, fx0y1, x1, y1, fx1y1);
                // 左边: (x0,y0)-(x0,y1)
                Point? pLeft = IntersectEdge(x0, y0, fx0y0, x0, y1, fx0y1);

                // 根据 code 连接交点
                var segments = code switch
                {
                    1 or 14 => new[] { (pBottom, pLeft) },
                    2 or 13 => new[] { (pBottom, pRight) },
                    3 or 12 => new[] { (pLeft, pRight) },
                    4 or 11 => new[] { (pTop, pRight) },
                    5 => new[] { (pBottom, pLeft), (pTop, pRight) }, // 歧义：两条线段
                    10 => new[] { (pBottom, pRight), (pTop, pLeft) }, // 歧义：两条线段
                    6 or 9 => new[] { (pTop, pBottom) },
                    7 or 8 => new[] { (pTop, pLeft) },
                    _ => Array.Empty<(Point?, Point?)>(),
                };

                foreach (var (a, b) in segments)
                {
                    if (a == null || b == null) continue;
                    // 每个网格单元产生一条独立线段：等值线在单元之间互不相连，
                    // 因此这里每条都是两点折线（虚线连续性由"同一个路径图元"保证）
                    var sa = ctx.MapMathToScreen(new Point(a.Value.X, a.Value.Y));
                    var sb = ctx.MapMathToScreen(new Point(b.Value.X, b.Value.Y));
                    path.AddFigure(new[] { sa, sb });
                }
            }
        }
    }

    /// <summary>在两点之间线性插值找到 F=0 的交点</summary>
    private static Point? IntersectEdge(double x0, double y0, double f0, double x1, double y1, double f1)
    {
        if (double.IsNaN(f0) || double.IsNaN(f1)) return null;
        // 两端同号或一端为0：无交点或退化情况
        if (f0 * f1 > 0) return null;
        if (Math.Abs(f1 - f0) < 1e-15) return null;
        double t = -f0 / (f1 - f0);
        t = Math.Clamp(t, 0, 1);
        return new Point(x0 + t * (x1 - x0), y0 + t * (y1 - y0));
    }
}

public static class VectorExtensions
{
    public static double LengthSquared(this Vector v) => v.X * v.X + v.Y * v.Y;
}
