using System;
using System.Globalization;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 吸附设置：位置网格吸附、角度吸附、缩放吸附，以及当前工作平面。
///
/// <para><b>为什么吸附是这个子系统的一等公民</b>：本功能的用户痛点是"3D 功能一般的人
/// 很难精准画出图形"。纯靠鼠标手感给不出 <c>(1,2,3)</c> 这种整齐坐标，
/// 因此精度由三件事共同保证：<b>吸附</b>（把落点对齐到网格/角度）、
/// <b>变换手柄的轴向约束</b>（一次只改一个分量）、以及<b>数值面板</b>（直接键入精确值）。
/// 三者缺一，用户就只能眼看着图"差一点点"却调不回来。</para>
/// </summary>
public sealed class SnapSettings
{
    /// <summary>位置吸附开关（默认开启：新画图时几乎总希望落在整点上）。</summary>
    public bool PositionSnapEnabled { get; set; } = true;

    /// <summary>位置吸附步长（世界单位）。</summary>
    public double PositionStep { get; set; } = 1.0;

    /// <summary>角度吸附开关（默认关闭：旋转到任意角度是常见需求，不宜默认被吸住）。</summary>
    public bool AngleSnapEnabled { get; set; }

    /// <summary>角度吸附步长（度）。</summary>
    public double AngleStepDegrees { get; set; } = 15.0;

    /// <summary>缩放吸附开关。</summary>
    public bool ScaleSnapEnabled { get; set; }

    /// <summary>缩放吸附步长。</summary>
    public double ScaleStep { get; set; } = 0.25;

    /// <summary>当前工作平面：鼠标落点会投射到这个平面上。</summary>
    public WorkPlane WorkPlane { get; set; } = WorkPlane.XY;

    /// <summary>工作平面沿法线方向的偏移（即"平面高度"），随拾取点更新。</summary>
    public double WorkPlaneOffset { get; set; }

    /// <summary>把世界坐标的落点吸附到网格。</summary>
    public Point3D SnapPosition(Point3D point)
    {
        if (!PositionSnapEnabled || !(PositionStep > 0))
            return point;

        return new Point3D(
            SnapTo(point.X, PositionStep),
            SnapTo(point.Y, PositionStep),
            SnapTo(point.Z, PositionStep));
    }

    /// <summary>
    /// 拖拽用的**磁吸**式吸附：只在该值**接近**网格点时吸过去，否则原样返回。
    ///
    /// <para><b>为什么不直接用量化（<see cref="SnapPosition"/>）</b>：量化会无条件把坐标改成最近的
    /// 整数倍，于是拖动时出现"死区 + 跳变" —— 物体先要拖过半个步长才会动，越过后又一次性跳整整一个步长。
    /// 步长为 1、视图放大到每单位两三百像素时，死区就是一两百像素、跳变也是，
    /// 用户感受正是"拖半天不动，然后突然飞快地窜过去"。</para>
    ///
    /// <para>磁吸式则只在靠近网格点时"锁定"一下，其余时间严格 1:1 跟手 ——
    /// 既保住了"能精确落到格点上"，又不再有死区。</para>
    /// </summary>
    /// <param name="radius">
    /// 吸附半径（世界单位）。调用方按当前"每像素世界单位"换算，
    /// 使吸附手感以**像素**为单位保持恒定，不随缩放变化。
    /// </param>
    public double SnapValueMagnetic(double value, double radius)
    {
        if (!PositionSnapEnabled || !(PositionStep > 0) || !(radius > 0))
            return value;

        var snapped = SnapTo(value, PositionStep);

        return Math.Abs(value - snapped) <= radius ? snapped : value;
    }

    /// <summary>把角度吸附到步长的整数倍。</summary>
    public double SnapAngle(double degrees)
    {
        if (!AngleSnapEnabled || !(AngleStepDegrees > 0))
            return degrees;

        return SnapTo(degrees, AngleStepDegrees);
    }

    /// <summary>把缩放系数吸附到步长的整数倍。</summary>
    public double SnapScale(double scale)
    {
        if (!ScaleSnapEnabled || !(ScaleStep > 0))
            return scale;

        return SnapTo(scale, ScaleStep);
    }

    /// <summary>状态栏文本：让用户随时知道"现在点下去会落在哪、会不会被吸住"。</summary>
    public string Describe()
    {
        var plane = PlaneDisplayName(WorkPlane);
        var position = PositionSnapEnabled
            ? $"网格吸附 {Format(PositionStep)}"
            : "网格吸附关";

        var angle = AngleSnapEnabled
            ? $"角度吸附 {Format(AngleStepDegrees)}°"
            : "角度吸附关";

        return $"工作平面 {plane} · {position} · {angle}";
    }

    public SnapSettings Clone() => new()
    {
        PositionSnapEnabled = PositionSnapEnabled,
        PositionStep = PositionStep,
        AngleSnapEnabled = AngleSnapEnabled,
        AngleStepDegrees = AngleStepDegrees,
        ScaleSnapEnabled = ScaleSnapEnabled,
        ScaleStep = ScaleStep,
        WorkPlane = WorkPlane,
        WorkPlaneOffset = WorkPlaneOffset,
    };

    /// <summary>工作平面的中文名（状态栏与工具栏共用，避免两处写法不一致）。</summary>
    public static string PlaneDisplayName(WorkPlane plane) => plane switch
    {
        WorkPlane.XY => "XOY (垂直 Z)",
        WorkPlane.XZ => "XOZ (垂直 Y)",
        _ => "YOZ (垂直 X)",
    };

    /// <summary>工作平面的短名（工具栏按钮上用的紧凑形式）。</summary>
    public static string PlaneShortName(WorkPlane plane) => plane switch
    {
        WorkPlane.XY => "XOY",
        WorkPlane.XZ => "XOZ",
        _ => "YOZ",
    };

    /// <summary>
    /// 按步长取整。
    /// 结果若为负零则归一为正零——负零在数值面板里会显示成 "-0"，看着像错的。
    /// </summary>
    private static double SnapTo(double value, double step)
    {
        if (!double.IsFinite(value)) return value;

        var snapped = Math.Round(value / step) * step;

        if (snapped == 0) return 0;
        return snapped;
    }

    internal static string Format(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
