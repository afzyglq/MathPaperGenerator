namespace MathPaperGenerator.Core;

/// <summary>
/// 2D 线型（与 <c>System.Windows.Media.DashStyle</c> 无关的便携表示）。
///
/// <para>各平台后端把它翻成自己的虚线表示：WPF 用 <c>DashStyle</c>，
/// Skia 用 <c>SKPathEffect.CreateDash</c>。虚线间距由后端按线宽推导，
/// 因此这里只表达"实/虚/点"三态，不暴露具体数值 ——
/// 数值一旦进内核，两端就会为了对齐同一个数字而互相牵制。</para>
/// </summary>
public enum GeoLineStyle2D
{
    Solid,
    Dashed,
    Dotted,
}

/// <summary>
/// 文字相对锚点的摆放位置（**语义**，不是像素偏移）。
///
/// <para><b>为什么用语义而不是坐标</b>：文字要放在"点的左上角"就得先知道文字多宽多高，
/// 而这取决于字体度量 —— 属于各平台的渲染细节。若把测得的像素偏移塞进图元，
/// 就等于让内核依赖某个平台的字体引擎，手机端会拿到按桌面字体算出的偏移，
/// 在手机上必然错位。因此内核只说"放在左上角"，由后端用自己的字体度量去摆。</para>
/// </summary>
public enum GeoLabelPlacement
{
    /// <summary>锚点即文字左上角（用 <see cref="GeoPrimitive2D.TextOffset"/> 精确控制时选它）。</summary>
    Explicit,

    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    Left,
    Right,

    /// <summary>水平居中、文字顶边在锚点下方 4 像素（坐标轴刻度数字用它）。</summary>
    Below,

    /// <summary>水平居中、文字底边在锚点上方 2 像素（坐标轴字母 "y" 用它）。</summary>
    Above,

    /// <summary>以锚点为中心（角度标注这类"围着锚点摆"的标签用它）。</summary>
    Center,
}

/// <summary>
/// 2D 待绘制图元。与 3D 的 <c>ScenePrimitive3D</c> 是**并列**概念：
/// 3D 那些要经过投影与深度排序，2D 这些直接落在屏幕坐标上。
///
/// <para><b>为什么 2D 也要走图元</b>：对象若自己拿着平台的绘制 API 画，
/// 就没法两端共用 —— 那不是"同一份逻辑"，而是两份会各自演化的实现。
/// 图元化之后，"画什么、画在哪、什么颜色"是共用的，
/// 只有"怎么落到具体 API"这一薄层各写一次。</para>
///
/// <para>坐标一律是**屏幕坐标**（已由 <see cref="GeometryEditor.RenderContext2D"/> 换算），
/// 因此图元本身不含坐标系信息，后端拿来即可画。</para>
/// </summary>
public abstract class GeoPrimitive2D
{
    /// <summary>描边颜色。</summary>
    public Color Color { get; set; }

    /// <summary>描边线宽（已含平台的缩放补偿）。</summary>
    public double Thickness { get; set; } = 1;

    /// <summary>线型。</summary>
    public GeoLineStyle2D Style { get; set; } = GeoLineStyle2D.Solid;

    /// <summary>可选填充色；<c>null</c> 表示只描边不填充。</summary>
    public Color? FillColor { get; set; }

    /// <summary>
    /// 可选裁剪区域（屏幕坐标）。<c>null</c> 表示不裁剪。
    ///
    /// <para>函数曲线必须裁剪到坐标系的可见范围：超出范围的采样值（如 <c>y=1/x</c> 在原点附近）
    /// 会画到画布之外，不裁剪会污染相邻区域甚至拖慢绘制。</para>
    /// </summary>
    public Rect2D? Clip { get; set; }
}

/// <summary>
/// 多段**互不相连**的折线（一次绘制）。
///
/// <para><b>为什么需要它</b>：函数曲线与隐函数等值线天然是许多分离的短段
/// （采样遇到无穷大要断开、等值线在网格单元间互不相连）。
/// 若把它们拆成成千上万个两点折线，会有两个问题：① 每个图元一次绘制调用，性能差；
/// ② **虚线会在每一段重新起头**，看上去是一堆碎片而不是一条虚线。</para>
///
/// <para>把它们放在同一个图元里交给后端一次绘制，就与迁移前"整条 PathGeometry 一次画"
/// 的效果完全一致，虚线也连续。</para>
/// </summary>
public sealed class Path2DPrimitive : GeoPrimitive2D
{
    /// <summary>各条折线的点序列（每条内部相连，条与条之间不相连）。</summary>
    public List<Point[]> Figures { get; } = new();

    public void AddFigure(Point[] points)
    {
        if (points.Length >= 2) Figures.Add(points);
    }
}

/// <summary>
/// 折线 / 多边形 / 圆弧。**用同一个类型表达三种形状**：
/// 圆弧与椭圆弧在内核里离散成折线，闭合即多边形。
///
/// <para>这样做的收益是后端的绘制路径只有几条（画折线、填多边形、量文字），
/// 而不是每加一种几何形状就要求两端各实现一次；
/// 代价是弧线在极端放大下能看出是折线 —— 因此离散分辨率按"屏幕尺度"取，
/// 见 <see cref="GeometryEditor.RenderContext2D.CurveSegments"/>。</para>
/// </summary>
public sealed class Polyline2DPrimitive : GeoPrimitive2D
{
    public Point[] Points { get; set; } = Array.Empty<Point>();

    /// <summary>是否闭合（首尾相连）。闭合且设置了 <see cref="GeoPrimitive2D.FillColor"/> 时即为多边形。</summary>
    public bool Closed { get; set; }
}

/// <summary>
/// 圆 / 轴对齐椭圆。
///
/// <para>只支持轴对齐：倾斜的椭圆在内核里离散成折线（<see cref="Polyline2DPrimitive"/>），
/// 因为"旋转椭圆"在两端的最短绘制路径不同（WPF 用变换、Skia 用变换矩阵），
/// 而离散成折线后两端结果完全一致。</para>
/// </summary>
public sealed class Ellipse2DPrimitive : GeoPrimitive2D
{
    public Point Center { get; set; }

    public double RadiusX { get; set; }

    public double RadiusY { get; set; }
}

/// <summary>
/// 文字标签。位置是**语义的**（见 <see cref="GeoLabelPlacement"/>），
/// 由后端按自己的字体度量摆放。
/// </summary>
public sealed class Label2DPrimitive : GeoPrimitive2D
{
    public string Text { get; set; } = string.Empty;

    /// <summary>锚点（屏幕坐标）。</summary>
    public Point Anchor { get; set; }

    public GeoLabelPlacement Placement { get; set; } = GeoLabelPlacement.Explicit;

    /// <summary>
    /// 在 <see cref="Placement"/> 算出的位置之上再叠加的微调偏移。
    ///
    /// <para><b>为什么是叠加而不是二选一</b>：坐标轴的刻度数字、原点记号等位置的间距是
    /// 逐像素调过的（例如"右对齐再左移 2 像素"），若只能选预设位置就无法精确表达，
    /// 迁移时会不可避免地出现几像素偏差。叠加之后，预设负责语义、偏移负责微调，
    /// 两端都能得到与迁移前一致的像素位置。</para>
    /// </summary>
    public Vector TextOffset { get; set; }

    public double FontSize { get; set; } = 14;

    /// <summary>是否用矢量轮廓而不是字体绘制（打印时避免嵌入字体依赖）。</summary>
    public bool OutlineGlyphs { get; set; }
}
