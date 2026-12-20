using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 三维坐标系：三条坐标轴、三个网格平面、刻度与标签，以及 X/Y/Z 三个方向的范围。
///
/// <para>与 2D 的 <c>CoordinateSystem</c> 是并列关系而不是继承关系——两者共享的只是"范围 + 刻度 + 开关"
/// 这套概念，具体字段（2D 有 <c>Origin</c>/<c>Scale</c> 的屏幕映射，3D 没有）差异太大，
/// 强行继承只会得到一个谁都不合适的基类。</para>
///
/// <para><b>本类不含任何跨次缓存状态</b>：刻度由静态 <see cref="BuildTicks"/> 每次重算，
/// 因此可以安全地被多处渲染复用（这一点与 2D 的 <c>CoordinateSystem</c> 一致，
/// 也是"复用离屏画布"能成立的前提）。</para>
/// </summary>
public class CoordinateSystem3D
{
    /// <summary>
    /// 单个方向上允许的刻度数量上限。
    ///
    /// <para>与 2D 的 <c>BuildTicks</c> 保持同样的护栏：脚本里写下
    /// <c>range x[-1000000,1000000] tick 0.0001</c> 这种组合会生成上亿个刻度，
    /// 直接把渲染拖到假死。上限生效时按范围均匀取样，而不是简单截断
    /// （截断会让画面只画出一小段刻度，看起来像渲染坏了）。</para>
    /// </summary>
    public const int MaxTickCount = 400;

    /// <summary>未显示全部刻度时，几条细网格线合并为一条主网格线。</summary>
    public const int MajorTickStride = 5;

    /// <summary>坐标系总开关。</summary>
    public bool Enabled { get; set; } = true;

    public double XMin { get; set; } = -5;
    public double XMax { get; set; } = 5;
    public double YMin { get; set; } = -5;
    public double YMax { get; set; } = 5;
    public double ZMin { get; set; } = -5;
    public double ZMax { get; set; } = 5;

    /// <summary>刻度与网格的间隔。</summary>
    public double TickInterval { get; set; } = 1;

    /// <summary>
    /// 是否绘制全部刻度。
    /// <para>为 true 时按 <see cref="TickInterval"/> 画满；为 false 时只画主刻度
    /// （间隔 × <see cref="MajorTickStride"/>），避免大范围下网格糊成一片。</para>
    /// </summary>
    public bool ShowAllTicks { get; set; }

    /// <summary>是否显示刻度数字。</summary>
    public bool ShowTickLabels { get; set; } = true;

    /// <summary>是否绘制三条坐标轴。</summary>
    public bool ShowAxes { get; set; } = true;

    /// <summary>是否绘制 XY 平面网格（俯视时的"地面"）。</summary>
    public bool ShowGridXY { get; set; } = true;

    /// <summary>是否绘制 XZ 平面网格。</summary>
    public bool ShowGridXZ { get; set; }

    /// <summary>是否绘制 YZ 平面网格。</summary>
    public bool ShowGridYZ { get; set; }

    /// <summary>自定义 X 刻度（非空时优先于自动生成）。</summary>
    public List<double> CustomXTicks { get; set; } = new();

    /// <summary>自定义 Y 刻度。</summary>
    public List<double> CustomYTicks { get; set; } = new();

    /// <summary>自定义 Z 刻度。</summary>
    public List<double> CustomZTicks { get; set; } = new();

    /// <summary>三个方向的范围中心，用于自动取景。</summary>
    public Point3D Center => new((XMin + XMax) / 2, (YMin + YMax) / 2, (ZMin + ZMax) / 2);

    /// <summary>范围对角线的长度，用作自动取景时"该退多远"的尺度依据。</summary>
    public double Diagonal => new Vector3D(XMax - XMin, YMax - YMin, ZMax - ZMin).Length;

    /// <summary>坐标原点的世界坐标（三条轴的交点）。</summary>
    public Point3D Origin => new(0, 0, 0);

    /// <summary>
    /// 复制一份坐标系。
    ///
    /// <para><b>渲染方必须使用副本</b>：3D 渲染过程中的取景、自适应等步骤会改写范围类字段，
    /// 若直接把工程数据／脚本解析结果交给渲染，就会出现"导出一次就把保存的数据改了"——
    /// 这正是 2D 那边 <c>GeoRenderHelper</c> 已经踩过并修掉的坑。</para>
    /// </summary>
    public CoordinateSystem3D Clone() => new()
    {
        Enabled = Enabled,
        XMin = XMin,
        XMax = XMax,
        YMin = YMin,
        YMax = YMax,
        ZMin = ZMin,
        ZMax = ZMax,
        TickInterval = TickInterval,
        ShowAllTicks = ShowAllTicks,
        ShowTickLabels = ShowTickLabels,
        ShowAxes = ShowAxes,
        ShowGridXY = ShowGridXY,
        ShowGridXZ = ShowGridXZ,
        ShowGridYZ = ShowGridYZ,
        // 刻度列表必须复制为新列表：共享引用会让调用方的后续修改串到这边
        CustomXTicks = new List<double>(CustomXTicks ?? new List<double>()),
        CustomYTicks = new List<double>(CustomYTicks ?? new List<double>()),
        CustomZTicks = new List<double>(CustomZTicks ?? new List<double>()),
    };

    /// <summary>取指定方向的范围（min, max）。</summary>
    public (double Min, double Max) GetRange(Axis3D axis) => axis switch
    {
        Axis3D.X => (XMin, XMax),
        Axis3D.Y => (YMin, YMax),
        _ => (ZMin, ZMax),
    };

