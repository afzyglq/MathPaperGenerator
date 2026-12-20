using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>线型。</summary>
public enum GeoStrokeStyle
{
    Solid,
    Dashed,
    Dotted,
}

/// <summary>
/// 世界空间的待绘制图元。
///
/// <para><b>为什么对象不直接画图，而是"发射图元"</b>：要实现画家算法的深度排序，
/// 就必须能**跨对象**比较深度。若每个对象自己往 <c>DrawingContext</c> 上画，
/// 排序无从谈起（只能按对象整体排序，而对象之间常常互相穿插）。</para>
///
/// <para>由此带来的第二个好处是：投影、深度提示、背面剔除、光照全部集中在
/// <c>SceneRenderer3D</c> 一处，成为**唯一的渲染实现**；而且测试可以在不创建
/// <c>DrawingContext</c> 的前提下验证排序与剔除逻辑。</para>
/// </summary>
public abstract class ScenePrimitive3D
{
}

/// <summary>世界空间折线（线段、多边形边、圆的离散折线、球面经纬线都由它表达）。</summary>
public sealed class LinePrimitive3D : ScenePrimitive3D
{
    public Point3D[] Points { get; set; } = Array.Empty<Point3D>();

    /// <summary>是否闭合（多边形、圆为 true）。</summary>
    public bool Closed { get; set; }

    public Color Color { get; set; }

    /// <summary>线宽（屏幕像素）。渲染时还会按深度做远近提示。</summary>
    public double Thickness { get; set; } = 1.5;

    public GeoStrokeStyle Style { get; set; } = GeoStrokeStyle.Solid;

    /// <summary>是否按深度调整线宽与透明度。坐标系网格等"参考线"应关闭，保持恒定观感。</summary>
    public bool DepthCue { get; set; } = true;
}

/// <summary>世界空间凸多边形面（三角形/四边形）。着色与背面剔除由渲染器负责。</summary>
public sealed class FacePrimitive3D : ScenePrimitive3D
{
    public Point3D[] Vertices { get; set; } = Array.Empty<Point3D>();

    /// <summary>面法线（世界空间，需为单位向量）。用于背面剔除与 Lambert 着色。</summary>
    public Vector3D Normal { get; set; }

    /// <summary>面的基色（未经光照）。最终颜色由渲染器计算，保证光照模型只有一处定义。</summary>
    public Color Color { get; set; }

    /// <summary>是否剔除背面。球、圆柱、圆锥等凸体应开启；薄片可关闭。</summary>
    public bool BackFaceCull { get; set; } = true;

    /// <summary>是否按深度淡出（远处融入背景，形成距离感）。</summary>
    public bool DepthCue { get; set; } = true;
}

/// <summary>屏幕空间大小的标记点（点图元）。大小用像素表示，因此不随距离缩放。</summary>
public sealed class MarkerPrimitive3D : ScenePrimitive3D
{
    public Point3D Center { get; set; }

    public double RadiusPixels { get; set; } = 3.5;

    public Color Color { get; set; }

    /// <summary>是否绘制深色描边（浅色背景下提升可辨识度）。</summary>
    public bool Outline { get; set; } = true;
}

/// <summary>文字标签。锚点是世界坐标，偏移与字号都用屏幕像素。</summary>
public sealed class LabelPrimitive3D : ScenePrimitive3D
{
    public Point3D Anchor { get; set; }

    public string Text { get; set; } = string.Empty;

    public Color Color { get; set; }

    public double FontSize { get; set; } = 12;

    /// <summary>相对锚点的屏幕像素偏移，避免文字压住点本身。</summary>
    public Point ScreenOffset { get; set; } = new(7, -7);
}

