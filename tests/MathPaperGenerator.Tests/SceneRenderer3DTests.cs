using System;
using System.Collections.Generic;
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
/// <see cref="SceneRenderer3D"/> 的回归测试。
///
/// <para>这里验证的是"画家算法 + 背面剔除 + 深度提示"这三件事是否按约定工作。
/// 它们的特点是**出错时画面依然能显示**，只是遮挡关系反了或物体时隐时现，
/// 很难靠肉眼判断是渲染错了还是模型本来如此，因此必须由测试钉住。</para>
///
/// <para>渲染器的投影与排序是纯计算，可以直接断言；只有产出 <see cref="DrawingImage"/>
/// 的部分需要 STA 线程。</para>
/// </summary>
public class SceneRenderer3DTests
{
    private static readonly Size Viewport = new(800, 600);

    /// <summary>相机位于 -Y 轴、朝 +Y 看（前视图），使坐标判断直观可读。</summary>
    private static Camera3D CreateCamera()
    {
        var camera = new Camera3D();
        camera.LookFrom(new Point3D(0, -10, 0), new Point3D(0, 0, 0));
        return camera;
    }

    private static RenderContext3D CreateContext(Camera3D camera, CoordinateSystem3D? coord = null) =>
        new(camera, Viewport.ToCore(), coord ?? new CoordinateSystem3D(), MathPaperGenerator.Core.Color.White);

    /// <summary>收集指定对象的图元并完成投影排序。</summary>
    private static List<ProjectedPrimitive3D> Project(params GeoObject3D[] objects)
    {
        var scene = new Scene3D { Camera = CreateCamera() };

        foreach (var obj in objects)
            scene.Objects.Add(obj);

        var ctx = CreateContext(scene.Camera, scene.Coord);
        return SceneRenderer3D.ProjectAndSort(SceneRenderer3D.CollectPrimitives(scene, ctx), ctx);
    }

    /// <summary>直接投影一批图元（用于测试背面剔除等只涉及图元、不涉及对象的逻辑）。</summary>
    private static List<ProjectedPrimitive3D> ProjectPrimitives(params ScenePrimitive3D[] primitives)
    {
        var ctx = CreateContext(CreateCamera());
        return SceneRenderer3D.ProjectAndSort(primitives.ToList(), ctx);
    }

    [Fact]
    public void 深度排序_远处的图元排在前面()
    {
        // 相机在 y=-10 朝 +Y 看，因此"到相机的距离"为 y + 10
        var nearPoint = new GeoPoint3D { Position = new Point3D(0, 1, 0) };   // 距离 11
        var farPoint = new GeoPoint3D { Position = new Point3D(0, 5, 0) };    // 距离 15

        var ordered = Project(farPoint, nearPoint);

        Assert.Equal(2, ordered.Count);

        // 从远到近绘制：第一个必须是较远的那个
        var first = Assert.IsType<MarkerPrimitive3D>(ordered[0].Primitive);
        var second = Assert.IsType<MarkerPrimitive3D>(ordered[1].Primitive);

        Assert.Equal(farPoint.Position, first.Center);
        Assert.Equal(nearPoint.Position, second.Center);
        Assert.True(ordered[0].Depth > ordered[1].Depth,
            $"远处的深度应更大（NDC 深度越大越远），实际 {ordered[0].Depth} vs {ordered[1].Depth}");
    }

    [Fact]
    public void 深度排序_插入顺序不影响结果()
    {
        var nearPoint = new GeoPoint3D { Position = new Point3D(0, 1, 0) };
        var farPoint = new GeoPoint3D { Position = new Point3D(0, 5, 0) };

        var forward = Project(farPoint, nearPoint).Select(i => Math.Round(i.Depth, 9)).ToArray();
        var backward = Project(nearPoint, farPoint).Select(i => Math.Round(i.Depth, 9)).ToArray();

        Assert.Equal(forward, backward);
    }

