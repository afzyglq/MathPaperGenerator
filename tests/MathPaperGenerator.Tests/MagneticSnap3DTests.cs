using MathPaperGenerator.GeometryEditor3D;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 拖动吸附的回归测试。
///
/// <para>用户报告的原始现象是"拖动一个点：前几秒拖不动，然后瞬间快速移动"。
/// 根因不是灵敏度，而是**量化式吸附的死区 + 跳变**：物体当前在网格点上时，
/// 必须先拖过半个步长才会动，越过后又一次性跳整整一格。
/// 步长 1、视图放大到每单位两三百像素时，死区与跳变都是几百像素。</para>
/// </summary>
public class MagneticSnap3DTests
{
    private static SnapSettings GridSnap() => new()
    {
        PositionSnapEnabled = true,
        PositionStep = 1,
    };

    /// <summary>
    /// 死区回归（核心用例）：物体**不在**网格点附近时，很小的拖动必须产生很小的位移。
    ///
    /// <para>量化式吸附在这里给出的是"要么不动、要么跳一整格"——
    /// 0.5 与 0.51 会被量化成 0 与 1（差 1.0），也就是把 0.01 的拖动放大成 1.0 的位移。</para>
    /// </summary>
    [Fact]
    public void 小幅拖动只产生小幅位移()
    {
        var snap = GridSnap();
        const double radius = 0.05;

        // 0.5 距最近的网格点（0 或 1）都有 0.5，远在吸附半径之外
        var before = snap.SnapValueMagnetic(0.5, radius);
        var after = snap.SnapValueMagnetic(0.51, radius);

        Assert.Equal(0.01, after - before, 9);
    }

    /// <summary>靠近网格点时必须吸过去，否则"精确落到格点上"的能力就丢了。</summary>
    [Fact]
    public void 靠近网格点时吸附到格点()
    {
        var snap = GridSnap();

        Assert.Equal(1.0, snap.SnapValueMagnetic(0.97, 0.05), 9);
        Assert.Equal(1.0, snap.SnapValueMagnetic(1.02, 0.05), 9);
        Assert.Equal(2.0, snap.SnapValueMagnetic(1.96, 0.05), 9);
    }

    /// <summary>吸附是局部的：一旦离开半径就立刻恢复跟手，不能"粘住不放"。</summary>
    [Fact]
    public void 离开半径后立即恢复跟手()
    {
        var snap = GridSnap();
        const double radius = 0.05;

        // 从格点 1.0 连续向外拖：1.02 仍吸住，1.2 必须变成原值
        Assert.Equal(1.0, snap.SnapValueMagnetic(1.02, radius), 9);
        Assert.Equal(1.2, snap.SnapValueMagnetic(1.2, radius), 9);
        Assert.Equal(1.5, snap.SnapValueMagnetic(1.5, radius), 9);
    }

    /// <summary>关闭吸附后完全不干预。</summary>
    [Fact]
    public void 关闭吸附时始终原值()
    {
        var snap = new SnapSettings { PositionSnapEnabled = false, PositionStep = 1 };

        Assert.Equal(1.02, snap.SnapValueMagnetic(1.02, 0.5), 9);
        Assert.Equal(0.5, snap.SnapValueMagnetic(0.5, 0.5), 9);
    }

    /// <summary>半径为零或步长非法时不应改变原值（防御性）。</summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void 半径非正时不吸附(double radius)
    {
        var snap = GridSnap();

        Assert.Equal(1.02, snap.SnapValueMagnetic(1.02, radius), 9);
    }

    /// <summary>步长非正时不吸附（避免除零与无意义的量化）。</summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(-2.0)]
    public void 步长非正时不吸附(double step)
    {
        var snap = new SnapSettings { PositionSnapEnabled = true, PositionStep = step };

        Assert.Equal(1.234, snap.SnapValueMagnetic(1.234, 0.1), 9);
    }

    /// <summary>
    /// 连续拖动过程中位移必须**单调且连续**：不允许出现"多拖了一点、位移反而变小"，
    /// 也不允许出现"拖一点、跳一大段"。后者正是量化式吸附的典型表现。
    /// </summary>
    [Fact]
    public void 连续拖动位移单调且不跳变()
    {
        var snap = GridSnap();
        const double radius = 0.05;

        var previous = snap.SnapValueMagnetic(0.4, radius);
        const double rawStep = 0.005;
        var maxMovement = 0.0;

        for (var i = 1; i <= 200; i++)
        {
            var value = 0.4 + i * rawStep;
            var current = snap.SnapValueMagnetic(value, radius);

            // 单调不减
            Assert.True(current >= previous - 1e-9,
                $"位置 {value:0.###} 处出现回退：{previous:0.###} → {current:0.###}");

            var movement = current - previous;
            maxMovement = Math.Max(maxMovement, movement);

            // 单步位移的上界是"原始步长 + 吸附半径"：进入磁吸区时最多跳一个半径
            //（约 10 像素，几乎察觉不到）。量化式吸附在这里会跳**整整一个步长**，
            // 那才是用户报告的"瞬间快速移动"。
            Assert.True(movement <= rawStep + radius + 1e-9,
                $"位置 {value:0.###} 处出现跳变：单步位移 {movement:0.####}");

            previous = current;
        }

        // 整段扫下来，任何单步跳变都应远小于一个网格步长
        Assert.True(maxMovement < 0.2,
            $"最大单步跳变为 {maxMovement:0.####}，已接近一个网格步长（{snap.PositionStep}）——"
            + "说明又退回了会『跳一整格』的量化式吸附");
    }
}
