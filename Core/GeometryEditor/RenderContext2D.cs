using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 一次 2D 渲染所需的全部上下文（**平台无关**）。
///
/// <para>与 3D 的 <c>RenderContext3D</c> 对称：对象在 <c>Collect</c> 时通过它取配色、
/// 画布尺寸与坐标映射，**不应**自行保存或修改它。</para>
///
/// <para><b>它替代了什么</b>：改造前 2D 对象的签名是
/// <c>Render(DrawingContext dc, GeometryCanvas canvas)</c> —— 直接把一个 WPF 控件当参数，
/// 于是模型层离不开 WPF。实测对象真正从画布取的只有 7 个成员
/// （坐标模式、画笔工厂、文本排版、尺寸、前景色），本类只保留其中**与平台无关**的部分：
/// 画笔与文本排版交给后端，坐标映射交给 <see cref="ToScreen"/>。</para>
/// </summary>
public sealed class RenderContext2D
{
    /// <summary>
    /// 是否按数学坐标绘制（y 轴朝上）。
    ///
    /// <para>它是 2D 侧影响面最大的一个开关（原实现里被引用 22 次）：
    /// 坐标轴与函数曲线走数学坐标，而自由绘制的图元直接存屏幕坐标。
    /// 把判断收敛进 <see cref="ToScreen"/> 之后，各处只需统一调用一次，
    /// 不必再各自写 <c>UseMathCoords ? ... : ...</c>。</para>
    /// </summary>
    public bool UseMathCoords { get; }

    /// <summary>画布/视口尺寸（屏幕坐标）。函数曲线的采样范围与裁剪边界会用到。</summary>
    public Size Viewport { get; }

    /// <summary>前景色（对象未指定颜色时使用）。</summary>
    public Color Foreground { get; }

    /// <summary>默认标签字号。</summary>
    public double FontSize { get; }

    /// <summary>
    /// 显示缩放补偿系数：线宽、点标半径与字号都会乘以它。
    ///
    /// <para>与 3D 的 <c>ContentScale</c> 同理：交互视口恒为 1，
    /// 只有导出到文档时才可能大于 1（文档里的图会被缩小显示，
    /// 不做补偿就会"换个尺寸后线条突然很细"）。</para>
    /// </summary>
    public double Scale { get; }

    /// <summary>
    /// 曲线离散化的段数（圆、椭圆、圆弧转成折线时使用）。
    ///
    /// <para>弧线在图元层面统一用折线表达（见 <c>Polyline2DPrimitive</c> 的说明），
    /// 因此需要一个分辨率上限。默认值取"肉眼在大图下也看不出折角"的量级。</para>
    /// </summary>
    public int CurveSegments { get; }

    private readonly Func<Point, Point>? _mathToScreen;

    /// <summary>
    /// 构造上下文。
    /// </summary>
    /// <param name="mathToScreen">
    /// 数学坐标 → 屏幕坐标的映射（由坐标系提供）。
    ///
    /// <para><b>为什么是委托而不是坐标系对象</b>：2D 的 <c>CoordinateSystem</c> 当前还在桌面工程，
    /// 内核不能引用它。本步骤先把 2D 渲染改造成"发射图元"，
    /// 待坐标系随模型层一并迁入内核后，这个委托就可以换成直接引用 ——
    /// 对外只暴露 <see cref="ToScreen"/>，所以那次替换不会波及任何调用点。</para>
    ///
    /// <para>为 <c>null</c> 时数学坐标模式下将原样返回屏幕坐标，
    /// 便于在没有坐标系的场景（如纯脚本预览）下也能工作。</para>
    /// </param>
    public RenderContext2D(
        bool useMathCoords,
        Size viewport,
        Color foreground,
        double fontSize = 14,
        double scale = 1,
        int curveSegments = 72,
        Func<Point, Point>? mathToScreen = null,
        MathBounds2D? mathBounds = null)
    {
        UseMathCoords = useMathCoords;
        Viewport = viewport;
        Foreground = foreground;
        FontSize = fontSize > 0 ? fontSize : 14;
        Scale = double.IsFinite(scale) && scale > 0 ? scale : 1;
        CurveSegments = curveSegments >= 8 ? curveSegments : 8;
        _mathToScreen = mathToScreen;
        MathBounds = mathBounds;
    }

    /// <summary>
    /// 数学坐标下的可见范围（未提供时为 <c>null</c>）。
    ///
    /// <para>函数曲线与隐函数等值线靠它决定采样范围与裁剪边界 ——
    /// 这样对象不必认识坐标系类型，只要范围一致，两端画出的曲线就一致。</para>
    /// </summary>
    public MathBounds2D? MathBounds { get; }

    /// <summary>
    /// 把点换算到屏幕坐标：数学坐标模式下走坐标系映射，否则原样返回。
    ///
    /// <para>这是 2D 对象唯一需要的坐标入口 —— 统一走它，
    /// 就不会再出现"某个对象忘了判断坐标模式"的错位。</para>
    /// </summary>
    public Point ToScreen(Point point) =>
        UseMathCoords && _mathToScreen != null ? _mathToScreen(point) : point;

    /// <summary>便利重载：按 <paramref name="x"/>、<paramref name="y"/> 换算。</summary>
    public Point ToScreen(double x, double y) => ToScreen(new Point(x, y));

    /// <summary>
    /// 强制按数学坐标映射（不受 <see cref="UseMathCoords"/> 影响）。
    ///
    /// <para>函数曲线属于"永远画在数学坐标系里"的对象：它按坐标系的可见范围采样，
    /// 因此映射必须始终生效 —— 原实现直接调用 <c>coord.ToScreen(...)</c>，与坐标模式开关无关。
    /// 若走 <see cref="ToScreen"/>，在屏幕坐标模式下曲线会被画到错误的位置。</para>
    /// </summary>
    public Point MapMathToScreen(Point mathPoint) => _mathToScreen?.Invoke(mathPoint) ?? mathPoint;

    /// <summary>
    /// 把**数学长度**换算成屏幕长度（圆半径、椭圆半轴等）。
    ///
    /// <para>做法是把原点与"沿某轴偏移该长度后的点"都映射一次、再取两点距离，
    /// 而**不是**去乘坐标系的比例系数 —— 这样即使映射在两个方向上比例不同（各向异性），
    /// 结果仍然正确；也不要求内核认识坐标系类型。</para>
    ///
    /// <para>屏幕坐标模式下长度无需换算，原样返回。</para>
    /// </summary>
    /// <param name="origin">长度的起点（数学坐标）。</param>
    /// <param name="length">数学长度。</param>
    /// <param name="alongX">true 沿 x 轴取长度，false 沿 y 轴。</param>
    public double ToScreenLength(Point origin, double length, bool alongX = true)
    {
        if (!UseMathCoords || _mathToScreen == null) return length;

        var start = ToScreen(origin);
        var probe = ToScreen(alongX
            ? new Point(origin.X + length, origin.Y)
            : new Point(origin.X, origin.Y + length));

        return (probe - start).Length;
    }

    /// <summary>便利重载：按 <paramref name="x"/>、<paramref name="y"/> 指定长度起点。</summary>
    public double ToScreenLength(double x, double y, double length, bool alongX = true) =>
        ToScreenLength(new Point(x, y), length, alongX);

    /// <summary>补偿后的线宽（对象声明的基础线宽 × <see cref="Scale"/>）。</summary>
    public double ScaledThickness(double thickness) => thickness * Scale;

    /// <summary>补偿后的字号。</summary>
    public double ScaledFontSize(double fontSize) => fontSize * Scale;
}