    [Fact]
    public void 背面剔除_背对相机的面被丢弃()
    {
        // 面位于 y=2 平面（相机在 y=-10，因此该面在相机前方）
        var vertices = new[]
        {
            new Point3D(0, 2, -1),
            new Point3D(0, 2, 1),
            new Point3D(2, 2, 0),
        };

        var facingCamera = CreateFace(vertices, new Vector3D(0, -1, 0), backFaceCull: true);
        var facingAway = CreateFace(vertices, new Vector3D(0, 1, 0), backFaceCull: true);

        Assert.Single(ProjectPrimitives(facingCamera));
        Assert.Empty(ProjectPrimitives(facingAway));
    }

    [Fact]
    public void 关闭背面剔除后_背对的面仍然绘制()
    {
        var vertices = new[]
        {
            new Point3D(0, 2, -1),
            new Point3D(0, 2, 1),
            new Point3D(2, 2, 0),
        };

        var face = CreateFace(vertices, new Vector3D(0, 1, 0), backFaceCull: false);

        Assert.Single(ProjectPrimitives(face));
    }

    [Fact]
    public void 完全位于相机背后的图元被丢弃()
    {
        var behind = new GeoPoint3D { Position = new Point3D(0, -20, 0) };   // 相机在 y=-10
        var front = new GeoPoint3D { Position = new Point3D(0, 0, 0) };

        Assert.Empty(Project(behind));
        Assert.Single(Project(front));
    }

