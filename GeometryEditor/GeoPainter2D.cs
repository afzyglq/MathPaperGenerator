using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using CoreColor = MathPaperGenerator.Core.Color;
using CorePoint = MathPaperGenerator.Core.Point;
using CoreSize = MathPaperGenerator.Core.Size;
using GeoPrimitive2D = MathPaperGenerator.Core.GeoPrimitive2D;
using Polyline2DPrimitive = MathPaperGenerator.Core.Polyline2DPrimitive;
using Path2DPrimitive = MathPaperGenerator.Core.Path2DPrimitive;
using Ellipse2DPrimitive = MathPaperGenerator.Core.Ellipse2DPrimitive;
using Label2DPrimitive = MathPaperGenerator.Core.Label2DPrimitive;
using GeoLineStyle2D = MathPaperGenerator.Core.GeoLineStyle2D;
using GeoLabelPlacement = MathPaperGenerator.Core.GeoLabelPlacement;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 2D 图元的 **WPF 绘制后端**（平台相关部分）。
///
/// <para>与 3D 的 <c>ScenePainter3D</c> 对称：内核只发射"画什么"，
/// 这里负责"怎么画到 WPF 上"。手机端会有对应的 Avalonia/Skia 后端，
/// 两者消费**同一份图元**，因此两端结果天然一致。</para>
///
/// <para><b>两处必须由后端承担、不能进内核的职责</b>：</para>
/// <list type="number">
/// <item><description><b>字体度量</b>：标签要放在锚点的左上角，得先知道文字多宽多高。
/// 内核只给语义位置（<see cref="GeoLabelPlacement"/>），实际偏移在这里按本平台字体算出。</description></item>
/// <item><description><b>矢量轮廓</b>：文字经 <c>BuildGeometry</c> 转成路径再画，
/// 而不是直接 <c>DrawText</c>。这样产出的图片里只有路径、不携带字体引用，
/// 打印/XPS 时无须嵌入字体（否则会因个别字体无法嵌入而打印失败）。</description></item>
/// </list>
/// </summary>
internal static class GeoPainter2D
{
    /// <summary>把一批图元画到 <paramref name="dc"/> 上。</summary>
    public static void Paint(DrawingContext dc, IEnumerable<GeoPrimitive2D> primitives, GeometryCanvas canvas)
    {
        foreach (var primitive in primitives)
        {
            // 裁剪是按图元声明的（函数曲线要裁到坐标系可见范围）
            var clip = primitive.Clip;

            if (clip is { } rect)
            {
                dc.PushClip(new RectangleGeometry(new Rect(
                    rect.X, rect.Y, Math.Max(rect.Width, 1), Math.Max(rect.Height, 1))));
            }

            try
            {
                PaintOne(dc, primitive, canvas);
            }
            finally
            {
                if (clip != null) dc.Pop();
            }
        }
    }

    private static void PaintOne(DrawingContext dc, GeoPrimitive2D primitive, GeometryCanvas canvas)
    {
        switch (primitive)
        {
            case Polyline2DPrimitive polyline:
                PaintPolyline(dc, polyline);
                break;

            case Path2DPrimitive path:
                PaintPath(dc, path);
                break;

            case Ellipse2DPrimitive ellipse:
                PaintEllipse(dc, ellipse);
                break;

            case Label2DPrimitive label:
                PaintLabel(dc, label, canvas);
                break;
        }
    }

    /// <summary>
    /// 多段路径：所有折线放进**同一个**几何里一次绘制。
    ///
    /// <para>这一点与迁移前一致，且是必需的：逐段绘制会让虚线在每段重新起头，
    /// 函数曲线会变成一堆碎片而不是一条连续虚线。</para>
    /// </summary>
    private static void PaintPath(DrawingContext dc, Path2DPrimitive primitive)
    {
        if (primitive.Figures.Count == 0) return;

        var geometry = new StreamGeometry();

        using (var gc = geometry.Open())
        {
            foreach (var figure in primitive.Figures)
            {
                gc.BeginFigure(ToWpf(figure[0]), primitive.FillColor != null, false);
                gc.PolyLineTo(figure.Skip(1).Select(ToWpf).ToList(), primitive.Thickness > 0, false);
            }
        }

        geometry.Freeze();

        dc.DrawGeometry(
            primitive.FillColor is { } fill ? CreateFrozenBrush(fill) : null,
            primitive.Thickness > 0 ? CreatePen(primitive) : null,
            geometry);
    }

    // ===== 平台类型转换（桌面端专用）=====

    /// <summary>内核颜色 → WPF 颜色。</summary>
    public static Color ToWpf(this CoreColor color) => Color.FromArgb(color.A, color.R, color.G, color.B);

    /// <summary>WPF 颜色 → 内核颜色。</summary>
    public static CoreColor ToCore(this Color color) => CoreColor.FromArgb(color.A, color.R, color.G, color.B);

    /// <summary>WPF 点 → 内核点。</summary>
    public static CorePoint ToCore(this Point point) => new(point.X, point.Y);

    /// <summary>WPF 尺寸 → 内核尺寸。</summary>
    public static CoreSize ToCore(this Size size) => new(size.Width, size.Height);

