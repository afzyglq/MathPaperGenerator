using System;
using System.Collections.Generic;
using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 一次渲染所需的全部上下文。对象在 <see cref="GeoObject3D.Collect"/> 时通过它获取
/// 相机、视口、坐标系与配色，**不应**自行保存或修改它。
/// </summary>
public sealed class RenderContext3D
{
    public Camera3D Camera { get; }

    public Size Viewport { get; }

    public CoordinateSystem3D CoordinateSystem { get; }

    /// <summary>默认前景色（对象未指定颜色时使用）。</summary>
    public Color Foreground { get; }

    /// <summary>标签颜色：比前景色略淡，避免文字喧宾夺主。</summary>
    public Color LabelColor { get; }

    /// <summary>当前是否画在浅色底上（导出/打印为白底）。用于选择适配的坐标轴配色。</summary>
    public bool IsLightBackground { get; }

    /// <summary>
    /// 显示缩放补偿系数：线宽、点标、标签字号与偏移都会乘以它。
    ///
    /// <para>用途与取值见构造函数中的说明。**交互视口渲染恒为 1**，
    /// 只有导出到文档时才可能大于 1（因为文档里的图会被缩小显示）。</para>
    /// </summary>
    public double ContentScale { get; }

    /// <summary>着色用的光线方向（指向光源，单位向量）。</summary>
    public Vector3D LightDirection { get; }

    /// <summary>
    /// 直线/射线的延伸长度：取坐标范围对角线的 4 倍。
    /// 用范围推导而不是写死常数，改变 <c>range</c> 后直线会跟着变长。
    /// </summary>
    public double ExtensionLength { get; }

    public Matrix3D View { get; }

    public Matrix3D Projection { get; }

    public RenderContext3D(Camera3D camera, Size viewport, CoordinateSystem3D coord,
        Color foreground, double contentScale = 1)
    {
        Camera = camera;
        Viewport = viewport;
        CoordinateSystem = coord;
        Foreground = foreground;

        // 显示缩放补偿系数：文档里的几何图会按 GetDisplaySize 的规则被缩小显示，
        // 线宽与点标若不做补偿就会跟着一起变细变小（表现为"换个视角后线突然很细"）。
        // 视口渲染恒为 1，只有导出到文档时才取大于 1 的值。
        ContentScale = double.IsFinite(contentScale) && contentScale > 0 ? contentScale : 1;

        // 标签与线条同色：平面几何里点标、刻度数字都是前景色，
        // 立体几何图与它并列排在同一页上时配色必须一致
        LabelColor = foreground;
        IsLightBackground = Luminance(foreground) < 0.5;

        // 头部光源（沿视线方向）+ 轻微的上/左上偏移。
        //
        // 纯世界固定光源在用户转到另一侧时会整片变黑——对"插图"来说不可接受；
        // 纯头部光源又会让球体看起来是一个平圆。折中方案是头部光源加一点偏移，
        // 这样任意视角下图形都保持可读，同时保留立体感。
        var light = -camera.Forward + camera.Up * 0.45 - camera.Right * 0.3;
        if (light.LengthSquared < 1e-18) light = new Vector3D(0, 0, 1);
        light.Normalize();
        LightDirection = light;

        View = camera.GetViewMatrix();
        Projection = camera.GetProjectionMatrix(viewport.Width <= 0 ? 1 : viewport.Width / viewport.Height);

        ExtensionLength = Math.Max(coord.Diagonal, 1) * 4;
    }

    /// <summary>把颜色按比例向目标色混合，用于生成标签色等派生色。</summary>
    internal static Color Blend(Color source, Color target, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);

        return Color.FromArgb(
            source.A,
            (byte)(source.R + (target.R - source.R) * amount),
            (byte)(source.G + (target.G - source.G) * amount),
            (byte)(source.B + (target.B - source.B) * amount));
    }

    internal static double Luminance(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
}