using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor3D;
using MathPaperGenerator.Services;
using Xunit;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 2D 与 3D 在文档里共存时的回归测试。
///
/// <para><b>为什么这组测试最关键</b>：<c>ProjectService</c> 的保存与加载是靠**索引配对**的
/// ——文档里第 i 个 <c>GeoImageContainer</c> 对应 <c>geo/i.json</c>。
/// 只要两侧的遍历顺序或容器类型不一致，2D 与 3D 的数据就会互相串位，
/// 表现为"打开工程后图形全变了样"，而且不会报任何错误。
/// 3D 之所以必须沿用 <c>GeoImageContainer</c>（而不是新造一种容器类型），
/// 根本原因就在这里。</para>
/// </summary>
public class Geo3DDocumentTests
{
    private static GeoImageContainer Create2DContainer() => new()
    {
        Drawing = new DrawingImage(new DrawingGroup()),
        EditData = new GeometryEditData
        {
            Dimension = GeometryDimension.TwoD,
            UseMathCoords = false,
        },
    };

    private static GeoImageContainer Create3DContainer()
    {
        var scene = new Scene3D();
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(1, 2, 3), Label = "A" });
        scene.Objects.Add(new GeoSphere3D { Center = new Point3D(0, 0, 0), Radius = 2 });

        return new GeoImageContainer
        {
            Drawing = new DrawingImage(new DrawingGroup()),
            EditData = new GeometryEditData
            {
                Dimension = GeometryDimension.ThreeD,
                Scene3D = scene.ToJson(),
            },
        };
    }

    /// <summary>
    /// 交错插入 2D 与 3D 图形后，按文档顺序收集容器得到的序列必须与插入顺序一致，
    /// 且每个容器的维度标记要如实反映它是哪一种。
    /// </summary>
    [Fact]
    public void 交错插入的2D与3D容器按文档顺序枚举() => Sta.Run(() =>
    {
        var doc = new FlowDocument();

        // 2D、3D、2D、3D 交错
        var inserted = new[]
        {
            Create2DContainer(),
            Create3DContainer(),
            Create2DContainer(),
            Create3DContainer(),
            Create3DContainer(),
        };

        foreach (var container in inserted)
        {
            var para = new Paragraph();
            para.Inlines.Add(new InlineUIContainer(container));
            doc.Blocks.Add(para);
        }

        var enumerated = DocumentTraversal
            .EnumerateContainers<GeoImageContainer>(doc)
            .ToList();

        // 数量与顺序都必须一致：这正是 Save 与 Load 两侧共用的遍历
        Assert.Equal(inserted.Length, enumerated.Count);

        for (var i = 0; i < inserted.Length; i++)
            Assert.Same(inserted[i], enumerated[i]);
    });

    /// <summary>
    /// 按索引把"维度列表"回注到容器后，每一维都必须回到它自己的位置。
    /// 这是保存 / 加载配对正确性的直接模拟。
    /// </summary>
    [Fact]
    public void 按索引配对后维度不错位() => Sta.Run(() =>
    {
        var doc = new FlowDocument();

        var dimensions = new[]
        {
            GeometryDimension.TwoD,
            GeometryDimension.ThreeD,
            GeometryDimension.TwoD,
            GeometryDimension.ThreeD,
        };

        foreach (var dimension in dimensions)
        {
            var para = new Paragraph();
            para.Inlines.Add(new InlineUIContainer(
                dimension == GeometryDimension.ThreeD ? Create3DContainer() : Create2DContainer()));
            doc.Blocks.Add(para);
        }

        // Save：按文档序取出 EditData 列表（等价于写入 geo/i.json 的顺序）
        var saved = DocumentTraversal
            .EnumerateContainers<GeoImageContainer>(doc)
            .Select(c => c.EditData)
            .ToList();

        Assert.Equal(dimensions.Length, saved.Count);

        // Load：按同一顺序逐项比对
        for (var i = 0; i < dimensions.Length; i++)
            Assert.Equal(dimensions[i], saved[i]!.Dimension);

        // 并且 3D 负载只在 3D 的位置出现
        for (var i = 0; i < dimensions.Length; i++)
        {
            if (dimensions[i] == GeometryDimension.ThreeD)
                Assert.False(string.IsNullOrEmpty(saved[i]!.Scene3D));
            else
                Assert.Null(saved[i]!.Scene3D);
        }
    });

    /// <summary>
    /// 老工程（JSON 里没有 <c>Dimension</c> / <c>Scene3D</c> 字段）必须按 2D 解析。
    /// 枚举值 0 对应 <see cref="GeometryDimension.TwoD"/> 正是为此而选。
    /// </summary>
    [Fact]
    public void 老数据缺少维度字段时按2D解析()
    {
        const string legacyJson = """
        {"Objects":[],"Coord":{"Enabled":false},"Functions":[],"UseMathCoords":true}
        """;

        var data = System.Text.Json.JsonSerializer.Deserialize<GeometryEditData>(
            legacyJson, GeometryEditData.JsonOptions);

        Assert.NotNull(data);
        Assert.Equal(GeometryDimension.TwoD, data!.Dimension);
        Assert.Null(data.Scene3D);
    }

    /// <summary>3D 负载必须能原样往返（它就是"双击重新编辑"与保存/加载的数据载体）。</summary>
    [Fact]
    public void 三维负载可以往返()
    {
        var scene = new Scene3D();
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(1, 2, 3), Label = "A" });
        scene.Camera.Yaw = 33;
        scene.Camera.Pitch = -12;
        scene.Coord.XMin = -7;

        var data = new GeometryEditData
        {
            Dimension = GeometryDimension.ThreeD,
            Scene3D = scene.ToJson(),
        };

        var json = System.Text.Json.JsonSerializer.Serialize(data, GeometryEditData.JsonOptions);
        var restored = System.Text.Json.JsonSerializer.Deserialize<GeometryEditData>(
            json, GeometryEditData.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(GeometryDimension.ThreeD, restored!.Dimension);

        var restoredScene = Scene3D.FromJson(restored.Scene3D);
        Assert.NotNull(restoredScene);

        var point = Assert.IsType<GeoPoint3D>(Assert.Single(restoredScene!.Objects));
        Assert.Equal(new Point3D(1, 2, 3), point.Position);
        Assert.Equal("A", point.Label);

        // 相机必须随场景保存：否则重开工程时视角复位，图形会"变形"
        Assert.Equal(33, restoredScene.Camera.Yaw, 6);
        Assert.Equal(-12, restoredScene.Camera.Pitch, 6);
        Assert.Equal(-7, restoredScene.Coord.XMin, 6);
    }

    /// <summary>
    /// <b>引用关系必须跨序列化保持</b>：线段持有的是点对象的引用，
    /// 若序列化时被展开成副本，重新打开（或撤销一次）之后"拖动点、线段不跟着动"——
    /// 不报错，但编辑功能静默失效。
    ///
    /// <para>这正是 3D 场景的 JSON 选项必须开启 <c>ReferenceHandler.Preserve</c> 的原因，
    /// 也是本测试存在的全部意义。</para>
    /// </summary>
    [Fact]
    public void 三维场景序列化后仍保持点与线段的引用关系()
    {
        var a = new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" };
        var b = new GeoPoint3D { Position = new Point3D(1, 0, 0), Label = "B" };

        var scene = new Scene3D();
        scene.Objects.Add(a);
        scene.Objects.Add(b);
        scene.Objects.Add(new GeoSegment3D { Start = a, End = b });

        var restored = Scene3D.FromJson(scene.ToJson());
        Assert.NotNull(restored);

        var points = restored!.Objects.OfType<GeoPoint3D>().ToList();
        var segment = restored.Objects.OfType<GeoSegment3D>().Single();

        // 线段的两端必须是场景里那两个点**本身**，而不是内容相同的副本
        Assert.Same(points[0], segment.Start);
        Assert.Same(points[1], segment.End);

        // 反向验证：改点会带动线段
        points[0].Position = new Point3D(9, 9, 9);
        Assert.Equal(new Point3D(9, 9, 9), segment.Start.Position);
    }

    /// <summary>撤销/重做依赖的深拷贝同样必须保住引用关系。</summary>
    [Fact]
    public void 深拷贝保持引用关系()
    {
        var a = new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" };
        var b = new GeoPoint3D { Position = new Point3D(1, 0, 0), Label = "B" };

        var scene = new Scene3D();
        scene.Objects.Add(a);
        scene.Objects.Add(b);
        scene.Objects.Add(new GeoSegment3D { Start = a, End = b });

        var clone = scene.DeepClone();

        var clonePoints = clone.Objects.OfType<GeoPoint3D>().ToList();
        var cloneSegment = clone.Objects.OfType<GeoSegment3D>().Single();

        Assert.Same(clonePoints[0], cloneSegment.Start);
        Assert.Same(clonePoints[1], cloneSegment.End);

        // 克隆必须与原件彻底隔离：否则撤销会把"编辑中的对象"一起改掉
        Assert.NotSame(a, clonePoints[0]);

        clonePoints[0].Position = new Point3D(5, 5, 5);
        Assert.Equal(new Point3D(0, 0, 0), a.Position);
    }

    /// <summary>场景载入编辑器时必须是深拷贝：编辑器的拖动不能改到工程里的数据。</summary>
    [Fact]
    public void 场景构建与坐标系副本隔离()
    {
        var coord = new CoordinateSystem3D { XMin = -3, XMax = 3 };
        var point = new GeoPoint3D { Position = new Point3D(1, 1, 1) };

        var built = Scene3DBuilder.Build(new[] { point }, coord, null);

        Assert.Same(point, built.Scene.Objects.Single());

        // 坐标系必须是副本：渲染中的"自动适配"会改写它，共享会污染脚本解析结果
        Assert.NotSame(coord, built.Scene.Coord);
        Assert.Equal(-3, built.Scene.Coord.XMin, 6);
    }

    /// <summary>残缺对象（反序列化或脚本异常产生的）必须在构建阶段被过滤，而不是留到渲染时抛异常。</summary>
    [Fact]
    public void 残缺对象在场景构建阶段被过滤()
    {
        var broken = new GeoSegment3D
        {
            Start = new GeoPoint3D { Position = new Point3D(0, 0, 0) },
            End = null!,
        };

        var built = Scene3DBuilder.Build(
            new GeoObject3D[] { broken, new GeoPoint3D { Position = new Point3D(1, 1, 1) } },
            null, null);

        Assert.Single(built.Scene.Objects);
        Assert.IsType<GeoPoint3D>(built.Scene.Objects[0]);
    }

    /// <summary>函数定义经构建后应进入场景，并把"结果不完整"作为提示带出来。</summary>
    [Fact]
    public void 构建函数定义并汇总提示()
    {
        var defs = new List<FuncDef3D>
        {
            new()
            {
                Kind = FuncKind3D.Surface,
                SurfaceExpression = "x^2+y^2",
                UMin = -2, UMax = 2, VMin = -2, VMax = 2,
                Resolution = 8,
            },
            new()
            {
                Kind = FuncKind3D.Surface,
                SurfaceExpression = "1/x",
                UMin = -2, UMax = 2, VMin = -2, VMax = 2,
                Resolution = 12,
            },
        };

        var built = Scene3DBuilder.Build(null, null, defs);

        Assert.Equal(2, built.Scene.Objects.Count);
        Assert.All(built.Scene.Objects, o => Assert.IsType<GeoMesh3D>(o));

        // 1/x 必然有发散区域被跳过，这个提示必须传出来
        Assert.Contains(built.Notes, n => n.Contains("跳过", StringComparison.Ordinal));
    }

    /// <summary>
    /// 曲面构建结果带缓存：同一函数定义重复构建必须返回**同一个**结果实例，
    /// 否则"每敲一个键重建整篇文档的曲面"这个性能问题就没有被解决。
    /// </summary>
    [Fact]
    public void 曲面构建结果被缓存()
    {
        var def = new FuncDef3D
        {
            Kind = FuncKind3D.Surface,
            SurfaceExpression = "cos(x)*sin(y)",
            UMin = -3, UMax = 3, VMin = -3, VMax = 3,
            Resolution = 10,
        };

        var first = Scene3DBuilder.BuildCached(def);
        var second = Scene3DBuilder.BuildCached(def);

        Assert.True(first.Succeeded);
        Assert.Same(first, second);
    }

    /// <summary>3D 数据的渲染必须产出矢量图，且 2D 路径不受影响。</summary>
    [Fact]
    public void 渲染入口按维度分派() => Sta.Run(() =>
    {
        var scene = new Scene3D();
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" });
        scene.Objects.Add(new GeoSphere3D { Center = new Point3D(0, 0, 0), Radius = 2 });

        var threeD = new GeometryEditData
        {
            Dimension = GeometryDimension.ThreeD,
            Scene3D = scene.ToJson(),
        };

        var image = GeoRenderHelper.Render(threeD, Brushes.Black, 700, 500);

        var group = Assert.IsType<DrawingGroup>(image.Drawing);
        Assert.False(group.Bounds.IsEmpty);

        // 2D 路径仍走原实现（空数据得到空图，不抛异常）
        var twoD = new GeometryEditData { Dimension = GeometryDimension.TwoD };
        Assert.NotNull(GeoRenderHelper.Render(twoD, Brushes.Black, 700, 500).Drawing);
    });

    /// <summary>3D 负载损坏时必须产出空图而不是抛异常——本方法被文档载入与导出共用。</summary>
    [Fact]
    public void 三维负载损坏时不抛异常() => Sta.Run(() =>
    {
        var data = new GeometryEditData
        {
            Dimension = GeometryDimension.ThreeD,
            Scene3D = "{ 这不是合法的 JSON",
        };

        var image = GeoRenderHelper.Render(data, Brushes.Black, 700, 500);
        Assert.NotNull(image.Drawing);
    });
}
