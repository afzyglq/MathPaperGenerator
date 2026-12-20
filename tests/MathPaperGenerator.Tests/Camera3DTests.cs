using System;
using System.Windows.Media.Media3D;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="Camera3D"/> 的回归测试。
///
/// <para>重点锁住三类容易"看起来能跑、实际已经歪了"的问题：</para>
/// <list type="number">
/// <item>基向量退化：俯仰角接近 ±90° 时若不做限制，右向量会变成零向量，
/// 之后所有投影坐标都会变成 NaN（表现为整屏空白，且不报错）；</item>
/// <item>环绕/缩放本该保持支点不动，一旦算错，用户每转一次视角图形就整体漂移，
/// 长时间操作后彻底找不回原来的位置；</item>
/// <item>预设视角的方向约定（本次采用 Z 轴向上、与数学作图一致），
/// 一旦搞反，俯视图/前视图会变成镜像或倒置，而"能显示"这一点不会暴露它。</item>
/// </list>
///
/// <para>纯数学，不需要 STA。</para>
/// </summary>
public class Camera3DTests
{
    /// <summary>
    /// 默认相机的朝向必须与默认位置**自洽**（看向原点附近）。
    ///
    /// <para>这条曾经是错的：相机在 <c>(22,-22,16)</c> 而 <c>Yaw = -45</c>，
    /// 朝向恰好反向 —— 后果是新建场景与所有 <c>#geo3d</c> 脚本块渲染成一张空白图，
    /// 且不报任何错误。相机"朝哪看"是这类唯一实现里最容易写错、也最难察觉的一处。</para>
    /// </summary>
    [Fact]
    public void 默认相机看向原点()
    {
        var camera = new Camera3D();

        // 聚焦点应当落在原点附近（视距约 35，容差取视距的 ~8%）。
        // 不要求精确等于原点：默认俯仰角取的是整数 30°，
        // 而 (22,-22,16) 指向原点所需的精确俯仰是 27.2°，差值约 1.7 个世界单位，
        // 表现在画面上是"略微不在正中"——这是可以接受的，而"背对原点"不是。
        var focus = camera.FocusPoint;
        var focusLength = new Vector3D(focus.X, focus.Y, focus.Z).Length;

        Assert.True(focusLength < 3.0,
            $"默认聚焦点应接近原点，实际为 ({focus.X:0.##}, {focus.Y:0.##}, {focus.Z:0.##})");

        // 朝向必须与"从相机指向原点"的方向一致（夹角为锐角）
        var toOrigin = new Point3D(0, 0, 0) - camera.Position;
        toOrigin.Normalize();

        Assert.True(Vector3D.DotProduct(camera.Forward, toOrigin) > 0.9,
            "默认相机的朝向必须指向原点，否则场景会渲染成空白");
    }

    private const double Tolerance = 1e-9;

    [Fact]
    public void 基向量两两正交且为单位向量()
    {
        var camera = new Camera3D { Yaw = -37, Pitch = 21 };

        var forward = camera.Forward;
        var right = camera.Right;
        var up = camera.Up;

        Assert.Equal(1, forward.Length, 6);
        Assert.Equal(1, right.Length, 6);
        Assert.Equal(1, up.Length, 6);

        Assert.Equal(0, Vector3D.DotProduct(forward, right), 6);
        Assert.Equal(0, Vector3D.DotProduct(forward, up), 6);
        Assert.Equal(0, Vector3D.DotProduct(right, up), 6);
    }

    [Fact]
    public void 俯仰角被限制_基向量不会退化成NaN()
    {
        var camera = new Camera3D();

        // 连续向同一方向猛拖，意图越过正上方（与 WorldUp 共线）
        for (int i = 0; i < 50; i++)
            camera.Fly(0, 10);

        Assert.True(camera.Pitch <= Camera3D.PitchLimit + Tolerance,
            $"俯仰角应在 {Camera3D.PitchLimit} 以内，实际 {camera.Pitch}");

        var right = camera.Right;
        Assert.True(double.IsFinite(right.X) && double.IsFinite(right.Y) && double.IsFinite(right.Z),
            "接近俯视时右向量不应变成 NaN");
        Assert.True(right.Length > 0.99, $"右向量应保持单位长度，实际 {right.Length}");

        // 反向同理
        for (int i = 0; i < 100; i++)
            camera.Fly(0, -10);

        Assert.True(camera.Pitch >= -Camera3D.PitchLimit - Tolerance);
        Assert.True(camera.Right.Length > 0.99);
    }

    [Fact]
    public void 偏航角被规范到正负180度内()
    {
        var camera = new Camera3D { Yaw = 0 };

        for (int i = 0; i < 20; i++)
            camera.Fly(100, 0);

        Assert.InRange(camera.Yaw, -180, 180);
    }

    /// <summary>环绕的核心不变式：支点不动。否则用户每转一次视角图形就整体漂移。</summary>
    [Fact]
    public void 环绕时支点保持不动()
    {
        var camera = new Camera3D { Position = new Point3D(20, -20, 15), Yaw = -45, Pitch = 30 };
        var focusBefore = camera.FocusPoint;

        for (int i = 0; i < 12; i++)
        {
            camera.Orbit(17, 7);

            var focus = camera.FocusPoint;
            Assert.Equal(focusBefore.X, focus.X, 6);
            Assert.Equal(focusBefore.Y, focus.Y, 6);
            Assert.Equal(focusBefore.Z, focus.Z, 6);
        }
    }