/// <summary>
/// 三维几何对象的基类，与 2D 的 <c>GeoObject</c> 是**并列**关系而非继承。
///
/// <para>两者的渲染契约差别太大（2D 直接画进 DrawingContext，3D 要经过投影与深度排序），
/// 强行抽公共基类只会得到一个谁都不合适的抽象。</para>
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(GeoPoint3D), "point")]
[JsonDerivedType(typeof(GeoSegment3D), "segment")]
[JsonDerivedType(typeof(GeoLine3D), "line")]
[JsonDerivedType(typeof(GeoRay3D), "ray")]
[JsonDerivedType(typeof(GeoVector3D), "vector")]
[JsonDerivedType(typeof(GeoPolygon3D), "polygon")]
[JsonDerivedType(typeof(GeoCircle3D), "circle")]
[JsonDerivedType(typeof(GeoSphere3D), "sphere")]
[JsonDerivedType(typeof(GeoCylinder3D), "cylinder")]
[JsonDerivedType(typeof(GeoCone3D), "cone")]
[JsonDerivedType(typeof(GeoMesh3D), "mesh")]
[JsonDerivedType(typeof(GeoCurve3D), "curve")]
public abstract class GeoObject3D
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>点标签或对象名称（可为空）。</summary>
    public string? Label { get; set; }

    /// <summary>
    /// 颜色覆盖；为 null 时使用渲染上下文的前景色。
    ///
    /// <para>刻意不叫 <c>Color</c>：那样会在本类及其子类内部**遮蔽
    /// <see cref="System.Windows.Media.Color"/> 类型**，导致子类里写
    /// <c>Color.FromArgb(...)</c> 被解析成"访问这个实例属性"而编译失败
    /// （属性初始化器里更是直接报错，因为初始值不能引用实例成员）。</para>
    /// </summary>
    public Color? OverrideColor { get; set; }

    /// <summary>标签相对锚点的屏幕像素偏移。</summary>
    public Point LabelOffset { get; set; } = new(7, -7);

    /// <summary>线宽（屏幕像素）。</summary>
    public double Thickness { get; set; } = 1.5;

    /// <summary>线型。</summary>
    public GeoStrokeStyle Style { get; set; } = GeoStrokeStyle.Solid;

    /// <summary>是否可见（隐藏的对象不参与渲染，但保留数据）。</summary>
    public bool IsVisible { get; set; } = true;

    /// <summary>
    /// 把自己发射为世界空间图元。
    ///
    /// <para><b>实现约定</b>：本方法必须是**只读**的——既不改自身、也不改传入的上下文。
    /// 渲染会以浅复制的方式共享对象集合（<see cref="Scene3D.Clone"/>），
    /// 一旦某个实现偷偷改写了自己，就会出现"渲染一次、数据变一次"的问题
    /// （2D 那边已被 <c>AutoFitToCanvas</c> 污染坐标系坑过一次）。</para>
    /// </summary>
    public abstract void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output);

    /// <summary>
    /// 判断对象是否完整、可安全渲染。
    ///
    /// <para>与 2D 的 <c>GeoObject.IsRenderable</c> 同职责：反序列化得到的数据可能
    /// 缺少必要引用，必须在渲染前过滤，否则会在遍历时抛 <c>NullReferenceException</c>。</para>
    /// </summary>
    protected virtual bool IsComplete() => true;

    /// <summary>完整性校验（null 安全）。</summary>
    public static bool IsRenderable(GeoObject3D? obj) => obj is not null && obj.IsComplete();

    /// <summary>解析实际使用的颜色（对象色优先，否则用上下文前景色）。</summary>
    protected Color ResolveColor(RenderContext3D ctx) => OverrideColor ?? ctx.Foreground;

    /// <summary>发射一条带本对象线型/线宽的折线。</summary>
    protected void EmitLine(RenderContext3D ctx, ICollection<ScenePrimitive3D> output,
        IReadOnlyList<Point3D> points, bool closed = false, Color? color = null, bool depthCue = true)
    {
        if (points.Count < 2) return;

        var array = new Point3D[points.Count];
        for (var i = 0; i < points.Count; i++)
            array[i] = points[i];

        output.Add(new LinePrimitive3D
        {
            Points = array,
            Closed = closed,
            Color = color ?? ResolveColor(ctx),
            Thickness = Thickness,
            Style = Style,
            DepthCue = depthCue,
        });
    }

    /// <summary>发射标签（无标签文本时不产生任何图元）。</summary>
    protected void EmitLabel(RenderContext3D ctx, ICollection<ScenePrimitive3D> output, Point3D anchor)
    {
        if (string.IsNullOrEmpty(Label)) return;

        output.Add(new LabelPrimitive3D
        {
            Anchor = anchor,
            Text = Label!,
            Color = ctx.LabelColor,
            ScreenOffset = LabelOffset,
        });
    }

    /// <summary>
    /// 收集对象的"定义点"（包围盒、手柄锚点、选中手柄共用；不含由参数算出的采样点）。
    ///
    /// <para>放在模型层而不是视口控件里：自动取景需要在**没有界面**的情况下计算包围盒
    /// （脚本导入、文档渲染都要用），而且这类"每种图元各自是什么"的知识本就属于模型。</para>
    /// </summary>
    public static void CollectDefiningPoints(GeoObject3D obj, List<Point3D> output)
    {
        switch (obj)
        {
            case GeoPoint3D point:
                output.Add(point.Position);
                break;

            case GeoSegment3D segment:
                output.Add(segment.Start.Position);
                output.Add(segment.End.Position);
                break;

            case GeoPolygon3D polygon:
                foreach (var p in polygon.Points)
                    output.Add(p.Position);

                break;

            case GeoCircle3D circle:
            {
                // 用两个正交的半径端点近似圆的跨度：圆没有"定义点"，
                // 但包围盒/锚点都需要一个有限的代表点集
                var perpendicular = GeoMath3D.AnyPerpendicular(circle.Normal);

                output.Add(circle.Center);
                output.Add(circle.Center + perpendicular * circle.Radius);
                output.Add(circle.Center + Vector3D.CrossProduct(circle.Normal, perpendicular) * circle.Radius);
                break;
            }

            case GeoSphere3D sphere:
                output.Add(sphere.Center + new Vector3D(sphere.Radius, 0, 0));
                output.Add(sphere.Center - new Vector3D(sphere.Radius, 0, 0));
                output.Add(sphere.Center + new Vector3D(0, sphere.Radius, 0));
                output.Add(sphere.Center + new Vector3D(0, 0, sphere.Radius));
                break;

            case GeoCylinder3D cylinder:
            {
                var axis = cylinder.Axis;

                if (axis.LengthSquared < 1e-18) axis = new Vector3D(0, 0, 1);

                axis.Normalize();

                var top = cylinder.BaseCenter + axis * cylinder.Height;

                output.Add(cylinder.BaseCenter);
                output.Add(top);
                output.Add(top + new Vector3D(cylinder.Radius, 0, 0));
                output.Add(top + new Vector3D(0, cylinder.Radius, 0));
                break;
            }

            case GeoCone3D cone:
                output.Add(cone.BaseCenter);
                output.Add(cone.Apex);
                output.Add(cone.BaseCenter + new Vector3D(cone.Radius, 0, 0));
                output.Add(cone.BaseCenter + new Vector3D(0, cone.Radius, 0));
                break;

            case GeoMesh3D mesh:
                output.AddRange(mesh.Vertices);
                break;

            case GeoCurve3D curve:
                output.AddRange(curve.Points);
                break;
        }
    }
}

