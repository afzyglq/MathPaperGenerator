using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using MathPaperGenerator.Services;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;
using Color = MathPaperGenerator.Core.Color;
using static MathPaperGenerator.GeometryEditor3D.SceneRenderer3D;
 
namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 一次渲染所需的全部上下文。对象在 <see cref="GeoObject3D.Collect"/> 时通过它获取
/// 相机、视口、坐标系与配色，**不应**自行保存或修改它。


/// <summary>
/// 3D 场景的 WPF 绘制后端（把 <see cref="SceneRenderer3D"/> 算好的图元画出来）。
///
/// <para>交互视口与嵌入文档的图片都由它产出，因此"屏幕上看到的"与"打印出来的"必然一致。
/// 这也是选取自研投影而非 WPF <c>Viewport3D</c> 的直接原因：后者只能栅格化，
/// 无法产出与 2D 几何图同样清晰的矢量结果。</para>
///
/// <para><b>遮挡策略（已知限制）</b>：画家算法（远→近绘制）+ 凸体背面剔除 + 线段深度提示。
/// 空间线段**不做**通用隐藏线消除——线会穿透前方的面显示，靠线宽与透明度提示远近。
/// 这一限制会在视口状态栏明确提示用户，而不是让人误以为是显示故障。</para>
/// </summary>
public static class ScenePainter3D
{


    private static System.Windows.Point W(MathPaperGenerator.Core.Point p) => new(p.X, p.Y);

    private static System.Collections.Generic.IList<System.Windows.Point> W(System.Collections.Generic.IEnumerable<MathPaperGenerator.Core.Point> points) =>
        points.Select(p => new System.Windows.Point(p.X, p.Y)).ToList();

    private static readonly Typeface LabelTypeface = new("Microsoft YaHei UI");

    /// <summary>把场景渲染为矢量图片（可直接嵌入文档）。</summary>
    public static DrawingImage RenderToImage(Scene3D scene, System.Windows.Media.Color foreground, System.Windows.Size viewport,
        Camera3D? camera = null, double contentScale = 1)
    {
        var group = new DrawingGroup();

        using (var dc = group.Open())
            Render(dc, scene, foreground, viewport, camera, contentScale);

        var image = new DrawingImage(group);

        // 两者都要冻结：只冻结 DrawingGroup 而留下未冻结的 DrawingImage，
        // 并不能跨线程共享整个结果，缓存复用会在别的线程上抛异常。
        // 冻结后即可安全地被渲染缓存持有。
        try
        {
            group.Freeze();
            image.Freeze();
        }
        catch (Exception ex)
        {
            // 冻结失败不影响当前线程的显示，只是无法跨线程复用；留痕而不中断导出
            AppLog.Warn("3D 场景绘图结果冻结失败（仅影响跨线程复用）", ex);
        }

        return image;
    }

    /// <summary>把场景画进给定的绘图上下文。</summary>
    public static void Render(DrawingContext dc, Scene3D scene, System.Windows.Media.Color foreground, System.Windows.Size viewport,
        Camera3D? camera = null, double contentScale = 1)
    {
        if (scene == null || viewport.Width <= 0 || viewport.Height <= 0) return;

        var renderScene = scene.CloneForRender();

        // 显式相机用于多视图：四个视图共享同一份场景数据，区别只在相机。
        // 交互视口的单视图路径传 null，沿用场景自带的相机（也就是随工程保存的那个）。
        var ctx = new RenderContext3D(camera ?? renderScene.Camera, viewport.ToCore(), renderScene.Coord, foreground.ToCore(), contentScale);

        // 坐标系与网格先画（它们是最远的一层），再按深度绘制几何对象
        DrawCoordinateSystem(dc, ctx);

        var primitives = CollectPrimitives(renderScene, ctx);
        var ordered = ProjectAndSort(primitives, ctx);

        foreach (var item in ordered)
            DrawItem(dc, item, ctx);
    }

    /// <summary>
    /// 把一组**任选**图元按与场景内容完全相同的规则绘制（投影 → 深度排序 → 逐项绘制）。
    ///
    /// <para>供交互视口绘制"选中高亮"与"创建预览"用。这两者不属于场景内容（不应被保存），
    /// 但必须走同一套投影与排序，否则高亮框会与图形错位、预览会浮在错误的前后关系上。</para>
    /// </summary>
    public static void RenderPrimitives(DrawingContext dc, IEnumerable<ScenePrimitive3D> primitives,
        RenderContext3D ctx)
    {
        if (primitives == null) return;

        var ordered = ProjectAndSort(new List<ScenePrimitive3D>(primitives), ctx);

        foreach (var item in ordered)
            DrawItem(dc, item, ctx);
    }






