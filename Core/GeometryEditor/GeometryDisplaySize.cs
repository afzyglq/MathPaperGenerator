using MathPaperGenerator.Core;

// GeometryEditData 当初从桌面工程搬进内核时**保留了原命名空间**（调用点零改动 ✓），
// 因此这里要显式引入 ✓
using MathPaperGenerator.Editor;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 几何图片在文档中占用的显示尺寸规则（**全项目单一来源**）。
///
/// <para><b>为什么必须共用</b>：这条规则同时被三处使用 ——
/// 几何图片容器决定自己占多大、导出时反推"内容缩放补偿系数"、脚本窗口给出建议宽度。
/// 三处只要有一处不同，就会出现"图画得越大、点标越小"这类观感缺陷，
/// 而且很难定位（图形本身是对的，只是线宽/字号的比例不对）。</para>
///
/// <para>原实现放在桌面端 <c>GeometryCanvas</c> 里（那里带 WPF 依赖），
/// 手机端也需要同一规则，因此搬到内核。桌面端的同名方法现在转调这里，
/// **数值与行为逐字保持一致**。</para>
/// </summary>
public static class GeometryDisplaySize
{
    /// <summary>显示宽度下限（太小则图看不清）。</summary>
    public const double MinWidth = 120;

    /// <summary>显示宽度上限（太大则文档排版被挤坏）。</summary>
    public const double MaxWidth = 320;

    /// <summary>显示高度上限。</summary>
    public const double MaxHeight = 200;

    /// <summary>内容尺寸异常时的兜底显示尺寸。</summary>
    public static readonly (double Width, double Height) Fallback = (250, 160);

    /// <summary>
    /// 按内容宽高算出文档中的显示宽高：宽度钳到 [120, 320]，超过高度上限时**按比例压回**
    /// （保证不变形），内容尺寸非法时回退到兜底值。
    /// </summary>
    public static (double Width, double Height) Compute(double contentWidth, double contentHeight)
    {
        if (!(contentWidth > 0) || !(contentHeight > 0)) return Fallback;

        var width = Math.Min(Math.Max(contentWidth, MinWidth), MaxWidth);
        var height = width * contentHeight / contentWidth;

        if (height > MaxHeight)
        {
            height = MaxHeight;
            width = height * contentWidth / contentHeight;
        }

        return (width, height);
    }

    /// <summary>
    /// 按**几何内容**算出文档中的显示尺寸（两端共用的单一来源）。
    ///
    /// <para>与 <see cref="Compute"/> 的分工：后者只做钳制与比例换算，内容宽高由调用方给；
    /// 这里负责**把内容宽高算出来** —— 用同一套自动适配收集图元、取包围盒、两侧各留 12 的边距 ✓
    /// （桌面端 `GetExportSuggestedWidth` → `GetDisplaySize(包围盒 + 24)` 就是这个规则 ✓）。</para>
    ///
    /// <para><b>为什么必须共用</b>：调用方各算各的（或用画布尺寸凑）会得到不同结果 ✗ ——
    /// 表现为"同一份几何图在文档里大小不一"，而且极难定位 ✓</para>
    /// </summary>
    public static (double Width, double Height) SuggestFor(
        GeometryEditData data,
        double canvasWidth = 700,
        double canvasHeight = 500)
    {
        if (data == null || data.Dimension != GeometryDimension.TwoD)
            return Compute(canvasWidth, canvasHeight);

        // 与渲染侧同一条铁律：先**克隆**坐标系再适配（AutoFitToCanvas 会改写 Origin/Scale，
        // 直接改会污染已保存的几何数据 ✗），漏掉适配则图元坐标退化成"数学值当像素用" ✗
        var coord = data.Coord.Clone();
        if (coord.AutoFit) coord.AutoFitToCanvas(canvasWidth, canvasHeight);

        var context = new RenderContext2D(
            data.UseMathCoords,
            new Size(canvasWidth, canvasHeight),
            Color.FromRgb(0, 0, 0),
            fontSize: 14,
            scale: 1,
            mathToScreen: p => coord.ToScreen(p.X, p.Y),
            mathBounds: new MathBounds2D(coord.XMin, coord.XMax, coord.YMin, coord.YMax));

        var primitives = new List<GeoPrimitive2D>();

        coord.Collect(context, primitives);
        foreach (var function in data.Functions) function.Collect(context, primitives);
        foreach (var item in data.Objects) item.Collect(context, primitives);

        var (min, max) = Bounds(primitives, canvasWidth, canvasHeight);

        // +24 = 两侧各留 12（与桌面端 GetDisplaySize(bounds + 24) 同值 ✓）
        return Compute(
            Math.Max(max.X - min.X, 1) + 24,
            Math.Max(max.Y - min.Y, 1) + 24);
    }

    /// <summary>图元包围盒（无有效点时回退为整块画布）。</summary>
    private static (Point Min, Point Max) Bounds(
        IReadOnlyList<GeoPrimitive2D> primitives,
        double canvasWidth,
        double canvasHeight)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        void Include(Point point)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return;

            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }

        foreach (var primitive in primitives)
        {
            switch (primitive)
            {
                case Polyline2DPrimitive polyline:
                    foreach (var point in polyline.Points) Include(point);
                    break;

                case Path2DPrimitive path:
                    foreach (var figure in path.Figures)
                        foreach (var point in figure) Include(point);
                    break;

                case Ellipse2DPrimitive ellipse:
                    Include(new Point(ellipse.Center.X - ellipse.RadiusX, ellipse.Center.Y - ellipse.RadiusY));
                    Include(new Point(ellipse.Center.X + ellipse.RadiusX, ellipse.Center.Y + ellipse.RadiusY));
                    break;

                case Label2DPrimitive label:
                    Include(label.Anchor);
                    break;
            }
        }

        if (!double.IsFinite(minX) || !double.IsFinite(minY))
            return (new Point(0, 0), new Point(canvasWidth, canvasHeight));

        return (new Point(minX, minY), new Point(maxX, maxY));
    }

    /// <summary>
    /// 内容缩放补偿系数：内容按 1:1 渲染后再缩小到显示宽度时，线宽与字号要按此放大，
    /// 否则"图缩小了、线也跟着变细"。
    ///
    /// <para>取值方式与桌面端一致：用"带外边距的内容宽度 ÷ 显示宽度"，
    /// 其中外边距固定 12（两侧各 12）。</para>
    /// </summary>
    public static double ComputeContentScale(double contentWidth, double contentHeight, double padding = 12)
    {
        var probeWidth = contentWidth + padding * 2;
        var probeHeight = contentHeight + padding * 2;

        var (displayWidth, _) = Compute(probeWidth, probeHeight);

        return probeWidth / Math.Max(displayWidth, 1);
    }
}
