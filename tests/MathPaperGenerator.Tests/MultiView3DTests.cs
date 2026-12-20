using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 四视图（透视 + 顶 + 前 + 侧）的回归测试。
///
/// <para>多视图最容易出的两类问题都在这里钉住：</para>
/// <list type="bullet">
/// <item><b>正交视图的朝向对不对</b>——顶视图必须沿 −Z 俯视（屏幕上的"上"是 +Y），
/// 前视图必须沿 +Y 或 −Y 平视。朝向错了不会报错，只会画出一个"看起来像但坐标系对不上"的图，
/// 而"按坐标严谨作图"正是正交视图存在的全部理由。</item>
/// <item><b>每个视图的相机是否真的看得到场景</b>——相机配错时该视图是**空白**的，
/// 用户会以为渲染坏了。</item>
/// </list>
/// </summary>
public class MultiView3DTests
{
    private static Scene3D CreateScene()
    {
        var scene = new Scene3D();

        // 关掉坐标系：网格会铺满整个可见范围，导致"渲染结果非空"这条断言失去意义
        scene.Coord.Enabled = false;

        scene.Objects.Add(new GeoSphere3D { Center = new Point3D(0, 0, 0), Radius = 1 });
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" });

        return scene;
    }

    // ===== 预设视角的朝向 =====

    /// <summary>
    /// 顶视图必须俯视：朝向沿 −Z。且屏幕"上"必须是世界 +Y
    /// （否则相对数学习惯旋转 180°，图形上下颠倒）。
    /// </summary>
    [Fact]
    public void 顶视图沿负Z俯视且屏幕上方为Y()
    {
        var camera = new Camera3D { IsOrthographic = true };
        camera.ApplyPreset(ViewPreset.Top);

        // 俯视：朝向的 Z 分量为负且占绝对主导
        Assert.True(camera.Forward.Z < -0.9,
            $"顶视图应沿 −Z 俯视，实际朝向 ({camera.Forward.X:0.##}, {camera.Forward.Y:0.##}, {camera.Forward.Z:0.##})");

        // 屏幕"上"应与世界 +Y 同向（点积接近 1）
        Assert.True(Vector3D.DotProduct(camera.Up, new Vector3D(0, 1, 0)) > 0.9,
            "顶视图的屏幕上方应对应世界 +Y，否则图形会上下颠倒");

        Assert.True(camera.IsOrthographic);
    }

    /// <summary>前视图与侧视图必须平视（朝向水平），否则就不是标准三视图。</summary>
    [Theory]
    [InlineData(ViewPreset.Front)]
    [InlineData(ViewPreset.Side)]
    public void 前视图与侧视图平视(ViewPreset preset)
    {
        var camera = new Camera3D { IsOrthographic = true };
        camera.ApplyPreset(preset);

        Assert.True(Math.Abs(camera.Forward.Z) < 0.05,
            $"{preset} 应为平视（朝向无 Z 分量），实际 Z = {camera.Forward.Z:0.###}");

        Assert.True(camera.IsOrthographic);
    }

    /// <summary>前视图与侧视图应沿不同的轴看（分别是 ±Y 与 ±X）。</summary>
    [Fact]
    public void 前视图与侧视图朝向互相垂直()
    {
        var front = new Camera3D { IsOrthographic = true };
        front.ApplyPreset(ViewPreset.Front);

        var side = new Camera3D { IsOrthographic = true };
        side.ApplyPreset(ViewPreset.Side);

        Assert.True(Math.Abs(Vector3D.DotProduct(front.Forward, side.Forward)) < 0.05,
            "前视图与侧视图的朝向应互相垂直");

        Assert.True(Math.Abs(front.Forward.Y) > 0.9, "前视图应沿 Y 轴看");
        Assert.True(Math.Abs(side.Forward.X) > 0.9, "侧视图应沿 X 轴看");
    }

    // ===== 每个视图都能看到场景 =====

    /// <summary>
    /// 四个预设视角各自的相机都必须能看到场景内容（渲染结果非空）。
    /// 相机配错时对应视图会整片空白，而不会抛任何异常。
    /// </summary>
    [Fact]
    public void 四个预设视角都能看到场景() => Sta.Run(() =>
    {
        var scene = CreateScene();
        var viewport = new Size(400, 300);

        foreach (var preset in new[]
                 {
                     ViewPreset.Perspective, ViewPreset.Top, ViewPreset.Front, ViewPreset.Side,
                 })
        {
            var camera = new Camera3D { IsOrthographic = preset != ViewPreset.Perspective };
            camera.ApplyPreset(preset);

            // 用显式相机重载渲染（多视图正是靠它让四个视图各用自己的相机）
            var image = ScenePainter3D.RenderToImage(scene, Colors.White, viewport, camera);

            var group = Assert.IsType<DrawingGroup>(image.Drawing);

            Assert.False(group.Bounds.IsEmpty,
                $"{preset} 视图渲染结果为空：该视图的相机看不到场景");
        }
    });

