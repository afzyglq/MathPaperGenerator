namespace MathPaperGenerator.Core;

/// <summary>
/// 轴对齐矩形（**屏幕坐标**）。用于图元的裁剪区域。
///
/// <para>单独定义而不是借用平台的 <c>Rect</c>：内核不能引用任何平台类型，
/// 而"这块内容要裁剪到哪里"是渲染决策的一部分，必须能跨平台表达。</para>
/// </summary>
public readonly struct Rect2D
{
    public Rect2D(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    public double Right => X + Width;

    public double Bottom => Y + Height;
}

/// <summary>
/// 数学坐标下的可见范围。
///
/// <para>函数曲线、隐函数等值线都需要知道"坐标系当前显示到哪里"：
/// 采样范围、裁剪边界都由它决定。把范围交给内核（而不是让对象去拿坐标系对象），
/// 对象就与坐标系实现解耦了 —— 手机端只要给出同样的范围，曲线就完全一致。</para>
/// </summary>
public readonly struct MathBounds2D
{
    public MathBounds2D(double minX, double maxX, double minY, double maxY)
    {
        MinX = minX;
        MaxX = maxX;
        MinY = minY;
        MaxY = maxY;
    }

    public double MinX { get; }

    public double MaxX { get; }

    public double MinY { get; }

    public double MaxY { get; }

    /// <summary>范围是否可用于采样（非法范围会让采样循环失效，必须提前挡住）。</summary>
    public bool IsValid =>
        double.IsFinite(MinX) && double.IsFinite(MaxX)
        && double.IsFinite(MinY) && double.IsFinite(MaxY)
        && MaxX > MinX && MaxY > MinY;
}
