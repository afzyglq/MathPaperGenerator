using System;
using System.Collections.Generic;
using System.Windows.Media.Media3D;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 场景自动取景的回归测试。
///
/// <para>用户报告："如果整个平面/立体只用了很小的范围（比如总长度是 2×3），
/// 那么这个点就会很大，小圆点太大了"。</para>
///
/// <para>根因**不在点标**：点标(3.5px)与点标签(12px)都是固定像素，平面几何也是这么做的。
/// 问题在于立体几何**从不自动取景** —— 相机的取景参数是绝对的，用户声明一个 2×2 的场景时，
/// 图形在画面里只占很小一块，固定像素的点标自然显得格外大。
/// 平面几何之所以没这个问题，是因为它会把声明的坐标范围自动铺满画布。</para>
/// </summary>
public class SceneFraming3DTests
{
    private const double ViewportHeight = 500;
    private const double Aspect = 700.0 / 500.0;

    private static Scene3D WithCoordinateBox(double xMin, double xMax, double yMin, double yMax,
        double zMin, double zMax)
    {
        var scene = new Scene3D();

        scene.Coord.Enabled = true;
        scene.Coord.XMin = xMin;
        scene.Coord.XMax = xMax;
        scene.Coord.YMin = yMin;
        scene.Coord.YMax = yMax;
        scene.Coord.ZMin = zMin;
        scene.Coord.ZMax = zMax;

        return scene;
    }

    /// <summary>取景后"可见高度 / 包围球直径"应落在 1~2 之间：既铺满画面又不裁掉图形。</summary>
    private static void AssertFramed(Scene3D scene, ViewPreset preset)
    {
        Assert.True(Scene3DFraming.TryGetFramingSphere(scene, out _, out var radius));

        var camera = new Camera3D();
        camera.ApplyPreset(preset);

        Assert.True(Scene3DFraming.FitCameraToScene(scene, camera, Aspect));

        var visibleHeight = camera.WorldUnitsPerPixel(ViewportHeight) * ViewportHeight;
        var ratio = visibleHeight / (2 * radius);

        Assert.InRange(ratio, 1.0, 2.0);
    }

    /// <summary>
    /// <b>核心用例</b>：小范围场景（2×2×2）取景后必须铺满画面。
    ///
    /// <para>修复前相机用默认取景（正交高度 26），而该场景的可见高度只需约 4.3，
    /// 图形只占画面约 17% —— 固定 3.5 像素的点标相对就成了"很大的圆点"。</para>
    /// </summary>
    [Theory]
    [InlineData(ViewPreset.Perspective)]
    [InlineData(ViewPreset.Top)]
    [InlineData(ViewPreset.Front)]
    [InlineData(ViewPreset.Side)]
    public void 小范围场景取景后铺满画面(ViewPreset preset)
    {
        var scene = WithCoordinateBox(-1, 1, -1, 1, -1, 1);

        Assert.True(Scene3DFraming.TryGetFramingSphere(scene, out _, out var radius));

        // 测试前提：这个场景确实"很小"（边界球半径约 1.73）
        Assert.True(radius < 2.5, $"测试前提不成立：包围球半径 {radius:0.##}");

        AssertFramed(scene, preset);
    }

    /// <summary>与之对照：大范围场景同样要被正确取景（不能反过来缩得过小）。</summary>
    [Fact]
    public void 大范围场景取景后同样合适()
    {
        AssertFramed(WithCoordinateBox(-50, 50, -50, 50, -50, 50), ViewPreset.Perspective);
    }