/// <summary>点。</summary>
public sealed class GeoPoint3D : GeoObject3D
{
    public Point3D Position { get; set; }

    /// <summary>点标记的屏幕半径（像素）。</summary>
    public double RadiusPixels { get; set; } = 3.5;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        output.Add(new MarkerPrimitive3D
        {
            Center = Position,
            RadiusPixels = RadiusPixels,
            Color = ResolveColor(ctx),
        });

        EmitLabel(ctx, output, Position);
    }
}

/// <summary>线段（由两个点对象确定，移动点会带动线段——与 2D 的引用语义一致）。</summary>
public class GeoSegment3D : GeoObject3D
{
    /// <summary>起点。由 JSON 反序列化填充，完整性由 <see cref="GeoObject3D.IsRenderable"/> 把关。</summary>
    public GeoPoint3D Start { get; set; } = null!;

    /// <summary>终点。</summary>
    public GeoPoint3D End { get; set; } = null!;

    protected override bool IsComplete() => Start != null && End != null;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        EmitLine(ctx, output, new[] { Start.Position, End.Position });

        EmitLabel(ctx, output, Midpoint());
    }

    protected Point3D Midpoint() => new(
        (Start.Position.X + End.Position.X) / 2,
        (Start.Position.Y + End.Position.Y) / 2,
        (Start.Position.Z + End.Position.Z) / 2);
}

/// <summary>
/// 直线：沿两点方向双向延伸到坐标范围之外。
/// 延伸长度取自坐标范围对角线，因此改变 <c>range</c> 后直线会跟着变长，不会"画到一半断掉"。
/// </summary>
public sealed class GeoLine3D : GeoSegment3D
{
    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var direction = Start.Position - End.Position;
        if (direction.LengthSquared < 1e-18)
        {
            // 两点重合：退化成一个点而不是抛异常
            base.Collect(ctx, output);
            return;
        }

        direction.Normalize();
        var span = ctx.ExtensionLength;

        EmitLine(ctx, output, new[]
        {
            Start.Position + direction * span,
            Start.Position - direction * span,
        });
    }
}

/// <summary>射线：从起点经第二点单向延伸。</summary>
public sealed class GeoRay3D : GeoSegment3D
{
    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var direction = End.Position - Start.Position;
        if (direction.LengthSquared < 1e-18)
        {
            base.Collect(ctx, output);
            return;
        }