    private static Point ToWpf(CorePoint point) => new(point.X, point.Y);

    // ===== 绘制实现 =====

    private static void PaintPolyline(DrawingContext dc, Polyline2DPrimitive primitive)
    {
        if (primitive.Points.Length == 0) return;

        var geometry = new StreamGeometry();

        using (var gc = geometry.Open())
        {
            gc.BeginFigure(ToWpf(primitive.Points[0]), primitive.FillColor != null, primitive.Closed);
            gc.PolyLineTo(primitive.Points.Skip(1).Select(ToWpf).ToList(), primitive.Thickness > 0, false);
        }

        geometry.Freeze();

        dc.DrawGeometry(
            primitive.FillColor is { } fill ? CreateFrozenBrush(fill) : null,
            primitive.Thickness > 0 ? CreatePen(primitive) : null,
            geometry);
    }

    private static void PaintEllipse(DrawingContext dc, Ellipse2DPrimitive primitive)
    {
        // WPF 的 DrawEllipse 直接用 double 半径，无需额外图元类型
        var center = new Point(primitive.Center.X, primitive.Center.Y);

        dc.DrawEllipse(
            primitive.FillColor is { } fill ? CreateFrozenBrush(fill) : null,
            primitive.Thickness > 0 ? CreatePen(primitive) : null,
            center,
            primitive.RadiusX,
            primitive.RadiusY);
    }

    private static void PaintLabel(DrawingContext dc, Label2DPrimitive primitive, GeometryCanvas canvas)
    {
        if (string.IsNullOrEmpty(primitive.Text)) return;

        // 图元里的字号是**最终值**（内核已按显示缩放补偿过），因此这里用不缩放的排版入口 ——
        // 否则会缩放两次，导出到文档时文字会明显偏大。
        //
        // 颜色沿用画布的前景笔刷：当前所有 2D 标签都是前景色（与迁移前一致）。
        // 若将来出现彩色标签，这里需按 primitive.Color 另建笔刷。
        var text = canvas.FormatTextFinal(primitive.Text, primitive.FontSize);
        var origin = ResolveLabelOrigin(text, primitive);

        canvas.DrawText(dc, text, origin);
    }

    /// <summary>
    /// 按语义位置算出文字左上角坐标。
    ///
    /// <para>数值与迁移前的 <c>GeoPoint.GetLabelOffset</c> 逐项一致 ——
    /// 迁移期的硬要求是"渲染结果不能变"，因此这里刻意照抄原值而不是顺手调整。</para>
    /// </summary>
    private static Point ResolveLabelOrigin(FormattedText text, Label2DPrimitive primitive)
    {
        var anchor = primitive.Anchor;

        var placement = primitive.Placement switch
        {
            GeoLabelPlacement.TopLeft => new Vector(-text.Width - 4, -text.Height - 2),
            GeoLabelPlacement.TopRight => new Vector(4, -text.Height - 2),
            GeoLabelPlacement.BottomLeft => new Vector(-text.Width - 4, 2),
            GeoLabelPlacement.BottomRight => new Vector(4, 2),
            GeoLabelPlacement.Right => new Vector(6, -text.Height / 2),
            GeoLabelPlacement.Left => new Vector(-text.Width - 6, -text.Height / 2),
            GeoLabelPlacement.Below => new Vector(-text.Width / 2, 4),
            GeoLabelPlacement.Above => new Vector(-text.Width / 2, -text.Height - 2),
            GeoLabelPlacement.Center => new Vector(-text.Width / 2, -text.Height / 2),
            _ => default,
        };

        // 微调偏移是**叠加**在语义位置之上的（见 TextOffset 的说明）
        var offset = placement + new Vector(primitive.TextOffset.X, primitive.TextOffset.Y);

        return new Point(anchor.X + offset.X, anchor.Y + offset.Y);
    }

    /// <summary>
    /// 建画笔。虚线间距按线宽换算（WPF 的 <c>DashStyle</c> 以线宽为单位），
    /// 因此放大导出时虚线的疏密会随线宽一致缩放，不会"线粗了但还是那么密的虚线"。
    /// </summary>
    private static Pen CreatePen(GeoPrimitive2D primitive)
    {
        var pen = new Pen(CreateFrozenBrush(primitive.Color), Math.Max(primitive.Thickness, 0.1))
        {
            DashStyle = primitive.Style switch
            {
                GeoLineStyle2D.Dashed => new DashStyle(new[] { 5.0, 3.0 }, 0),
                GeoLineStyle2D.Dotted => new DashStyle(new[] { 1.0, 2.0 }, 0),
                _ => DashStyles.Solid,
            },
        };

        pen.Freeze();
        return pen;
    }

    /// <summary>
    /// 建笔刷并冻结：冻结后的笔刷可跨线程共享且渲染更快。
    /// （WPF 的约定：不可变对象标记为 frozen 后跳过变更通知与校验。）
    /// </summary>
    private static SolidColorBrush CreateFrozenBrush(CoreColor color)
    {
        var brush = new SolidColorBrush(color.ToWpf());
        brush.Freeze();
        return brush;
    }
}
