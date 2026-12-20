using System;
using System.Windows;
using System.Windows.Media.Media3D;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;
using Point = MathPaperGenerator.Core.Point;
using Size = MathPaperGenerator.Core.Size;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="Projection3D"/> 的回归测试。
///
/// <para>这块是整个 3D 子系统的地基：鼠标落点（屏幕→世界）与绘制（世界→屏幕）
/// 必须是**严格互逆**的两套换算。若两者有一点点不一致，表现就是"点到哪里、
/// 图形画在别处"，而且两边都"看起来正常"，极难定位。因此这里最重要的断言是
/// <see cref="屏幕到世界再投影回屏幕_应回到原点"/> 这条往返一致性。</para>
///
/// <para>纯数学，不涉及 WPF 视觉对象，因此不需要 STA 线程。</para>
/// </summary>
public class Projection3DTests
{
    private static readonly Size Viewport = new(1200, 800);

    /// <summary>往返精度容忍：0.01 像素。理论上接近机器精度，这里留出浮点余量。</summary>
    private const double PixelTolerance = 0.01;

    private static Camera3D CreateCamera(bool orthographic = false) => new()
    {
        Position = new Point3D(12, -18, 9),
        Yaw = -56,
        Pitch = 27,
        IsOrthographic = orthographic,
        OrthographicHeight = 26,
        FocusDistance = 30,
    };

    /// <summary>
    /// 核心不变量：屏幕 → 世界 → 屏幕 必须回到原点。
    ///
    /// <para><b>为什么不是"每个采样点都必须能拾取"</b>：射线与平面求交要求交点在射线**正方向**上。
    /// 相机斜向下看时，屏幕上方射出的射线可能朝上，正交模式下起点甚至已经越过平面——
    /// 这些情况下"拾取不到"是几何上的正确结果，而不是缺陷。
    /// 因此这里对**确实拾取到**的点校验严格互逆，并要求每个平面有足够多的点可拾取，
    /// 避免测试因为"几乎全都拾取不到"而空转通过。</para>
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 屏幕到世界再投影回屏幕_应回到原点(bool orthographic)
    {
        // 覆盖视口四角与中心，避免只测中心而掩盖了纵横比或偏移类错误
        var samples = new[]
        {
            new Point(0, 0),
            new Point(Viewport.Width, 0),
            new Point(0, Viewport.Height),
            new Point(Viewport.Width, Viewport.Height),
            new Point(Viewport.Width / 2, Viewport.Height / 2),
            new Point(321, 654),
        };

        // 每个平面配一个"法线方向分量足够大"的观察位置，让采样点大多能命中该平面
        var setups = new[]
        {
            (Plane: WorkPlane.XY, Eye: new Point3D(8, -14, 20)),
            (Plane: WorkPlane.XZ, Eye: new Point3D(8, -20, 10)),
            (Plane: WorkPlane.YZ, Eye: new Point3D(-20, -9, 10)),
        };

        foreach (var (plane, eye) in setups)
        {
            var camera = new Camera3D { IsOrthographic = orthographic };
            camera.LookFrom(eye, new Point3D(0, 0, 0));

            // 中心射线必然穿过原点，而原点位于三个平面上 → 中心点一定要能拾取到
            var center = new Point(Viewport.Width / 2, Viewport.Height / 2);
            Assert.True(
                Projection3D.TryPickWorkPlane(camera, Viewport, center, plane, 0, out _),
                $"平面 {plane} 的中心点无法拾取（正交={orthographic}）");

            int picked = 0;

            foreach (var screen in samples)
            {
                if (!Projection3D.TryPickWorkPlane(camera, Viewport, screen, plane, 0, out var world))
                    continue;   // 交点落在射线反向或与之平行 —— 几何上的正确结果

                picked++;

                // 落点必须真的在目标平面上
                var normal = Projection3D.GetPlaneNormal(plane);
                var offsetFromPlane = Vector3D.DotProduct(
                    new Vector3D(world.X, world.Y, world.Z), normal);

                Assert.True(Math.Abs(offsetFromPlane) < 1e-6,
                    $"落点不在 {plane} 平面上（面外分量 {offsetFromPlane}）");

                Assert.True(
                    Projection3D.TryWorldToScreen(camera, Viewport, world, out var back, out _),
                    "落点无法投影回屏幕");

                Assert.True(Math.Abs(back.X - screen.X) < PixelTolerance
                         && Math.Abs(back.Y - screen.Y) < PixelTolerance,
                    $"往返不一致：屏幕 {screen} → 世界 {world} → 屏幕 {back}"
                    + $"（正交={orthographic}，平面={plane}）");
            }

            Assert.True(picked >= 3,
                $"平面 {plane} 只有 {picked} 个采样点可拾取，测试近乎空转（正交={orthographic}）");
        }
    }