        direction.Normalize();

        EmitLine(ctx, output, new[]
        {
            Start.Position,
            Start.Position + direction * ctx.ExtensionLength,
        });
    }
}

/// <summary>向量：带箭头的线段。箭头在**世界空间**构造，因此旋转视角时箭头始终贴在向量上。</summary>
public sealed class GeoVector3D : GeoSegment3D
{
    /// <summary>箭头长度占向量长度的比例。</summary>
    public double ArrowRatio { get; set; } = 0.18;

    /// <summary>箭头张角（度）。</summary>
    public double ArrowAngleDegrees { get; set; } = 22;

    protected override bool IsComplete() => base.IsComplete();

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var vector = End.Position - Start.Position;
        var length = vector.Length;

        if (length < 1e-9)
        {
            base.Collect(ctx, output);
            return;
        }

        EmitLine(ctx, output, new[] { Start.Position, End.Position });

        // 箭头：在向量与"任意不平行方向"张成的平面内张开一对短线
        var forward = vector / length;
        var side = GeoMath3D.AnyPerpendicular(forward);

        var arrowLength = length * Math.Clamp(ArrowRatio, 0.02, 0.5);
        var angle = ArrowAngleDegrees * Math.PI / 180.0;

        var back = -forward * arrowLength;
        var wing = side * (arrowLength * Math.Sin(angle));

        EmitLine(ctx, output, new[] { End.Position, End.Position + back + wing });
        EmitLine(ctx, output, new[] { End.Position, End.Position + back - wing });

        EmitLabel(ctx, output, Midpoint());
    }
}

/// <summary>多边形（闭合折线，可填充）。顶点为点对象引用。</summary>
public sealed class GeoPolygon3D : GeoObject3D
{
    public List<GeoPoint3D> Points { get; set; } = new();

    /// <summary>是否填充（用半透明色，避免遮住后面的线）。</summary>
    public bool Filled { get; set; }

    protected override bool IsComplete() =>
        Points != null && Points.Count >= 3 && Points.TrueForAll(p => p != null);

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var positions = new List<Point3D>(Points.Count);
        foreach (var p in Points)
            positions.Add(p.Position);

        if (Filled && positions.Count >= 3)
        {
            var color = ResolveColor(ctx);
            output.Add(new FacePrimitive3D
            {
                Vertices = positions.ToArray(),
                Normal = GeoMath3D.PolygonNormal(positions),
                Color = Color.FromArgb(0x50, color.R, color.G, color.B),
                // 薄片多边形两面都可能朝前，剔除背面会让它在某些视角整个消失
                BackFaceCull = false,
                DepthCue = false,
            });
        }

        EmitLine(ctx, output, positions, closed: true);
    }
}

/// <summary>
/// 空间圆：圆心 + 法线 + 半径。
/// 也用于球/圆柱/圆锥的轮廓线，因此把"离散成折线"的逻辑集中在 <see cref="Geometry3D"/>。
/// </summary>
public class GeoCircle3D : GeoObject3D
{
    public Point3D Center { get; set; }

    /// <summary>圆所在平面的法线（无需预先归一化）。</summary>
    public Vector3D Normal { get; set; } = new(0, 0, 1);

    public double Radius { get; set; } = 1;

    protected override bool IsComplete() => Radius > 0 && Normal.LengthSquared > 1e-18;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var points = GeoMath3D.TessellateCircle(Center, Normal, Radius, GeoMath3D.CircleSegments);
        EmitLine(ctx, output, points, closed: true);

        EmitLabel(ctx, output, Center + new Vector3D(0, 0, Radius));
    }
}

/// <summary>
/// 球：用经纬线表达（矢量绘制下这是最清晰也最省的做法）。
///
/// <para><b>背面剔除</b>：只发射**朝相机一侧**的经纬线段。
/// 判据是弦中点到球心的方向与该点到相机的方向同号（对球面而言这是精确的），
/// 因此球看起来是"实心的"，而不是一团透视的线。</para>
/// </summary>
public sealed class GeoSphere3D : GeoObject3D
{
    public Point3D Center { get; set; }

    public double Radius { get; set; } = 1;

    protected override bool IsComplete() => Radius > 0;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var camera = ctx.Camera.Position;