    private static void DrawItem(DrawingContext dc, ProjectedPrimitive3D item, RenderContext3D ctx)
    {
        switch (item.Primitive)
        {
            case LinePrimitive3D line:
                DrawLine(dc, item, line, ctx);
                break;

            case FacePrimitive3D face:
                DrawFace(dc, item, face, ctx);
                break;

            case MarkerPrimitive3D marker:
                DrawMarker(dc, item, marker, ctx);
                break;

            case LabelPrimitive3D label:
                DrawLabel(dc, item, label, ctx);
                break;
        }
    }

    private static void DrawLine(DrawingContext dc, ProjectedPrimitive3D item,
        LinePrimitive3D line, RenderContext3D ctx)
    {
        var (widthFactor, alphaFactor) = line.DepthCue
            ? DepthFactors(item.Depth)
            : (1.0, 1.0);

        var color = WithAlpha(line.Color, alphaFactor);
        if (color.A == 0) return;

        // 乘上显示缩放补偿系数：线宽是屏幕上看到的粗细，不该随图形的缩放而变
        var pen = CreatePen(color, line.Thickness * widthFactor * ctx.ContentScale, line.Style);

        foreach (var run in item.LineRuns)
        {
            if (run.Length < 2) continue;

            if (line.Closed && run.Length > 2)
            {
                // 被裁切过的闭合折线补上收尾连线，否则开口处会露出一条缝
                var geometry = new StreamGeometry();
                using (var gc = geometry.Open())
                {
                    gc.BeginFigure(W(run[0]), false, true);
                    gc.PolyLineTo(W(run[1..]), true, false);
                }
                geometry.Freeze();
                dc.DrawGeometry(null, pen, geometry);
            }
            else
            {
                for (var i = 0; i < run.Length - 1; i++)
                    dc.DrawLine(pen, W(run[i]), W(run[i + 1]));
            }
        }
    }

    private static void DrawFace(DrawingContext dc, ProjectedPrimitive3D item,
        FacePrimitive3D face, RenderContext3D ctx)
    {
        if (item.ScreenPoints.Length < 3) return;

        var alphaFactor = face.DepthCue ? DepthFactors(item.Depth).Alpha : 1.0;

        // 光照只在渲染器里定义一次：对象只声明基色与法线，避免"对象各自决定明暗"
        var shaded = Shade(face.Normal, face.Color, ctx.LightDirection);
        var color = WithAlpha(shaded, alphaFactor);
        if (color.A == 0) return;

        var brush = new SolidColorBrush(color.ToWpf());
        brush.Freeze();

        var geometry = new StreamGeometry();
        using (var gc = geometry.Open())
        {
            gc.BeginFigure(W(item.ScreenPoints[0]), true, true);
            gc.PolyLineTo(W(item.ScreenPoints[1..]), true, false);
        }
        geometry.Freeze();

        // 半透明填充不描边：描边会让网格曲面变成一片黑线，反而看不出形状
        dc.DrawGeometry(brush, null, geometry);
    }

    private static void DrawMarker(DrawingContext dc, ProjectedPrimitive3D item,
        MarkerPrimitive3D marker, RenderContext3D ctx)
    {
        var brush = new SolidColorBrush(marker.Color.ToWpf());
        brush.Freeze();

        Pen? outline = null;
        if (marker.Outline)
        {
            var outlineColor = marker.Color.A < 255
                ? marker.Color
                : Color.FromArgb(0xC0, 0, 0, 0);
            outline = CreatePen(outlineColor, ctx.ContentScale, GeoStrokeStyle.Solid);
        }

        // 点标必须是屏幕上的固定大小：补偿后文档里放大再缩小，视觉粗细才与视口一致
        var radius = marker.RadiusPixels * ctx.ContentScale;

        dc.DrawEllipse(brush, outline, W(item.ScreenPoint), radius, radius);
    }