    /// <summary>
    /// 显式相机重载必须真的生效，而不是被场景自带相机覆盖。
    /// 若被覆盖，四个视图会画成同一张图（而它们本该各不相同）。
    /// </summary>
    [Fact]
    public void 显式相机参数生效() => Sta.Run(() =>
    {
        var scene = CreateScene();
        var viewport = new Size(400, 300);

        var perspective = new Camera3D();
        perspective.ApplyPreset(ViewPreset.Perspective);

        var top = new Camera3D { IsOrthographic = true };
        top.ApplyPreset(ViewPreset.Top);

        var fromPerspective = (DrawingGroup)ScenePainter3D
            .RenderToImage(scene, Colors.White, viewport, perspective).Drawing;

        var fromTop = (DrawingGroup)ScenePainter3D
            .RenderToImage(scene, Colors.White, viewport, top).Drawing;

        // 透视下的球是带透视收缩的圆，俯视正交下也是圆 —— 但两者的包围盒尺寸不同。
        // 这里比对"用同一个场景相机渲染"与"用顶视相机渲染"确实不同。
        var baseline = (DrawingGroup)ScenePainter3D
            .RenderToImage(scene, Colors.White, viewport).Drawing;

        var different = Math.Abs(fromTop.Bounds.Width - baseline.Bounds.Width) > 0.01
                        || Math.Abs(fromTop.Bounds.Height - baseline.Bounds.Height) > 0.01
                        || Math.Abs(fromTop.Bounds.X - baseline.Bounds.X) > 0.01;

        Assert.True(different, "显式传入的相机应覆盖场景相机，否则四个视图会画成同一张图");
        Assert.False(fromPerspective.Bounds.IsEmpty);
    });

    // ===== 控件层：布局与相机集合 =====

    /// <summary>四视图布局必须是两行两列，且顺序为 透视、顶、前、侧。</summary>
    [Fact]
    public void 四视图布局为两行两列() => Sta.Run(() =>
    {
        var canvas = new GeometryCanvas3D();

        canvas.Measure(new Size(800, 600));
        canvas.Arrange(new Rect(0, 0, 800, 600));

        canvas.IsMultiView = true;

        try
        {
            var rects = canvas.ViewRects;
            Assert.Equal(4, rects.Count);

            Assert.Equal(new Rect(0, 0, 400, 300), rects[0]);
            Assert.Equal(new Rect(400, 0, 400, 300), rects[1]);
            Assert.Equal(new Rect(0, 300, 400, 300), rects[2]);
            Assert.Equal(new Rect(400, 300, 400, 300), rects[3]);

            var cameras = canvas.ViewCameras;
            Assert.Equal(4, cameras.Count);

            // 透视视图直接用场景相机：单视图 ↔ 四视图切换、以及相机随工程保存，都依赖这一点
            Assert.Same(canvas.Scene.Camera, cameras[0]);

            // 其余三个必须是正交
            Assert.All(cameras.Skip(1), c => Assert.True(c.IsOrthographic));

            // 且与场景相机不是同一个对象（否则切视图会互相改写）
            Assert.All(cameras.Skip(1), c => Assert.NotSame(canvas.Scene.Camera, c));
        }
        finally
        {
            canvas.Dispose();
        }
    });

    /// <summary>
    /// 画布过小时四视图必须退化为单视图：四个格子各剩几十像素既看不清也点不准。
    /// </summary>
    [Fact]
    public void 画布过小时退化为单视图() => Sta.Run(() =>
    {
        var canvas = new GeometryCanvas3D();

        canvas.Measure(new Size(200, 200));
        canvas.Arrange(new Rect(0, 0, 200, 200));

        canvas.IsMultiView = true;

        try
        {
            var rects = canvas.ViewRects;
            Assert.Equal(4, rects.Count);

            // 第一个视图占满画布，其余为空矩形（不参与渲染与拾取）
            Assert.Equal(new Rect(0, 0, 200, 200), rects[0]);
            Assert.All(rects.Skip(1), r => Assert.True(r.IsEmpty));
        }
        finally
        {
            canvas.Dispose();
        }
    });

    /// <summary>切回单视图后必须清空视图集合，避免残留的相机会话继续影响交互与渲染。</summary>
    [Fact]
    public void 切回单视图后清空视图集合() => Sta.Run(() =>
    {
        var canvas = new GeometryCanvas3D();

        canvas.Measure(new Size(800, 600));
        canvas.Arrange(new Rect(0, 0, 800, 600));

        try
        {
            canvas.IsMultiView = true;
            Assert.Equal(4, canvas.ViewRects.Count);
            Assert.NotNull(canvas.ActiveViewPreset);

            canvas.IsMultiView = false;
            Assert.Empty(canvas.ViewRects);
            Assert.Empty(canvas.ViewCameras);
            Assert.Null(canvas.ActiveViewPreset);
        }
        finally
        {
            canvas.Dispose();
        }
    });

    /// <summary>重复设置同一值不应重建视图（否则拍照式的重绘会把活动视图状态清掉）。</summary>
    [Fact]
    public void 重复设置多视图不重建() => Sta.Run(() =>
    {
        var canvas = new GeometryCanvas3D();

        canvas.Measure(new Size(800, 600));
        canvas.Arrange(new Rect(0, 0, 800, 600));

        try
        {
            canvas.IsMultiView = true;
            var first = canvas.ViewCameras[1];

            canvas.IsMultiView = true;

            Assert.Same(first, canvas.ViewCameras[1]);
        }
        finally
        {
            canvas.Dispose();
        }
    });
}