        // 经纬线圆
        for (var i = 0; i < GeoMath3D.SphereLatitudes; i++)
        {
            var phi = Math.PI * (i + 1) / (GeoMath3D.SphereLatitudes + 1);
            var z = Math.Cos(phi) * Radius;
            var r = Math.Sin(phi) * Radius;
            var ringCenter = Center + new Vector3D(0, 0, z);

            EmitVisibleArc(ctx, output, ringCenter, new Vector3D(0, 0, 1), r, camera);
        }

        for (var i = 0; i < GeoMath3D.SphereLongitudes; i++)
        {
            var theta = Math.PI * i / GeoMath3D.SphereLongitudes;
            var normal = new Vector3D(Math.Cos(theta), Math.Sin(theta), 0);

            EmitVisibleArc(ctx, output, Center, normal, Radius, camera);
        }
    }

    /// <summary>
    /// 只发射圆周上朝相机那半边的折线，逐段判断，避免整圆一起消失。
    ///
    /// <para><b>可见性判据必须以球心为基准</b>（而不是纬圈圆心）：球面在一点的真正外法线是
    /// "该点 − 球心"。若误用纬圈圆心，朝外方向会丢掉 z 分量、退化成圈内的径向，
    /// 于是背离相机的纬线会被当成可见的发射出来 —— 球看起来就成了一圈透视线团而不是实体。</para>
    /// </summary>
    private void EmitVisibleArc(RenderContext3D ctx, ICollection<ScenePrimitive3D> output,
        Point3D ringCenter, Vector3D normal, double radius, Point3D camera)
    {
        var points = GeoMath3D.TessellateCircle(ringCenter, normal, radius, GeoMath3D.CircleSegments);
        var color = ResolveColor(ctx);

        var run = new List<Point3D>();

        for (var i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            var mid = new Point3D((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.Z + b.Z) / 2);

            // 判据用**球心**（本对象的 Center），不是纬圈圆心 ringCenter —— 理由见方法注释
            var visible = GeoMath3D.IsFacingCamera(mid, Center, camera);

            if (visible)
            {
                if (run.Count == 0) run.Add(a);
                run.Add(b);
            }
            else if (run.Count > 1)
            {
                EmitLine(ctx, output, run, color: color);
                run.Clear();
            }
            else
            {
                run.Clear();
            }
        }

        if (run.Count > 1)
            EmitLine(ctx, output, run, color: color);
    }
}

/// <summary>圆柱：上下两个圆 + 朝相机一侧的母线。</summary>
public sealed class GeoCylinder3D : GeoObject3D
{
    public Point3D BaseCenter { get; set; }

    /// <summary>轴向（无需预先归一化）。</summary>
    public Vector3D Axis { get; set; } = new(0, 0, 1);

    public double Radius { get; set; } = 1;

    public double Height { get; set; } = 2;

    protected override bool IsComplete() => Radius > 0 && Height > 0 && Axis.LengthSquared > 1e-18;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var axis = Axis;
        axis.Normalize();

        var top = BaseCenter + axis * Height;
        var camera = ctx.Camera.Position;
        var color = ResolveColor(ctx);

        EmitLine(ctx, output, GeoMath3D.TessellateCircle(BaseCenter, axis, Radius, GeoMath3D.CircleSegments),
            closed: true, color: color);
        EmitLine(ctx, output, GeoMath3D.TessellateCircle(top, axis, Radius, GeoMath3D.CircleSegments),
            closed: true, color: color);

        GeoMath3D.BuildPlaneBasis(axis, out var u, out var v);

        // 母线按"朝相机"筛选，否则会看到一圈穿了整个圆柱的线
        for (var i = 0; i < GeoMath3D.SideLineCount; i++)
        {
            var theta = 2 * Math.PI * i / GeoMath3D.SideLineCount;
            var radial = u * Math.Cos(theta) + v * Math.Sin(theta);
            var bottom = BaseCenter + radial * Radius;

            if (!GeoMath3D.IsFacingCamera(bottom, BaseCenter, camera)) continue;

            EmitLine(ctx, output, new[] { bottom, bottom + axis * Height }, color: color);
        }
    }
}

/// <summary>圆锥：底面圆 + 朝相机一侧的母线。</summary>
public sealed class GeoCone3D : GeoObject3D
{
    public Point3D BaseCenter { get; set; }

    public double Radius { get; set; } = 1;

    public Point3D Apex { get; set; } = new(0, 0, 2);

    protected override bool IsComplete() => Radius > 0;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        var axis = Apex - BaseCenter;
        if (axis.LengthSquared < 1e-18)
        {
            // 顶点与底面中心重合：退化成画一个圆
            EmitLine(ctx, output, GeoMath3D.TessellateCircle(
                BaseCenter, new Vector3D(0, 0, 1), Radius, GeoMath3D.CircleSegments), closed: true);
            return;
        }