    private static void DrawLabel(DrawingContext dc, ProjectedPrimitive3D item,
        LabelPrimitive3D label, RenderContext3D ctx)
    {
        if (string.IsNullOrEmpty(label.Text)) return;

        var text = new FormattedText(
            label.Text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            // 字号与偏移都要一起补偿：只补字号会让放大后的点标签压到点标上
            label.FontSize * ctx.ContentScale,
            new SolidColorBrush(label.Color.ToWpf()),
            1.0);

        var origin = new Point(
            item.ScreenPoint.X + label.ScreenOffset.X * ctx.ContentScale,
            item.ScreenPoint.Y + label.ScreenOffset.Y * ctx.ContentScale);

        dc.DrawText(text, origin);
    }




    private static Pen CreatePen(Color color, double thickness, GeoStrokeStyle style)
    {
        var brush = new SolidColorBrush(color.ToWpf());
        brush.Freeze();

        var pen = new Pen(brush, Math.Max(thickness, 0.4));

        switch (style)
        {
            case GeoStrokeStyle.Dashed:
                pen.DashStyle = new DashStyle(new double[] { 4, 3 }, 0);
                break;

            case GeoStrokeStyle.Dotted:
                pen.DashStyle = new DashStyle(new double[] { 1, 2 }, 0);
                // 点线的默认线头是方形，看起来像小短线，改为圆头更像点
                pen.DashCap = PenLineCap.Round;
                break;
        }

        pen.Freeze();
        return pen;
    }

    // ===== 坐标系与网格 =====

    /// <summary>
    /// 绘制三维坐标系：三个网格平面、三条坐标轴、轴线末端的方向标识与刻度数字。
    ///
    /// <para>轴与网格**不做深度提示**（<c>DepthCue = false</c>）：它们是参考系，
    /// 画得越淡反而越难判断位置；而几何对象做深度提示才有距离感。</para>
    /// </summary>
    private static void DrawCoordinateSystem(DrawingContext dc, RenderContext3D ctx)
    {
        var coord = ctx.CoordinateSystem;
        if (coord == null || !coord.Enabled) return;

        DrawGridPlanes(dc, ctx, coord);

        if (!coord.ShowAxes) return;

        var axisPenX = CreatePen(AxisColor(Axis3D.X, ctx), 1.8 * ctx.ContentScale, GeoStrokeStyle.Solid);
        var axisPenY = CreatePen(AxisColor(Axis3D.Y, ctx), 1.8, GeoStrokeStyle.Solid);
        var axisPenZ = CreatePen(AxisColor(Axis3D.Z, ctx), 1.8, GeoStrokeStyle.Solid);

        DrawAxis(dc, ctx, new Point3D(coord.XMin, 0, 0), new Point3D(coord.XMax, 0, 0), axisPenX);
        DrawAxis(dc, ctx, new Point3D(0, coord.YMin, 0), new Point3D(0, coord.YMax, 0), axisPenY);
        DrawAxis(dc, ctx, new Point3D(0, 0, coord.ZMin), new Point3D(0, 0, coord.ZMax), axisPenZ);

        // 轴名放在正方向末端，帮助判断朝向
        DrawAxisName(dc, ctx, "x", new Point3D(coord.XMax, 0, 0), AxisColor(Axis3D.X, ctx));
        DrawAxisName(dc, ctx, "y", new Point3D(0, coord.YMax, 0), AxisColor(Axis3D.Y, ctx));
        DrawAxisName(dc, ctx, "z", new Point3D(0, 0, coord.ZMax), AxisColor(Axis3D.Z, ctx));

        if (coord.ShowTickLabels)
            DrawTickLabels(dc, ctx, coord);
    }

    private static void DrawGridPlanes(DrawingContext dc, RenderContext3D ctx, CoordinateSystem3D coord)
    {
        DrawGridPlane(dc, ctx, coord, Axis3D.Z, coord.IsGridVisible(Axis3D.Z));
        DrawGridPlane(dc, ctx, coord, Axis3D.Y, coord.IsGridVisible(Axis3D.Y));
        DrawGridPlane(dc, ctx, coord, Axis3D.X, coord.IsGridVisible(Axis3D.X));
    }