    [Fact]
    public void 残缺对象在收集阶段被过滤()
    {
        // End 为 null 的线段：反序列化残缺数据的典型形态，渲染时会抛 NullReferenceException
        var broken = new GeoSegment3D
        {
            Start = new GeoPoint3D { Position = new Point3D(0, 0, 0) },
            End = null!,
        };

        var scene = new Scene3D { Camera = CreateCamera() };
        scene.Objects.Add(broken);
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(0, 3, 0) });

        var ctx = CreateContext(scene.Camera, scene.Coord);
        var primitives = SceneRenderer3D.CollectPrimitives(scene, ctx);

        // 只剩那个完整点发出的标记（线段与它的标签都不应出现）
        Assert.All(primitives, p => Assert.IsType<MarkerPrimitive3D>(p));
    }

    [Fact]
    public void 隐藏对象不参与渲染()
    {
        var hidden = new GeoPoint3D { Position = new Point3D(0, 0, 0), IsVisible = false };

        Assert.Empty(Project(hidden));
    }

    [Fact]
    public void 着色_朝向光源最亮且都不低于环境光()
    {
        var light = new Vector3D(0, 0, 1);
        var baseColor = MathPaperGenerator.Core.Color.FromRgb(200, 200, 200);

        var toward = SceneRenderer3D.Shade(light, baseColor, light);
        var away = SceneRenderer3D.Shade(-light, baseColor, light);

        Assert.True(toward.R > away.R, "朝向光源的面应比背对光源的面更亮");

        // 显式转 int：Assert.Equal(int, byte, int) 会在 double / decimal 两个重载之间二义
        Assert.Equal(200, (int)toward.R);   // 正对光源时达到基色亮度

        Assert.True(away.R > 0, "背光面仍应保留环境光，不能全黑（否则图形会糊成一片）");
    }

    [Fact]
    public void 深度提示_越远越细越淡()
    {
        var near = SceneRenderer3D.DepthFactors(-1);   // NDC 近裁剪面
        var far = SceneRenderer3D.DepthFactors(1);     // NDC 远裁剪面

        Assert.Equal(1.0, near.Width, 9);
        Assert.Equal(1.0, near.Alpha, 9);
        Assert.True(far.Width < near.Width, "远处的线应更细");
        Assert.True(far.Alpha < near.Alpha, "远处的线应更淡");
        Assert.True(far.Alpha > 0.3, "远处的线仍须可见，否则小图形会整体消失");
    }

    [Fact]
    public void 球只发射朝向相机一侧的弧线()
    {
        var camera = CreateCamera();
        var sphere = new GeoSphere3D { Center = new Point3D(0, 0, 0), Radius = 2 };

        var scene = new Scene3D { Camera = camera };
        scene.Objects.Add(sphere);

        var ctx = CreateContext(camera, scene.Coord);
        var lines = SceneRenderer3D.CollectPrimitives(scene, ctx).OfType<LinePrimitive3D>().ToList();

        Assert.NotEmpty(lines);

        foreach (var line in lines)
        {
            for (var i = 0; i < line.Points.Length - 1; i++)
            {
                var mid = new Point3D(
                    (line.Points[i].X + line.Points[i + 1].X) / 2,
                    (line.Points[i].Y + line.Points[i + 1].Y) / 2,
                    (line.Points[i].Z + line.Points[i + 1].Z) / 2);

                Assert.True(
                    GeoMath3D.IsFacingCamera(mid, sphere.Center, camera.Position),
                    "球不应发射背对相机的弧线，否则会看成透视线团而不是实体");
            }
        }
    }

    [Fact]
    public void 同参数两次投影结果完全一致()
    {
        var scene = new Scene3D { Camera = CreateCamera() };
        scene.Objects.Add(new GeoSphere3D { Center = new Point3D(0, 0, 0), Radius = 2 });
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(1, 1, 1), Label = "A" });

        var ctx = CreateContext(scene.Camera, scene.Coord);

        var first = SceneRenderer3D.ProjectAndSort(SceneRenderer3D.CollectPrimitives(scene, ctx), ctx);
        var second = SceneRenderer3D.ProjectAndSort(SceneRenderer3D.CollectPrimitives(scene, ctx), ctx);

        Assert.Equal(first.Count, second.Count);

        for (var i = 0; i < first.Count; i++)
            Assert.Equal(first[i].Depth, second[i].Depth, 12);
    }

    /// <summary>渲染必须产出**矢量**绘图结果（DrawingGroup），这是"嵌入文档清晰可打印"的前提。</summary>
    [Fact]
    public void 渲染产出矢量绘图且非空() => Sta.Run(() =>
    {
        var scene = new Scene3D { Camera = CreateCamera() };
        scene.Objects.Add(new GeoSphere3D { Center = new Point3D(0, 0, 0), Radius = 2 });
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(2, 0, 0), Label = "A" });

        var image = ScenePainter3D.RenderToImage(scene, Colors.White, Viewport);

        var group = Assert.IsType<DrawingGroup>(image.Drawing);
        Assert.NotEmpty(group.Children);
        Assert.True(image.IsFrozen, "绘图结果应被冻结，否则无法跨线程复用（渲染缓存依赖这一点）");
    });

    [Fact]
    public void 空场景渲染不抛异常() => Sta.Run(() =>
    {
        var scene = new Scene3D { Camera = CreateCamera() };
        var image = ScenePainter3D.RenderToImage(scene, Colors.White, Viewport);

        // 坐标系本身仍会画出网格与轴，因此结果不为空；关键是不抛异常
        Assert.NotNull(image.Drawing);
    });

    [Fact]
    public void 视口尺寸非法时不抛异常() => Sta.Run(() =>
    {
        var scene = new Scene3D { Camera = CreateCamera() };
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(0, 0, 0) });

        var image = ScenePainter3D.RenderToImage(scene, Colors.White, new Size(0, 0));

        Assert.NotNull(image.Drawing);
    });

    private static FacePrimitive3D CreateFace(Point3D[] vertices, Vector3D normal, bool backFaceCull) =>
        new()
        {
            Vertices = vertices,
            Normal = normal,
            Color = MathPaperGenerator.Core.Color.FromRgb(0x6F, 0xB2, 0xFF),
            BackFaceCull = backFaceCull,
            DepthCue = false,
        };
}