        axis.Normalize();

        var camera = ctx.Camera.Position;
        var color = ResolveColor(ctx);

        EmitLine(ctx, output, GeoMath3D.TessellateCircle(BaseCenter, axis, Radius, GeoMath3D.CircleSegments),
            closed: true, color: color);

        GeoMath3D.BuildPlaneBasis(axis, out var u, out var v);

        for (var i = 0; i < GeoMath3D.SideLineCount; i++)
        {
            var theta = 2 * Math.PI * i / GeoMath3D.SideLineCount;
            var radial = u * Math.Cos(theta) + v * Math.Sin(theta);
            var bottom = BaseCenter + radial * Radius;

            if (!GeoMath3D.IsFacingCamera(bottom, BaseCenter, camera)) continue;

            EmitLine(ctx, output, new[] { bottom, Apex }, color: color);
        }
    }
}

/// <summary>
/// 三角形网格（显函数曲面、参数曲面、隐函数 Marching Cubes 的输出都汇到这里）。
/// </summary>
public sealed class GeoMesh3D : GeoObject3D
{
    public List<Point3D> Vertices { get; set; } = new();

    /// <summary>三角形索引，每 3 个一组。</summary>
    public List<int> Indices { get; set; } = new();

    /// <summary>
    /// 面的基色。**为 null 时使用渲染上下文的前景色**，也就是与平面几何完全同一套配色：
    /// 编辑器里是浅色、打印与导出时是黑色。渲染器只按法线做 Lambert **明暗**调制，不引入色相。
    ///
    /// <para>刻意不设固定彩色：立体几何图是要嵌进试卷打印出来的，
    /// 而试卷上所有几何图都是单色线稿。让曲面自带蓝色会让它在一页黑白图形里格外突兀，
    /// 也无法在打印时保持"所见即所得"。</para>
    /// </summary>
    public Color? FaceColor { get; set; }

    /// <summary>是否叠加网格边（细线能显著提升可读性，但图元数翻倍）。</summary>
    public bool ShowEdges { get; set; }

    /// <summary>
    /// 面不透明度（0~255）。
    ///
    /// <para>默认取"浅着色"而不是全不透明：明暗已经足够表达立体感，
    /// 而半透明能让被曲面挡住的线仍可见（与"不做隐藏线消除"的既定表现一致），
    /// 打印时也不会糊成一块黑。多个面重叠处自然变深，反而进一步强化了立体感。</para>
    /// </summary>
    public byte FaceAlpha { get; set; } = ShadingAlpha;

    /// <summary>曲面默认的浅着色不透明度。</summary>
    public const byte ShadingAlpha = 120;

    protected override bool IsComplete() =>
        Vertices != null && Indices != null && Indices.Count >= 3 && Vertices.Count >= 3;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
    {
        // 未指定颜色时跟随前景色（单色），与平面几何的线条配色一致
        var baseColor = FaceColor ?? ResolveColor(ctx);
        var faceColor = Color.FromArgb(FaceAlpha, baseColor.R, baseColor.G, baseColor.B);

        for (var i = 0; i + 2 < Indices.Count; i += 3)
        {
            var i0 = Indices[i];
            var i1 = Indices[i + 1];
            var i2 = Indices[i + 2];

            if (i0 < 0 || i1 < 0 || i2 < 0) continue;
            if (i0 >= Vertices.Count || i1 >= Vertices.Count || i2 >= Vertices.Count) continue;

            var a = Vertices[i0];
            var b = Vertices[i1];
            var c = Vertices[i2];

            var normal = Vector3D.CrossProduct(b - a, c - a);
            if (normal.LengthSquared < 1e-18) continue;   // 退化三角形
            normal.Normalize();

            output.Add(new FacePrimitive3D
            {
                Vertices = new[] { a, b, c },
                Normal = normal,
                Color = faceColor,
                BackFaceCull = FaceAlpha >= 255,
                DepthCue = false,
            });

            if (ShowEdges)
            {
                var edgeColor = ResolveColor(ctx);
                EmitLine(ctx, output, new[] { a, b, c }, closed: true,
                    color: edgeColor, depthCue: false);
            }
        }
    }
}

/// <summary>离散折线曲线（参数曲线与采样得到的函数曲线都用它）。</summary>
public sealed class GeoCurve3D : GeoObject3D
{
    public List<Point3D> Points { get; set; } = new();

