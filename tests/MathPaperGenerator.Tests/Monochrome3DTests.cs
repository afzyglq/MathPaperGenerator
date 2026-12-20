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
/// 约束"立体几何的输出与平面几何一样是单色线稿，不带色相"。
///
/// <para><b>为什么需要这条测试</b>：3D 子系统最初给曲面用了固定的蓝色、坐标轴用了
/// X 红 / Y 绿 / Z 蓝。功能上没错，但立体几何图是要嵌进试卷打印的 ——
/// 同一页上的平面几何图都是单色线稿，一张彩色曲面会显得格格不入；
/// 而黑白打印时这些颜色只退化成深浅不一的灰，既不好看也失去了辨识作用。</para>
///
/// <para>测试做法是直接遍历渲染结果的绘图树，把用到的每个画刷/画笔颜色取出来，
/// 断言它们全部满足 R == G == B。这样坐标轴、网格、刻度文字、曲面着色**全都被覆盖**，
/// 而不只是对象自身发射的图元。</para>
/// </summary>
public class Monochrome3DTests
{
    /// <summary>构建一个"什么都有"的场景：球、曲面、坐标系与网格。</summary>
    private static Scene3D CreateRichScene()
    {
        var scene = new Scene3D();

        scene.Objects.Add(new GeoSphere3D { Center = new Point3D(0, 0, 0), Radius = 1.5 });
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(2, 0, 0), Label = "A" });
        scene.Objects.Add(new GeoSegment3D
        {
            Start = new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "O" },
            End = new GeoPoint3D { Position = new Point3D(2, 0, 0), Label = "B" },
        });

        // 曲面：曾经是固定蓝色，是最主要的"彩色"来源
        var surface = SurfaceBuilders.Build(new FuncDef3D
        {
            Kind = FuncKind3D.Surface,
            SurfaceExpression = "x^2+y^2",
            UMin = -2, UMax = 2, VMin = -2, VMax = 2,
            Resolution = 10,
        });

        if (surface.Mesh != null)
            scene.Objects.Add(surface.Mesh);

        // 坐标系与网格也打开（网格曾经是蓝灰色）
        scene.Coord.Enabled = true;
        scene.Coord.ShowAxes = true;
        scene.Coord.ShowGridXY = true;
        scene.Coord.ShowGridXZ = true;
        scene.Coord.ShowGridYZ = true;
        scene.Coord.ShowTickLabels = true;

        return scene;
    }

    /// <summary>
    /// 以**黑色前景**（打印 / PDF 导出用的配色）渲染，结果中不得出现任何带色相的颜色。
    /// </summary>
    [Fact]
    public void 打印配色的渲染结果不含彩色() => Sta.Run(() =>
    {
        var scene = CreateRichScene();

        var image = ScenePainter3D.RenderToImage(scene, Colors.Black, new Size(800, 600));

        var colors = new List<Color>();
        CollectColors(image.Drawing, colors);

        Assert.NotEmpty(colors);

        var colored = colors
            .Where(c => c.R != c.G || c.G != c.B)
            .Distinct()
            .ToList();

        Assert.True(colored.Count == 0,
            "渲染结果里出现了带色相的颜色：" +
            string.Join("、", colored.Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}")));
    });

    /// <summary>编辑器配色（浅色前景）同样必须是单色。</summary>
    [Fact]
    public void 编辑器配色的渲染结果不含彩色() => Sta.Run(() =>
    {
        var scene = CreateRichScene();

        var image = ScenePainter3D.RenderToImage(scene, Color.FromRgb(0xE8, 0xE8, 0xE8),
            new Size(800, 600));

        var colors = new List<Color>();
        CollectColors(image.Drawing, colors);

        Assert.NotEmpty(colors);
        Assert.All(colors, c => Assert.True(c.R == c.G && c.G == c.B,
            $"编辑器配色下出现带色相的颜色：#{c.R:X2}{c.G:X2}{c.B:X2}"));
    });

    /// <summary>曲面在未指定颜色时必须跟随前景色，而不是自带一个固定色。</summary>
    [Fact]
    public void 曲面默认跟随前景色()
    {
        var mesh = new GeoMesh3D();
        mesh.Vertices.Add(new Point3D(0, 0, 0));
        mesh.Vertices.Add(new Point3D(1, 0, 0));
        mesh.Vertices.Add(new Point3D(0, 1, 0));
        mesh.Indices.AddRange(new[] { 0, 1, 2 });

        Assert.Null(mesh.FaceColor);

        var coord = new CoordinateSystem3D { Enabled = false };
        var ctx = new RenderContext3D(new Camera3D(), new MathPaperGenerator.Core.Size(400, 300), coord, MathPaperGenerator.Core.Color.Black);

        var primitives = new List<ScenePrimitive3D>();
        mesh.Collect(ctx, primitives);

        var face = Assert.IsType<FacePrimitive3D>(Assert.Single(primitives));

        // 面色的 RGB 必须来自前景色（此处为黑），只有透明度是着色用的
        Assert.Equal(0, face.Color.R);
        Assert.Equal(0, face.Color.G);
        Assert.Equal(0, face.Color.B);
        Assert.Equal(GeoMesh3D.ShadingAlpha, face.Color.A);
    }

    /// <summary>
    /// 曲面是**浅着色**而不是全不透明：明暗已经够表达立体感，
    /// 半透明才能让被挡住的线仍然可见（与"不做隐藏线消除"的既定表现一致），
    /// 打印时也不会糊成一块黑。
    /// </summary>
    [Fact]
    public void 曲面默认为浅着色()
    {
        Assert.True(GeoMesh3D.ShadingAlpha < 255,
            "曲面不透明度不应是 255：全不透明会让被挡住的线完全消失");

        Assert.True(GeoMesh3D.ShadingAlpha > 0 && GeoMesh3D.ShadingAlpha < 200,
            "曲面不透明度应落在『能看出立体感、又不遮住线』的中间区段");
    }

    /// <summary>3D 线型关键字必须与平面几何一致（S A-B dashed / dotted）。</summary>
    [Theory]
    [InlineData("A-B dashed", GeoStrokeStyle.Dashed)]
    [InlineData("A-B dotted", GeoStrokeStyle.Dotted)]
    [InlineData("A-B solid", GeoStrokeStyle.Solid)]
    [InlineData("A-B", GeoStrokeStyle.Solid)]
    public void 线段线型解析(string script, GeoStrokeStyle expected)
    {
        var parser = new GeoScriptParser3D();
        var (objects, _, _, errors) = parser.Parse($"P A(0,0,0); P B(1,0,0); S {script}");

        Assert.Empty(errors);

        var segment = objects.OfType<GeoSegment3D>().Single();
        Assert.Equal(expected, segment.Style);
    }

    /// <summary>
    /// 无法识别的尾部参数必须报错，而不是被静默忽略。
    ///
    /// <para>静默忽略的后果是"用户写了 dashed 却得到实线，还以为是功能坏了"——
    /// 输入被丢掉必须可见。</para>
    /// </summary>
    [Fact]
    public void 无法识别的尾部参数被报错()
    {
        var parser = new GeoScriptParser3D();
        var (_, _, _, errors) = parser.Parse("P A(0,0,0); P B(1,0,0); S A-B dash");

        Assert.Contains(errors, e => e.Contains("dash", StringComparison.Ordinal));
    }

    /// <summary>poly 也支持线型关键字。</summary>
    [Fact]
    public void 多边形线型解析()
    {
        var parser = new GeoScriptParser3D();
        var (objects, _, _, errors) = parser.Parse(
            "P A(0,0,0); P B(1,0,0); P C(1,1,0); poly A-B-C dashed");

        Assert.Empty(errors);

        var polygon = objects.OfType<GeoPolygon3D>().Single();
        Assert.Equal(GeoStrokeStyle.Dashed, polygon.Style);
    }

    /// <summary>递归收集绘图树里用到的全部画刷与画笔颜色。</summary>
    private static void CollectColors(Drawing? drawing, List<Color> colors)
    {
        switch (drawing)
        {
            case null:
                return;

            case DrawingGroup group:
                foreach (var child in group.Children)
                    CollectColors(child, colors);
                return;

            case GeometryDrawing geometry:
                if (geometry.Brush is SolidColorBrush fill) colors.Add(fill.Color);
                if (geometry.Pen?.Brush is SolidColorBrush stroke) colors.Add(stroke.Color);
                return;

            case GlyphRunDrawing glyph:
                if (glyph.ForegroundBrush is SolidColorBrush text) colors.Add(text.Color);
                return;
        }
    }
}
