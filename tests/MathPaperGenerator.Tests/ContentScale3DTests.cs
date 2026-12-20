using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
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
/// 文档导出的**显示缩放补偿**回归测试。
///
/// <para>用户报告："双击进入编辑，切换为某个视角后再点确定，就会出现几何线条很细、点标很小的情况，
/// 但图形在转动前后大小没变化"。</para>
///
/// <para>根因是 <c>GetDisplaySize</c> 把显示宽度钳制在 120~320：一张铺满 900 像素渲染视口的图
/// 会被压到约 280 像素，线宽与点标跟着一起变细，而**图的整体大小因为钳制看起来没变**。
/// 补偿的方式是按显示尺寸反推系数、用放大后的线宽重新渲染 —— 与 2D 的
/// <c>ExportToDrawing</c> 同一套做法。</para>
///
/// <para>注意：在自动取景上线之后，**每个**场景都会铺满视口，因此这个补偿始终是必需的
/// （系数稳定在 2~3.5）。没有这条测试，补偿很容易在某次重构里被悄悄丢掉，
/// 而现象只在"插入文档之后"才出现。</para>
/// </summary>
public class ContentScale3DTests
{
    /// <summary>造一个已按坐标范围取景的场景（与脚本导入后的状态一致）。</summary>
    private static GeometryEditData CreateFittedScene()
    {
        var coord = new CoordinateSystem3D
        {
            Enabled = true,
            XMin = -1, XMax = 3,
            YMin = -1, YMax = 3,
            ZMin = -1, ZMax = 3,
        };

        var objects = new List<GeoObject3D>
        {
            new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" },
            new GeoPoint3D { Position = new Point3D(2, 0, 0), Label = "B" },
            new GeoPoint3D { Position = new Point3D(2, 2, 0), Label = "C" },
        };

        objects.Add(new GeoSegment3D
        {
            Start = (GeoPoint3D)objects[0],
            End = (GeoPoint3D)objects[1],
        });

        objects.Add(new GeoSegment3D
        {
            Start = (GeoPoint3D)objects[1],
            End = (GeoPoint3D)objects[2],
        });

        var built = Scene3DBuilder.Build(objects, coord, null);

        return new GeometryEditData
        {
            Dimension = GeometryDimension.ThreeD,
            Scene3D = built.Scene.ToJson(),
        };
    }

    /// <summary>递归收集绘图树里的全部画笔宽度与字体大小。</summary>
    private static void CollectSizes(Drawing? drawing, List<double> penWidths)
    {
        switch (drawing)
        {
            case null:
                return;

            case DrawingGroup group:
                foreach (var child in group.Children)
                    CollectSizes(child, penWidths);
                return;

            case GeometryDrawing geometry:
                if (geometry.Pen != null) penWidths.Add(geometry.Pen.Thickness);
                return;

            case GlyphRunDrawing glyph:
                if (glyph.GlyphRun != null) penWidths.Add(glyph.GlyphRun.FontRenderingEmSize);
                return;
        }
    }

    /// <summary>
    /// 铺满视口的图在导出时**必须**被补偿放大线宽。
    ///
    /// <para>图形线原始线宽是 1.5；补偿后应当明显大于它（系数约 2~3.5）。</para>
    /// </summary>
    [Fact]
    public void 导出时线宽被补偿放大() => Sta.Run(() =>
    {
        var data = CreateFittedScene();

        // 与文档嵌入一致的渲染尺寸
        var image = GeoRenderHelper.Render(data, Brushes.White, 900, 640);

        var widths = new List<double>();
        CollectSizes(image.Drawing, widths);

        Assert.NotEmpty(widths);

        var maxWidth = widths.Max();

        // 未补偿时最大线宽就是 1.8（坐标轴）；补偿后必然显著更大
        Assert.True(maxWidth > 3.0,
            $"线宽应被显示缩放补偿放大，实际最大线宽只有 {maxWidth:0.##}；"
            + "若为 1.8 左右说明补偿已丢失（后果是插入文档后线条极细）");

        // 补偿后的线宽应为原始线宽的 2 倍以上（900 像素的内容会被压到 320 以内）
        Assert.True(maxWidth / 1.8 > 2.0,
            $"补偿倍数过低：{maxWidth / 1.8:0.##}×");
    });

    /// <summary>
    /// 视口的交互渲染**不能**被补偿：那里的线宽就该是屏幕上的绝对粗细。
    /// </summary>
    [Fact]
    public void 交互视口的渲染不被补偿() => Sta.Run(() =>
    {
        var scene = new Scene3D();
        scene.Coord.Enabled = false;

        var ctx = new RenderContext3D(scene.Camera, new MathPaperGenerator.Core.Size(900, 640), scene.Coord, MathPaperGenerator.Core.Color.White);

        Assert.Equal(1.0, ctx.ContentScale, 9);

        var image = ScenePainter3D.RenderToImage(scene, Colors.White, new Size(900, 640));

        var widths = new List<double>();
        CollectSizes(image.Drawing, widths);

        // 场景里只有坐标系（已关闭）→ 不应出现被放大过的粗线
        if (widths.Count > 0)
            Assert.True(widths.Max() < 2.0, $"视口渲染不应补偿，实际最大线宽 {widths.Max():0.##}");
    });

    /// <summary>内容极小时（未取景的场景）系数为 1，不应把线画得更细。</summary>
    [Fact]
    public void 内容很小时不缩小线宽() => Sta.Run(() =>
    {
        // 关闭坐标系 → 没有坐标范围可依，取景退回图形包围盒；
        // 这里刻意只放一个点，内容尺度极小
        var scene = new Scene3D();
        scene.Coord.Enabled = false;
        scene.Objects.Add(new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" });

        var data = new GeometryEditData
        {
            Dimension = GeometryDimension.ThreeD,
            Scene3D = scene.ToJson(),
        };

        var image = GeoRenderHelper.Render(data, Brushes.White, 900, 640);

        var widths = new List<double>();
        CollectSizes(image.Drawing, widths);

        // 补偿系数有 1 的下界：任何画笔都不该比原始线宽更细
        Assert.All(widths, w => Assert.True(w >= 0.8 - 1e-9,
            $"补偿不应把线画得更细，实际出现 {w:0.###}"));
    });
}