    [Fact]
    public void 透视相机背后的点不可见()
    {
        var camera = new Camera3D { Position = new Point3D(0, 0, 0), Yaw = 0, Pitch = 0 };

        Assert.False(Projection3D.TryWorldToScreen(
            camera, Viewport, new Point3D(-10, 0, 0), out _, out _));

        Assert.True(Projection3D.TryWorldToScreen(
            camera, Viewport, new Point3D(10, 0, 0), out _, out _));
    }

    [Fact]
    public void 正交相机无透视收缩_等长线段投影等长()
    {
        // 这是"正交视图用于按坐标严谨作图"的前提：同样长度的线段在不同深度上投影长度相同
        var camera = CreateCamera(orthographic: true);
        camera.Position = new Point3D(0, -50, 0);
        camera.Yaw = 90;
        camera.Pitch = 0;

        Assert.True(Projection3D.TryProjectSegment(camera, Viewport,
            new Point3D(-5, 0, 0), new Point3D(5, 0, 0), out var nearA, out var nearB, out _));

        Assert.True(Projection3D.TryProjectSegment(camera, Viewport,
            new Point3D(-5, 40, 0), new Point3D(5, 40, 0), out var farA, out var farB, out _));

        var nearLength = Math.Abs(nearB.X - nearA.X);
        var farLength = Math.Abs(farB.X - farA.X);

        Assert.True(Math.Abs(nearLength - farLength) < 1e-6,
            $"正交投影下不同深度的等长线段投影长度应相同，实际 {nearLength} vs {farLength}");
    }

    [Fact]
    public void 透视相机下近处偏大_体现透视收缩()
    {
        var camera = CreateCamera(orthographic: false);
        camera.Position = new Point3D(0, -50, 0);
        camera.Yaw = 90;
        camera.Pitch = 0;

        Assert.True(Projection3D.TryProjectSegment(camera, Viewport,
            new Point3D(-5, 0, 0), new Point3D(5, 0, 0), out var nearA, out var nearB, out _));

        Assert.True(Projection3D.TryProjectSegment(camera, Viewport,
            new Point3D(-5, 40, 0), new Point3D(5, 40, 0), out var farA, out var farB, out _));

        var nearLength = Math.Abs(nearB.X - nearA.X);
        var farLength = Math.Abs(farB.X - farA.X);

        Assert.True(nearLength > farLength,
            $"透视下近处线段应比远处的投影更长，实际 {nearLength} vs {farLength}");
    }

    /// <summary>
    /// 回归：跨越近裁剪面的线段必须被裁掉相机背后的部分。
    /// 不裁剪时透视除法会把背后的端点投到屏幕反方向，画出一条横穿整个视口的乱线。
    /// </summary>
    [Fact]
    public void 跨越近裁剪面的线段被裁切而不是投出乱线()
    {
        var camera = new Camera3D
        {
            Position = new Point3D(0, 0, 0),
            Yaw = 0,
            Pitch = 0,
            NearPlane = 0.5,
        };

        // 一端在相机后 10 单位，另一端在前 10 单位
        Assert.True(Projection3D.TryProjectSegment(camera, Viewport,
            new Point3D(-10, 0, 0), new Point3D(10, 0, 0),
            out var a, out var b, out var depth));

        Assert.True(double.IsFinite(a.X) && double.IsFinite(a.Y));
        Assert.True(double.IsFinite(b.X) && double.IsFinite(b.Y));

        // 裁切后不应出现"跑到视口外几十倍"的坐标
        Assert.InRange(a.X, -Viewport.Width, Viewport.Width * 2);
        Assert.InRange(a.Y, -Viewport.Height, Viewport.Height * 2);
        Assert.InRange(b.X, -Viewport.Width, Viewport.Width * 2);
        Assert.InRange(b.Y, -Viewport.Height, Viewport.Height * 2);

        Assert.True(double.IsFinite(depth));
    }