    /// <summary>缩放的核心不变式：支点不动（只推拉相机）。</summary>
    [Fact]
    public void 透视缩放时支点保持不动()
    {
        var camera = new Camera3D { Position = new Point3D(20, -20, 15), Yaw = -45, Pitch = 30 };
        var focusBefore = camera.FocusPoint;

        for (int i = 0; i < 10; i++)
        {
            camera.Zoom(1);

            var focus = camera.FocusPoint;
            Assert.Equal(focusBefore.X, focus.X, 6);
            Assert.Equal(focusBefore.Y, focus.Y, 6);
            Assert.Equal(focusBefore.Z, focus.Z, 6);
        }
    }

    [Fact]
    public void 正交缩放只改正交高度_不移动相机()
    {
        var camera = new Camera3D { IsOrthographic = true, OrthographicHeight = 20 };
        var positionBefore = camera.Position;

        camera.Zoom(1);
        Assert.True(camera.OrthographicHeight < 20, "向外滚动应放大（正交高度变小）");

        camera.Zoom(-1);
        Assert.True(Math.Abs(camera.OrthographicHeight - 20) < 1e-6, "反向滚动应回到原高度");

        Assert.Equal(positionBefore, camera.Position);
    }

    [Fact]
    public void 缩放不会让正交高度变成非正数()
    {
        var camera = new Camera3D { IsOrthographic = true, OrthographicHeight = 1 };

        for (int i = 0; i < 200; i++)
            camera.Zoom(1);

        Assert.True(camera.OrthographicHeight > 0, $"正交高度必须为正，实际 {camera.OrthographicHeight}");
        Assert.True(double.IsFinite(camera.OrthographicHeight));
    }

    [Fact]
    public void WASD位移沿相机自身方向()
    {
        var camera = new Camera3D
        {
            Position = new Point3D(0, 0, 0),
            Yaw = 0,
            Pitch = 0,
            MoveSpeed = 2,
        };

        camera.MoveLocal(forward: 1, right: 0, up: 0);

        // Yaw=0 时朝向 +X
        Assert.Equal(2, camera.Position.X, 6);
        Assert.Equal(0, camera.Position.Y, 6);
        Assert.Equal(0, camera.Position.Z, 6);
    }

    [Theory]
    [InlineData(ViewPreset.Front, 0, 1, 0)]
    [InlineData(ViewPreset.Side, -1, 0, 0)]
    [InlineData(ViewPreset.Top, 0, 0, -1)]
    public void 预设视角的朝向符合约定(ViewPreset preset, double fx, double fy, double fz)
    {
        var camera = new Camera3D();
        camera.ApplyPreset(preset);

        var forward = camera.Forward;

        // 采用 Z 轴向上、右手系：前视图从 -Y 看向 +Y，右视图从 +X 看向 -X，俯视沿 -Z 看。
        // 精度取两位小数：俯视刻意用 89.9°（避开与上方向共线的退化），因此留下约 0.0017 的水平分量。
        Assert.Equal(fx, forward.X, 2);
        Assert.Equal(fy, forward.Y, 2);
        Assert.Equal(fz, forward.Z, 2);
    }

    [Fact]
    public void 预设视角保持聚焦点与距离不变()
    {
        var camera = new Camera3D
        {
            Position = new Point3D(20, -20, 15),
            Yaw = -45,
            Pitch = 30,
            FocusDistance = 40,
        };

        var focusBefore = camera.FocusPoint;

        foreach (ViewPreset preset in Enum.GetValues<ViewPreset>())
        {
            camera.ApplyPreset(preset);

            var focus = camera.FocusPoint;
            Assert.Equal(focusBefore.X, focus.X, 6);
            Assert.Equal(focusBefore.Y, focus.Y, 6);
            Assert.Equal(focusBefore.Z, focus.Z, 6);
            Assert.Equal(40, camera.FocusDistance, 6);
        }
    }

    [Fact]
    public void 正交预设视角下右向量仍有效()
    {
        var camera = new Camera3D();
        camera.ApplyPreset(ViewPreset.Top);

        // 俯视图最容易踩到"与上方向共线"的坑，这里必须仍是有效单位向量
        Assert.True(double.IsFinite(camera.Right.X));
        Assert.True(camera.Right.Length > 0.99);

        // 俯视时屏幕的"上"应对应 +Y（数学作图的直观方向）
        Assert.True(Math.Abs(camera.Up.Y - 1) < 0.01,
            $"俯视图的屏幕上方应对应 +Y，实际 {camera.Up}");
    }

    [Fact]
    public void 像素到世界单位的换算随视距与正交高度单调变化()
    {
        var perspective = new Camera3D { IsOrthographic = false, FocusDistance = 20, FieldOfView = 45 };
        var perspectiveFar = new Camera3D { IsOrthographic = false, FocusDistance = 40, FieldOfView = 45 };

        var near = perspective.WorldUnitsPerPixel(800);
        var far = perspectiveFar.WorldUnitsPerPixel(800);

        Assert.True(near > 0 && far > 0);
        Assert.True(far > near, "视距越远，单个像素对应的世界单位应越大");

        var orthoSmall = new Camera3D { IsOrthographic = true, OrthographicHeight = 10 };
        var orthoLarge = new Camera3D { IsOrthographic = true, OrthographicHeight = 20 };

        Assert.True(orthoLarge.WorldUnitsPerPixel(800) > orthoSmall.WorldUnitsPerPixel(800));
    }

    [Fact]
    public void 克隆出的是独立副本()
    {
        var camera = new Camera3D { Position = new Point3D(1, 2, 3), Yaw = 10, Pitch = 20 };
        var copy = camera.Clone();

        copy.Position = new Point3D(9, 9, 9);
        copy.Yaw = 99;

        Assert.Equal(1, camera.Position.X, 6);
        Assert.Equal(10, camera.Yaw, 6);
    }
}