    /// <summary>
    /// 取景优先用**声明的坐标范围**（与平面几何"用坐标系统划定范围"一致），
    /// 而不是图形自身的包围盒 —— 否则同一次导入在编辑器与文档里会呈现不同大小。
    /// </summary>
    [Fact]
    public void 取景优先采用坐标范围()
    {
        var scene = WithCoordinateBox(-10, 10, -10, 10, -10, 10);

        // 图形只占坐标范围的一小部分
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(1, 1, 1) });

        Assert.True(Scene3DFraming.TryGetFramingSphere(scene, out var center, out var radius));

        // 中心应是坐标范围的中心（原点），半径由坐标范围决定（约 17.3），而不是图形的（约 0.5）
        Assert.Equal(0.0, center.X, 6);
        Assert.True(radius > 15, $"半径应由坐标范围决定，实际 {radius:0.##}");
    }

    /// <summary>坐标系关闭时应退回图形包围盒（否则没有范围可用）。</summary>
    [Fact]
    public void 坐标系关闭时采用图形包围盒()
    {
        var scene = WithCoordinateBox(-10, 10, -10, 10, -10, 10);
        scene.Coord.Enabled = false;

        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(3, 0, 0) });
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(5, 0, 0) });

        Assert.True(Scene3DFraming.TryGetFramingSphere(scene, out var center, out var radius));

        Assert.Equal(4.0, center.X, 6);
        Assert.Equal(1.0, radius, 6);
    }

    /// <summary>空的、且坐标系关闭的场景无法取景，调用方应保留原视角。</summary>
    [Fact]
    public void 空场景无法取景()
    {
        var scene = new Scene3D();
        scene.Coord.Enabled = false;

        Assert.False(Scene3DFraming.TryGetFramingSphere(scene, out _, out _));
        Assert.False(Scene3DFraming.FitCameraToScene(scene, scene.Camera, Aspect));
    }

    /// <summary>坐标范围写成反的（下界大于上界）视为无效，不猜测用户意图。</summary>
    [Fact]
    public void 非法坐标范围视为无效()
    {
        var scene = WithCoordinateBox(5, -5, -5, 5, -5, 5);
        // 图形也没有 → 完全无法取景
        Assert.False(Scene3DFraming.TryGetFramingSphere(scene, out _, out _));
    }

    /// <summary>纵横比必须被考虑：窄视口下取景要更大，否则左右两侧会被裁掉。</summary>
    [Fact]
    public void 窄视口下取景按纵横比放大()
    {
        var scene = WithCoordinateBox(-1, 1, -1, 1, -1, 1);

        var wide = new Camera3D();
        wide.SetOrthographic(true);
        Scene3DFraming.FitCameraToScene(scene, wide, 2.0);

        var narrow = new Camera3D();
        narrow.SetOrthographic(true);
        Scene3DFraming.FitCameraToScene(scene, narrow, 0.5);

        Assert.True(narrow.OrthographicHeight > wide.OrthographicHeight,
            $"窄视口应取更大的范围：宽 {wide.OrthographicHeight:0.##} vs 窄 {narrow.OrthographicHeight:0.##}");
    }

    /// <summary>非有限坐标不能进包围盒，否则整条取景链路会变成 NaN。</summary>
    [Fact]
    public void 非有限坐标被排除()
    {
        var scene = new Scene3D();
        scene.Coord.Enabled = false;

        var broken = new GeoPoint3D { Position = new Point3D(double.NaN, 0, 0) };
        var good = new GeoPoint3D { Position = new Point3D(1, 2, 3) };

        // 场景里还没有对象 → 无法得到包围盒
        Assert.False(scene.TryGetBounds(out _, out _));

        scene.Objects.Add(broken);
        scene.Objects.Add(good);

        Assert.True(scene.TryGetBounds(out var min, out var max));

        // 只有 good 的坐标进入了包围盒（NaN 被排除）
        Assert.Equal(1.0, min.X, 9);
        Assert.Equal(3.0, max.Z, 9);

        Assert.True(Scene3DFraming.TryGetFramingSphere(scene, out _, out var radius));
        Assert.True(double.IsFinite(radius), "包围球半径必须有限");
    }

    /// <summary>退化场景（单个点）也要有最小尺度，否则会缩放到"贴脸"。</summary>
    [Fact]
    public void 单个点也有最小取景尺度()
    {
        var scene = new Scene3D();
        scene.Coord.Enabled = false;
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(0, 0, 0) });

        var camera = new Camera3D();
        camera.SetOrthographic(true);
        Scene3DFraming.FitCameraToScene(scene, camera, Aspect);

        Assert.True(camera.OrthographicHeight >= 1.0,
            $"单个点也应有一个可用的最小取景范围，实际 {camera.OrthographicHeight:0.###}");
    }

    /// <summary>脚本构建的场景必须**自带**合适的取景（文档嵌入直接用它渲染）。</summary>
    [Fact]
    public void 脚本构建的场景自带合适取景()
    {
        var coord = new CoordinateSystem3D
        {
            Enabled = true,
            XMin = -1, XMax = 3,
            YMin = -1, YMax = 3,
            ZMin = -1, ZMax = 3,
        };

        var point = new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" };

        var built = Scene3DBuilder.Build(new GeoObject3D[] { point }, coord, null);

        Assert.True(Scene3DFraming.TryGetFramingSphere(built.Scene, out _, out var radius));

        // 按坐标范围取景后，可见高度应与包围球同量级（而不是默认的 26 那样大得离谱）
        var visibleHeight = built.Scene.Camera.WorldUnitsPerPixel(ViewportHeight) * ViewportHeight;
        var ratio = visibleHeight / (2 * radius);

        Assert.InRange(ratio, 1.0, 2.0);
    }
}