    public bool Closed { get; set; }

    protected override bool IsComplete() => Points != null && Points.Count >= 2;

    public override void Collect(RenderContext3D ctx, ICollection<ScenePrimitive3D> output)
        => EmitLine(ctx, output, Points, closed: Closed);
}

/// <summary>
/// 三维场景：图元集合 + 坐标系 + 相机。
///
/// <para><b>相机为什么要随场景保存</b>：嵌入试卷的图片是"某个视角下的投影结果"。
/// 若只保存几何数据而不保存相机，重新打开工程时会用默认相机重绘 ——
/// 图形会与保存时长得不一样，用户会认为"图被改坏了"。</para>
/// </summary>
public sealed class Scene3D
{
    /// <summary>
    /// 3D 场景的 JSON 选项：**开启引用保持**（<c>ReferenceHandler.Preserve</c>）。
    ///
    /// <para><b>这是与 2D 的关键差异，必须理解原因</b>：3D 场景里线段/多边形/圆
    /// 持有的是**点对象的引用**，而点的坐标是随用户拖动而改的。
    /// 若不保持引用，序列化会在线段里写进一份点的副本，
    /// 反序列化后线段与场景中的点就是两个互不相干的实例——
    /// 表现为"撤销一次之后，拖动点而线段不再跟着动"，
    /// 或者"保存再打开后图形看着没变，但已经失去联动"。
    /// 这种退化不会报错，只会让编辑体验莫名其妙地失效。</para>
    ///
    /// <para>2D 侧的 <c>GeometryEditData.JsonOptions</c> 没有开启它，
    /// 因此 2D 老数据仍按原样读写，不受此处影响。</para>
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.Preserve,
    };

    public List<GeoObject3D> Objects { get; set; } = new();

    public CoordinateSystem3D Coord { get; set; } = new();

    public Camera3D Camera { get; set; } = new();

    /// <summary>
    /// 供渲染使用的副本：坐标系与相机都深复制，图元集合浅复制。
    ///
    /// <para>图元对象只被读取（<see cref="GeoObject3D.Collect"/> 的契约要求只读），
    /// 因此浅复制是安全的；而坐标系与相机会在渲染/取景过程中被改写，
    /// 必须用副本，否则"导出一次就把保存的数据改了"（2D 已经踩过这个坑）。</para>
    /// </summary>
    public Scene3D CloneForRender() => new()
    {
        Objects = Objects,
        Coord = Coord?.Clone() ?? new CoordinateSystem3D(),
        Camera = Camera?.Clone() ?? new Camera3D(),
    };

    /// <summary>
    /// 场景中全部图形的世界空间包围盒（取各对象的定义点）。
    /// 空场景返回 false，由调用方决定是保留原视角还是回到默认视角。
    /// </summary>
    public bool TryGetBounds(out Point3D min, out Point3D max)
    {
        min = default;
        max = default;

        var points = new List<Point3D>();

        foreach (var obj in RenderableObjects())
            GeoObject3D.CollectDefiningPoints(obj, points);

        if (points.Count == 0) return false;

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        foreach (var p in points)
        {
            // 非有限坐标（残缺数据）不能进包围盒，否则整条链路的取景都会变成 NaN
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
                continue;

            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
            maxZ = Math.Max(maxZ, p.Z);
        }

        if (minX > maxX) return false;

        min = new Point3D(minX, minY, minZ);
        max = new Point3D(maxX, maxY, maxZ);
        return true;
    }

    /// <summary>序列化为 JSON（保留对象引用关系）。</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>从 JSON 还原；失败时返回 null 并由调用方决定如何提示（不抛给上层）。</summary>
    public static Scene3D? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            return JsonSerializer.Deserialize<Scene3D>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 深拷贝（撤销/重做快照用）。
    ///
    /// <para>走 JSON 而不是手写逐类型克隆：避免新增图元类型时忘记补克隆分支
    /// （那会导致撤销后这类对象"消失"，且很难联想到是克隆漏了）。
    /// 顺带让"撤销"同时成为持久化链路的验证——若引用保持失效，撤销测试会立刻失败。</para>
    /// </summary>
    public Scene3D DeepClone()
    {
        var json = ToJson();
        var clone = FromJson(json);

        // 反序列化失败几乎只可能源于序列化器配置问题，属于开发期错误，
        // 但这句代码在用户手上运行，不能让撤销功能因此崩溃
        return clone ?? new Scene3D();
    }

    /// <summary>把 <paramref name="source"/> 的内容整体复制到本实例（保持本实例的引用不失效）。</summary>
    public void CopyFrom(Scene3D source)
    {
        Objects = source.Objects;
        Coord = source.Coord;
        Camera = source.Camera;
    }

    /// <summary>过滤掉残缺对象后返回可渲染对象集合（不修改原集合）。</summary>
    public IReadOnlyList<GeoObject3D> RenderableObjects()
    {
        var result = new List<GeoObject3D>(Objects.Count);

        foreach (var obj in Objects)
        {
            if (obj is { IsVisible: true } && GeoObject3D.IsRenderable(obj))
                result.Add(obj);
        }

        return result;
    }
}