    /// <summary>绘制法线为 <paramref name="normalAxis"/> 的那个平面上的网格。</summary>
    private static void DrawGridPlane(DrawingContext dc, RenderContext3D ctx,
        CoordinateSystem3D coord, Axis3D normalAxis, bool visible)
    {
        if (!visible) return;

        var pen = CreatePen(GridColor(ctx), 0.8 * ctx.ContentScale, GeoStrokeStyle.Solid);

        // 平面内的两个轴：法线为 Z 时是 XY 平面，以此类推
        var (axisU, axisV) = normalAxis switch
        {
            Axis3D.Z => (Axis3D.X, Axis3D.Y),
            Axis3D.Y => (Axis3D.X, Axis3D.Z),
            _ => (Axis3D.Y, Axis3D.Z),
        };

        foreach (var value in EnumerateGridValues(coord, axisU))
            DrawGridLine(dc, ctx, pen, normalAxis, axisU, value);

        foreach (var value in EnumerateGridValues(coord, axisV))
            DrawGridLine(dc, ctx, pen, normalAxis, axisV, value);
    }


    /// <summary>画一条穿过 <paramref name="value"/>、位于 <paramref name="planeNormal"/> 平面内的网格线。</summary>
    private static void DrawGridLine(DrawingContext dc, RenderContext3D ctx, Pen pen,
        Axis3D planeNormal, Axis3D lineAxis, double value)
    {
        var coord = ctx.CoordinateSystem;

        // 线沿 lineAxis 方向铺满整个范围，另一维固定在 value 上
        var (lineMin, lineMax) = lineAxis switch
        {
            Axis3D.X => (coord.XMin, coord.XMax),
            Axis3D.Y => (coord.YMin, coord.YMax),
            _ => (coord.ZMin, coord.ZMax),
        };

        var a = PointOnPlane(planeNormal, lineAxis, value, lineMin);
        var b = PointOnPlane(planeNormal, lineAxis, value, lineMax);

        if (Projection3D.TryProjectSegment(ctx.Camera, ctx.Viewport, a, b, out var sa, out var sb, out _))
            dc.DrawLine(pen, sa.ToWpf(), sb.ToWpf());
    }



    private static void DrawAxis(DrawingContext dc, RenderContext3D ctx, Point3D from, Point3D to, Pen pen)
    {
        if (Projection3D.TryProjectSegment(ctx.Camera, ctx.Viewport, from, to,
                out var screenA, out var screenB, out _))
            dc.DrawLine(pen, screenA.ToWpf(), screenB.ToWpf());
    }

    private static void DrawAxisName(DrawingContext dc, RenderContext3D ctx, string name,
        Point3D anchor, Color color)
    {
        if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, anchor, out var screen, out _))
            return;

        var text = new FormattedText(name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            LabelTypeface, 13 * ctx.ContentScale, new SolidColorBrush(color.ToWpf()), 1.0);

        dc.DrawText(text, new Point(screen.X + 6 * ctx.ContentScale, screen.Y - 6 * ctx.ContentScale));
    }

    private static void DrawTickLabels(DrawingContext dc, RenderContext3D ctx, CoordinateSystem3D coord)
    {
        var brush = new SolidColorBrush(ctx.LabelColor.ToWpf());
        brush.Freeze();

        DrawTickLabelsForAxis(dc, ctx, brush, coord, Axis3D.X);
        DrawTickLabelsForAxis(dc, ctx, brush, coord, Axis3D.Y);
        DrawTickLabelsForAxis(dc, ctx, brush, coord, Axis3D.Z);
    }

    private static void DrawTickLabelsForAxis(DrawingContext dc, RenderContext3D ctx, Brush brush,
        CoordinateSystem3D coord, Axis3D axis)
    {
        // 只标主刻度：全部标上在范围稍大时就会糊成一片
        var (min, max) = coord.GetRange(axis);
        var ticks = CoordinateSystem3D.BuildTicks(
            min, max, coord.TickInterval, coord.GetCustomTicks(axis), showAllTicks: false);

        foreach (var value in ticks)
        {
            // 轴上的刻度值：另外两维取 0
            var anchor = axis switch
            {
                Axis3D.X => new Point3D(value, 0, 0),
                Axis3D.Y => new Point3D(0, value, 0),
                _ => new Point3D(0, 0, value),
            };

            if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, anchor, out var screen, out _))
                continue;

            var text = new FormattedText(
                CoordinateSystem3D.FormatTick(value),
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                LabelTypeface,
                10.5 * ctx.ContentScale,
                brush,
                1.0);

            dc.DrawText(text, new Point(screen.X + 5, screen.Y + 3));
        }
    }


}