    [Fact]
    public void 整段都在相机背后的线段被跳过()
    {
        var camera = new Camera3D
        {
            Position = new Point3D(0, 0, 0),
            Yaw = 0,
            Pitch = 0,
            NearPlane = 0.5,
        };

        Assert.False(Projection3D.TryProjectSegment(camera, Viewport,
            new Point3D(-10, 0, 0), new Point3D(-5, 0, 0), out _, out _, out _));
    }

    [Fact]
    public void 深度随距离单调_越远值越大()
    {
        var camera = new Camera3D { Position = new Point3D(0, 0, 0), Yaw = 0, Pitch = 0 };

        Assert.True(Projection3D.TryWorldToScreen(camera, Viewport, new Point3D(5, 0, 0), out _, out var near));
        Assert.True(Projection3D.TryWorldToScreen(camera, Viewport, new Point3D(50, 0, 0), out _, out var far));

        Assert.True(near < far, $"越远的点 NDC 深度应越大，实际近 {near} 远 {far}");

        // 近裁剪面 → -1，远裁剪面 → +1（本次约定的核心，深度排序依赖它）
        Assert.True(Projection3D.TryWorldToScreen(camera, Viewport,
            new Point3D(camera.NearPlane, 0, 0), out _, out var atNear));
        Assert.True(Projection3D.TryWorldToScreen(camera, Viewport,
            new Point3D(camera.FarPlane, 0, 0), out _, out var atFar));

        Assert.True(Math.Abs(atNear + 1) < 1e-6, $"近裁剪面的 NDC 深度应为 -1，实际 {atNear}");
        Assert.True(Math.Abs(atFar - 1) < 1e-6, $"远裁剪面的 NDC 深度应为 +1，实际 {atFar}");
    }

    [Fact]
    public void 与平面平行或交点反向时求交失败()
    {
        var normal = Projection3D.GetPlaneNormal(WorkPlane.XY);

        // 沿 XY 平面内方向射出的射线与 XY 平面平行
        var parallel = new Ray3D(new Point3D(0, 0, 1), new Vector3D(1, 0, 0));
        Assert.False(Projection3D.TryIntersectPlane(parallel, WorkPlane.XY, 0, out _));

        // 背离平面（向 +Z 射出，而平面在下方 z=0）
        var away = new Ray3D(new Point3D(0, 0, 1), new Vector3D(0, 0, 1));
        Assert.False(Projection3D.TryIntersectPlane(away, WorkPlane.XY, 0, out _));

        Assert.Equal(1, normal.Z);
    }

    [Theory]
    [InlineData(WorkPlane.XY)]
    [InlineData(WorkPlane.XZ)]
    [InlineData(WorkPlane.YZ)]
    public void 平面内坐标与压平互为逆运算(WorkPlane plane)
    {
        const double offset = 3.5;
        const double u = 2.25;
        const double v = -7.0;

        var world = Projection3D.FromPlaneCoordinates(plane, offset, u, v);

        // 压回平面应保持面内分量不变
        var pressed = Projection3D.ProjectOntoPlane(world, plane, offset);

        Projection3D.GetPlaneAxes(plane, out var axisU, out var axisV);
        var normal = Projection3D.GetPlaneNormal(plane);

        var origin = Projection3D.GetPlaneOrigin(plane, offset);
        var delta = pressed - origin;

        Assert.Equal(u, Vector3D.DotProduct(delta, axisU), 6);
        Assert.Equal(v, Vector3D.DotProduct(delta, axisV), 6);

        // 两个面内轴必须与法线正交（网格绘制与吸附都依赖这一点）
        Assert.Equal(0, Vector3D.DotProduct(axisU, normal), 9);
        Assert.Equal(0, Vector3D.DotProduct(axisV, normal), 9);
        Assert.Equal(0, Vector3D.DotProduct(axisU, axisV), 9);
    }

    [Fact]
    public void 视口尺寸非法时不崩溃()
    {
        var camera = CreateCamera();

        Assert.False(Projection3D.TryWorldToScreen(
            camera, new Size(0, 0), new Point3D(1, 1, 1), out _, out _));

        // CreateRay 在视口非法时也要给出可用的射线（兜底到相机正前方），而不是抛异常或 NaN
        var ray = Projection3D.CreateRay(camera, new Size(0, 0), new Point(0, 0));
        Assert.True(double.IsFinite(ray.Direction.X) && double.IsFinite(ray.Direction.Y)
                 && double.IsFinite(ray.Direction.Z));
    }
}