/// <summary>
/// 三维几何的公共数学工具（离散化、平面基、可见性判定）。
///
/// <para>刻意**不叫** <c>Geometry3D</c>：WPF 自身在
/// <c>System.Windows.Media.Media3D</c> 里已有同名类型，而 3D 相关代码必然要同时引入两个命名空间，
/// 那会变成每次引用都要加限定的持续性麻烦。</para>
/// </summary>
public static class GeoMath3D
{
    /// <summary>圆的离散段数。48 段在常见纸面尺寸下已看不出折线。</summary>
    public const int CircleSegments = 48;

    /// <summary>球的纬线数量。</summary>
    public const int SphereLatitudes = 8;

    /// <summary>球的经线数量。</summary>
    public const int SphereLongitudes = 16;

    /// <summary>圆柱/圆锥侧面的母线数量。</summary>
    public const int SideLineCount = 24;

    /// <summary>
    /// 构造与 <paramref name="normal"/> 垂直的两个单位向量（构成平面内的一组正交基）。
    /// </summary>
    public static void BuildPlaneBasis(Vector3D normal, out Vector3D u, out Vector3D v)
    {
        var n = normal;
        if (n.LengthSquared < 1e-18)
            n = new Vector3D(0, 0, 1);
        else
            n.Normalize();

        u = AnyPerpendicular(n);
        v = Vector3D.CrossProduct(n, u);
        v.Normalize();
    }

    /// <summary>取一个与给定单位向量垂直的单位向量（自动避开与坐标轴平行的退化情形）。</summary>
    public static Vector3D AnyPerpendicular(Vector3D unit)
    {
        // 与哪个坐标轴最不平行，就用它做叉乘，避免结果退化为零向量
        var helper = Math.Abs(unit.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0);

        var perpendicular = Vector3D.CrossProduct(unit, helper);
        if (perpendicular.LengthSquared < 1e-18)
            perpendicular = new Vector3D(1, 0, 0);
        else
            perpendicular.Normalize();

        return perpendicular;
    }

    /// <summary>把圆离散为折线（首尾不重复；闭合由线段的 <c>Closed</c> 标记表达）。</summary>
    public static List<Point3D> TessellateCircle(Point3D center, Vector3D normal, double radius, int segments)
    {
        var count = Math.Max(segments, 3);
        BuildPlaneBasis(normal, out var u, out var v);

        var points = new List<Point3D>(count);
        for (var i = 0; i < count; i++)
        {
            var theta = 2 * Math.PI * i / count;
            points.Add(center + u * (Math.Cos(theta) * radius) + v * (Math.Sin(theta) * radius));
        }

        return points;
    }

    /// <summary>
    /// 球面上一点是否朝向相机（用于凸体的背面剔除）。
    /// 判据：该点相对球心的方向与"该点指向相机"的方向同号。
    /// </summary>
    public static bool IsFacingCamera(Point3D surfacePoint, Point3D center, Point3D camera)
    {
        var outward = surfacePoint - center;
        var toCamera = camera - surfacePoint;

        return Vector3D.DotProduct(outward, toCamera) > 0;
    }

    /// <summary>凸多边形的法线（用 Newell 法，对非严格共面的顶点也稳定）。</summary>
    public static Vector3D PolygonNormal(IReadOnlyList<Point3D> points)
    {
        var normal = new Vector3D();

        for (var i = 0; i < points.Count; i++)
        {
            var current = points[i];
            var next = points[(i + 1) % points.Count];

            normal.X += (current.Y - next.Y) * (current.Z + next.Z);
            normal.Y += (current.Z - next.Z) * (current.X + next.X);
            normal.Z += (current.X - next.X) * (current.Y + next.Y);
        }

        if (normal.LengthSquared < 1e-18)
            return new Vector3D(0, 0, 1);

        normal.Normalize();
        return normal;
    }
}