    /// <summary>该方向上是否需要绘制网格。</summary>
    public bool IsGridVisible(Axis3D normalAxis) => Enabled && normalAxis switch
    {
        Axis3D.Z => ShowGridXY,
        Axis3D.Y => ShowGridXZ,
        _ => ShowGridYZ,
    };

    /// <summary>取该方向的自定义刻度列表。</summary>
    public List<double> GetCustomTicks(Axis3D axis) => axis switch
    {
        Axis3D.X => CustomXTicks,
        Axis3D.Y => CustomYTicks,
        _ => CustomZTicks,
    };

    /// <summary>
    /// 生成某方向的刻度值（升序、落在范围内、数量不超过 <see cref="MaxTickCount"/>）。
    ///
    /// <para>自定义刻度优先；否则按 <paramref name="interval"/> 均匀生成。
    /// 间隔非法（≤0 或非有限值）时返回空列表而不是抛异常——范围与间隔都来自用户脚本，
    /// 一个笔误不应该让整张图渲染失败。</para>
    /// </summary>
    public static List<double> BuildTicks(double min, double max, double interval,
        IReadOnlyList<double>? custom, bool showAllTicks)
    {
        var result = new List<double>();

        if (!double.IsFinite(min) || !double.IsFinite(max) || min >= max)
            return result;

        if (custom != null && custom.Count > 0)
        {
            foreach (var value in custom)
            {
                if (double.IsFinite(value) && value >= min && value <= max)
                    result.Add(value);
            }

            result.Sort();
            return LimitCount(result, min, max);
        }

        if (!double.IsFinite(interval) || interval <= 0)
            return result;

        // 未显示全部刻度时只画主刻度，避免大范围下网格线糊成一片
        var step = showAllTicks ? interval : interval * MajorTickStride;
        if (!double.IsFinite(step) || step <= 0) return result;

        // 刻度索引用 double 而不是 int：
        // tick 很小、range 很大时（例如 range x[-1000000,1000000] tick 0.0001）
        // min/step 会达到 10^10，强转为 int 会**静默溢出**，产出的刻度看起来正常但完全错位
        // —— 这正是本护栏本该防住的情形。
        var firstIndex = Math.Ceiling(min / step);
        var lastIndex = Math.Floor(max / step);

        if (!double.IsFinite(firstIndex) || !double.IsFinite(lastIndex))
            return SampleEvenly(min, max, MaxTickCount);

        // 索引本身超出可靠浮点精度时同样放弃索引法，退化为按范围均匀取样
        if (Math.Abs(firstIndex) > 1e15 || Math.Abs(lastIndex) > 1e15)
            return SampleEvenly(min, max, MaxTickCount);

        var count = lastIndex - firstIndex + 1;
        if (count <= 0) return result;

        if (count > MaxTickCount)
        {
            // 均匀取样而不是截断：截断会让画面只画出一小段刻度，看起来像渲染故障
            var stride = Math.Ceiling(count / MaxTickCount);

            for (var i = firstIndex; i <= lastIndex; i += stride)
                result.Add(i * step);

            return result;
        }

        for (var i = firstIndex; i <= lastIndex; i++)
        {
            var value = i * step;

            // 归零极小量，避免 -0.0000000001 之类印成 "-0"
            if (Math.Abs(value) < step * 1e-9) value = 0;
            result.Add(value);
        }

        return result;
    }

    /// <summary>按范围均匀取样固定数量的刻度（索引法失效时的兜底路径）。</summary>
    private static List<double> SampleEvenly(double min, double max, int count)
    {
        var result = new List<double>(count);

        if (count <= 1)
        {
            result.Add(min);
            return result;
        }

        var span = max - min;
        for (var i = 0; i < count; i++)
            result.Add(min + span * i / (count - 1));

        return result;
    }

    /// <summary>刻度值的显示文本（整数不带小数点，小数最多 6 位且去掉尾随零）。</summary>
    public static string FormatTick(double value)
    {
        if (!double.IsFinite(value)) return string.Empty;

        var rounded = Math.Round(value, 6);

        // 必须先处理零：Math.Round(-1e-10, 6) 得到的是**负零**，
        // 而 (-0.0).ToString() 会打印成 "-0"，在坐标轴上非常刺眼。
        if (rounded == 0) return "0";

        if (Math.Abs(rounded - Math.Round(rounded)) < 1e-9)
            return Math.Round(rounded).ToString(CultureInfo.InvariantCulture);

        return rounded.ToString("0.######", CultureInfo.InvariantCulture);
    }

    /// <summary>把刻度数量压到上限内（自定义刻度过多时按比例抽样，保留首尾）。</summary>
    private static List<double> LimitCount(List<double> ticks, double min, double max)
    {
        if (ticks.Count <= MaxTickCount) return ticks;

        var stride = (int)Math.Ceiling(ticks.Count / (double)MaxTickCount);
        var limited = ticks.Where((_, i) => i % stride == 0).ToList();

        // 保证范围两端仍有刻度，否则网格看起来像没铺满
        if (limited.Count == 0 || Math.Abs(limited[^1] - ticks[^1]) > 1e-9)
            limited.Add(ticks[^1]);

        return limited.Where(v => v >= min && v <= max).ToList();
    }
}

/// <summary>坐标轴方向。</summary>
public enum Axis3D
{
    X,
    Y,
    Z,
}
