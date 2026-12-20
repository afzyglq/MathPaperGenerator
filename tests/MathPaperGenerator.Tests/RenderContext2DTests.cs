using System;
using MathPaperGenerator.Core;
using MathPaperGenerator.GeometryEditor;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 2D 便携渲染上下文与图元契约。
///
/// <para>这些用例守的是**两端一致性的地基**：手机端的绘制后端会直接依赖这些语义
/// （坐标映射、缩放补偿、图元默认值）。一旦这里的行为被改动而没被发现，
/// 两端就会悄悄画出不一样的图 —— 而且是在各自的平台上"看着都正常"的那种不一样。</para>
/// </summary>
public class RenderContext2DTests
{
    private static RenderContext2D Create(
        bool useMathCoords = false,
        Func<Point, Point>? mapper = null,
        double fontSize = 14,
        double scale = 1,
        int curveSegments = 72) =>
        new(useMathCoords, new Size(800, 600), Color.Black,
            fontSize, scale, curveSegments, mapper);

    /// <summary>屏幕坐标模式下不得做任何换算（自由绘制的图元存的就是屏幕坐标）。</summary>
    [Fact]
    public void 屏幕坐标模式下原样返回()
    {
        var ctx = Create(useMathCoords: false, mapper: p => new Point(p.X * 100, p.Y * 100));

        var result = ctx.ToScreen(new Point(3, 4));

        Assert.Equal(new Point(3, 4), result);
    }

    /// <summary>数学坐标模式下必须走映射（y 轴朝上是这里的关键差别）。</summary>
    [Fact]
    public void 数学坐标模式下走映射()
    {
        // 模拟"原点在画布中心、y 轴朝上"的常见映射
        var ctx = Create(useMathCoords: true, mapper: p => new Point(400 + p.X, 300 - p.Y));

        var result = ctx.ToScreen(new Point(10, 20));

        Assert.Equal(new Point(410, 280), result);
    }

    /// <summary>
    /// 没有映射（如纯脚本预览）时不得抛异常 —— 调用方会按"无坐标系"处理，
    /// 静默崩溃在这里的代价是整个预览白屏。
    /// </summary>
    [Fact]
    public void 数学坐标模式但无映射时不抛异常()
    {
        var ctx = Create(useMathCoords: true, mapper: null);

        var result = ctx.ToScreen(new Point(7, 8));

        Assert.Equal(new Point(7, 8), result);
    }

    /// <summary>
    /// 数学长度的换算：屏幕模式下长度不动；数学模式下按映射后的两点距离算。
    ///
    /// <para>用"映射两点"而不是"乘比例系数"的收益在这里体现：各向异性映射（x、y 比例不同）
    /// 下结果依然正确。</para>
    /// </summary>
    [Fact]
    public void 数学长度按映射换算()
    {
        // x 方向每单位 2 像素、y 方向每单位 3 像素（刻意各向异性）
        var ctx = Create(useMathCoords: true, mapper: p => new Point(p.X * 2, p.Y * 3));

        Assert.Equal(20, ctx.ToScreenLength(new Point(0, 0), 10));                    // 沿 x
        Assert.Equal(30, ctx.ToScreenLength(new Point(0, 0), 10, alongX: false));     // 沿 y
    }

    /// <summary>屏幕坐标模式下长度不换算（自由图元存的就是屏幕像素）。</summary>
    [Fact]
    public void 屏幕模式下长度不换算()
    {
        var ctx = Create(useMathCoords: false, mapper: p => new Point(p.X * 100, p.Y * 100));

        Assert.Equal(7, ctx.ToScreenLength(new Point(0, 0), 7));
    }

    /// <summary>无映射时长度原样返回，不得抛异常。</summary>
    [Fact]
    public void 无映射时长度原样返回()
    {
        var ctx = Create(useMathCoords: true, mapper: null);

        Assert.Equal(4.5, ctx.ToScreenLength(new Point(1, 2), 4.5));
    }

    /// <summary>缩放补偿必须真的生效：导出到文档时线宽与字号会一起放大。</summary>
    [Fact]
    public void 缩放补偿作用于线宽与字号()
    {
        var ctx = Create(scale: 2.5);

        Assert.Equal(5, ctx.ScaledThickness(2));
        Assert.Equal(35, ctx.ScaledFontSize(14));
    }

    /// <summary>
    /// 非法参数要被挡掉而不是传下去：缩放为 0/负数/NaN 会让"线条消失"或"字号为负"，
    /// 这类失败在绘图代码里根本看不出原因。
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(double.NaN)]
    public void 非法缩放退化为1(double scale)
    {
        var ctx = Create(scale: scale);

        Assert.Equal(1, ctx.Scale);
    }

    /// <summary>离散段数要有下限：小于 8 段时圆会明显变成多边形。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-10)]
    public void 离散段数有下限(int segments)
    {
        var ctx = Create(curveSegments: segments);

        Assert.Equal(8, ctx.CurveSegments);
    }

    /// <summary>非法字号同样要退化，避免标签以 0 号字"消失"。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void 非法字号退化为默认值(double fontSize)
    {
        var ctx = Create(fontSize: fontSize);

        Assert.Equal(14, ctx.FontSize);
    }

    /// <summary>
    /// 图元默认值必须稳定：两端后端都按这些默认值渲染，
    /// 默认值一旦变动而没被察觉，就会表现成"某些线突然变粗/变成虚线"。
    /// </summary>
    [Fact]
    public void 图元默认值稳定()
    {
        var line = new Polyline2DPrimitive();
        Assert.Equal(GeoLineStyle2D.Solid, line.Style);
        Assert.Equal(1, line.Thickness);
        Assert.Null(line.FillColor);
        Assert.False(line.Closed);
        Assert.Empty(line.Points);

        var label = new Label2DPrimitive();
        Assert.Equal(GeoLabelPlacement.Explicit, label.Placement);
        Assert.Equal(14, label.FontSize);
        Assert.Equal(string.Empty, label.Text);
    }

    /// <summary>
    /// 图元坐标是屏幕坐标，必须能原样携带负值与小数（画布外的裁剪由后端负责）。
    /// </summary>
    [Fact]
    public void 图元可承载任意屏幕坐标()
    {
        var line = new Polyline2DPrimitive
        {
            Points = new[] { new Point(-12.5, 0.25), new Point(1e4, -1e4) },
        };

        Assert.Equal(-12.5, line.Points[0].X);
        Assert.Equal(-1e4, line.Points[1].Y);
    }
}
