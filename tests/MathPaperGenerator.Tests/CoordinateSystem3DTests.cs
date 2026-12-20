using System;
using System.Collections.Generic;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="CoordinateSystem3D"/> 的回归测试。
///
/// <para>重点在刻度生成：它的上限护栏如果退化成"截断"，画面会只画出一小段刻度，
/// 看起来像渲染坏了而不是参数问题；而如果索引溢出，产出的刻度**看起来正常但完全错位**。
/// 这两种都属于"不报错但结果错"的情形，必须由测试钉住。</para>
/// </summary>
public class CoordinateSystem3DTests
{
    [Fact]
    public void 按间隔生成刻度_覆盖整个范围()
    {
        var ticks = CoordinateSystem3D.BuildTicks(-5, 5, 1, null, showAllTicks: true);

        Assert.Equal(11, ticks.Count);
        Assert.Equal(-5, ticks[0], 9);
        Assert.Equal(5, ticks[^1], 9);
    }

    [Fact]
    public void 未显示全部刻度时只生成主刻度()
    {
        // stride = 5，因此 -5 / 0 / 5
        var ticks = CoordinateSystem3D.BuildTicks(-5, 5, 1, null, showAllTicks: false);

        Assert.Equal(3, ticks.Count);
        Assert.Equal(-5, ticks[0], 9);
        Assert.Equal(0, ticks[1], 9);
        Assert.Equal(5, ticks[2], 9);
    }

    [Fact]
    public void 自定义刻度优先且只保留范围内的值()
    {
        var custom = new List<double> { 100, 0.5, -0.5, -100 };

        var ticks = CoordinateSystem3D.BuildTicks(-5, 5, 1, custom, showAllTicks: true);

        Assert.Equal(2, ticks.Count);
        Assert.Equal(-0.5, ticks[0], 9);
        Assert.Equal(0.5, ticks[1], 9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void 间隔非法时返回空而不是抛异常(double interval)
    {
        var ticks = CoordinateSystem3D.BuildTicks(-5, 5, interval, null, showAllTicks: true);

        Assert.Empty(ticks);
    }

    [Theory]
    [InlineData(double.NaN, 5)]
    [InlineData(-5, double.NaN)]
    [InlineData(5, -5)]
    [InlineData(3, 3)]
    public void 范围非法时返回空而不是抛异常(double min, double max)
    {
        var ticks = CoordinateSystem3D.BuildTicks(min, max, 1, null, showAllTicks: true);

        Assert.Empty(ticks);
    }

    /// <summary>
    /// 极端参数（tick 极小 + 范围极大）曾会导致索引强转 int 溢出，
    /// 产出的刻度会整体错位。这里同时验证"数量受限"与"仍然覆盖整个范围"。
    /// </summary>
    [Fact]
    public void 极端参数下刻度数量受限且仍覆盖整个范围()
    {
        const double min = -1_000_000;
        const double max = 1_000_000;

        var ticks = CoordinateSystem3D.BuildTicks(min, max, 0.0001, null, showAllTicks: true);

        Assert.NotEmpty(ticks);
        Assert.True(ticks.Count <= CoordinateSystem3D.MaxTickCount,
            $"刻度数量应被限制在 {CoordinateSystem3D.MaxTickCount} 以内，实际 {ticks.Count}");

        // 关键：若是"截断"实现，最后一个刻度会停在范围起点附近（远小于 0.9*max）
        Assert.True(ticks[^1] > max * 0.9,
            $"刻度应均匀覆盖整个范围而不是被截断，实际最后一个刻度为 {ticks[^1]}");
    }

    [Fact]
    public void 刻度值从负到正单调递增()
    {
        var ticks = CoordinateSystem3D.BuildTicks(-3, 3, 0.5, null, showAllTicks: true);

        for (var i = 1; i < ticks.Count; i++)
            Assert.True(ticks[i] > ticks[i - 1], $"第 {i} 个刻度未严格递增");
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(3, "3")]
    [InlineData(2.5, "2.5")]
    [InlineData(-0.0000000001, "0")]   // 归零极小量，避免印成 "-0"
    [InlineData(0.10000000001, "0.1")]
    public void 刻度文本格式(double value, string expected)
    {
        Assert.Equal(expected, CoordinateSystem3D.FormatTick(value));
    }

    [Fact]
    public void 克隆不共享刻度列表()
    {
        var original = new CoordinateSystem3D
        {
            XMin = -3,
            XMax = 4,
            ShowGridXZ = true,
            CustomXTicks = new List<double> { 1, 2 },
        };

        var clone = original.Clone();

        // 改副本不应影响原对象（共享引用会让调用方的后续修改串到另一边）
        clone.CustomXTicks.Add(99);
        clone.XMax = 100;
        clone.ShowGridXZ = false;

        Assert.Equal(2, original.CustomXTicks.Count);
        Assert.Equal(4, original.XMax, 9);
        Assert.True(original.ShowGridXZ);
    }

    [Theory]
    [InlineData(Axis3D.X)]
    [InlineData(Axis3D.Y)]
    [InlineData(Axis3D.Z)]
    public void 取范围与自定义刻度(Axis3D axis)
    {
        var coord = new CoordinateSystem3D
        {
            XMin = -1, XMax = 2,
            YMin = -3, YMax = 4,
            ZMin = -5, ZMax = 6,
        };

        var (min, max) = coord.GetRange(axis);

        var expected = axis switch
        {
            Axis3D.X => (-1.0, 2.0),
            Axis3D.Y => (-3.0, 4.0),
            _ => (-5.0, 6.0),
        };

        Assert.Equal(expected.Item1, min, 9);
        Assert.Equal(expected.Item2, max, 9);
        Assert.NotNull(coord.GetCustomTicks(axis));
    }

    [Fact]
    public void 网格可见性受总开关与分平面开关控制()
    {
        var coord = new CoordinateSystem3D { ShowGridXY = true, ShowGridXZ = false };

        Assert.True(coord.IsGridVisible(Axis3D.Z));    // XY 平面
        Assert.False(coord.IsGridVisible(Axis3D.Y));   // XZ 平面
        Assert.Equal(4, coord.Diagonal > 0 ? 4 : 0);   // 对角线为正值

        coord.Enabled = false;

        Assert.False(coord.IsGridVisible(Axis3D.Z));
    }
}
