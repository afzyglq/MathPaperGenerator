using System.Windows;
using System.Windows.Media;
using Point = MathPaperGenerator.Core.Point;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 让 WPF 的 <see cref="DrawingContext"/> 直接接受**内核几何点**的扩展重载。
///
/// <para><b>为什么需要它</b>：画布（以及其它桌面绘制代码）内部统一使用内核坐标
/// （模型层的坐标就是内核类型），但 WPF 的绘制 API 只接受 <c>System.Windows.Point</c>。
/// 若在每个绘制调用处手写转换，改动面很大且容易漏；用扩展重载把转换收进一处，
/// **调用点一行都不用改** —— 重载解析会自动选中这里的版本（传入 WPF 点时，
/// 实例方法优先级更高，仍走原来的路径）。</para>
///
/// <para>转换只发生在真正的边界：这里就是"内核坐标 → 具体绘图 API"的落点，
/// 与 <c>GeoPainter2D</c> 的职责相同，只是后者处理图元、这里处理画布的临时叠加层
/// （选择框、预览虚线、吸附提示等）。</para>
/// </summary>
internal static class CanvasDrawExtensions
{
    public static void DrawLine(this DrawingContext dc, Pen pen, Point start, Point end) =>
        dc.DrawLine(pen, ToWpf(start), ToWpf(end));

    public static void DrawEllipse(this DrawingContext dc, Brush? brush, Pen? pen,
        Point center, double radiusX, double radiusY) =>
        dc.DrawEllipse(brush, pen, ToWpf(center), radiusX, radiusY);

    public static void DrawText(this DrawingContext dc, FormattedText text, Point origin) =>
        dc.DrawText(text, ToWpf(origin));

    /// <summary>矩形命中判断也接受内核点（框选时用模型坐标直接判断，无需转换）。</summary>
    public static bool Contains(this Rect rect, Point point) => rect.Contains(ToWpf(point));

    private static System.Windows.Point ToWpf(Point point) => new(point.X, point.Y);
}
