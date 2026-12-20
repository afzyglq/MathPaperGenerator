using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="GeoRenderHelper"/> 的回归测试。
///
/// 本类要坐实两件在重构中"看起来对、错了却很难发现"的事：
/// <list type="number">
/// <item><b>复用画布不会串内容</b>：为了省掉每张图新建画布（及其 30fps 定时器）的开销，
/// 现在复用一台离屏画布。若某次渲染漏重置了状态，上一张图的内容就会混进下一张——
/// 这里用"连续渲染两张不同的图后，再渲染第一张，与全新画布的渲染结果逐像素比对"来锁死。</item>
/// <item><b>不再污染调用方的坐标系</b>：渲染中的"自动适配画布"会改写 <c>Origin</c>/<c>Scale</c>。
/// 改动前 <c>GeometryCanvas.RenderEditData</c> 与 <c>DocScriptParser</c> 直接共享调用方的
/// <see cref="CoordinateSystem"/>，等于导出一次就把工程里保存的几何数据改了。</item>
/// </list>
///
/// 所有测试体都包在 <see cref="Sta.Run"/> 中：几何画布是 WPF <c>FrameworkElement</c>，需要 STA 线程。
/// 另外由于渲染缓存与复用画布都是按线程隔离的（<c>[ThreadStatic]</c>），
/// 每个测试各自的 STA 线程天然拿到干净的缓存。
/// </summary>
public class GeoRenderHelperTests
{
    private const double CanvasWidth = 700;
    private const double CanvasHeight = 500;

    /// <summary>造一张有实际内容的坐标系图（开启坐标轴、网格与刻度，避免落到"空图占位"分支）。</summary>
    private static CoordinateSystem Grid(double min, double max) => new()
    {
        Enabled = true,
        ShowGrid = true,
        ShowAllTicks = true,
        ShowTickLabels = true,
        TickInterval = 1,
        XMin = min,
        XMax = max,
        YMin = min,
        YMax = max,
    };

    private static GeometryEditData Data(CoordinateSystem coord) => new()
    {
        Objects = new List<GeoObject>(),
        Functions = new List<FunctionDef>(),
        Coord = coord,
        UseMathCoords = false,
    };

    /// <summary>把渲染结果画到固定尺寸位图上取像素，用于比对"两次渲染是否真的相同"。</summary>
    private static byte[] Rasterize(DrawingImage image)
    {
        const int width = 240;
        const int height = 180;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            dc.DrawImage(image, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    [Fact]
    public void 相同内容与前景色_命中缓存返回同一实例() => Sta.Run(() =>
    {
        var data = Data(Grid(-10, 10));

        var first = GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, "same-content");
        var second = GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, "same-content");

        Assert.Same(first, second);
    });

    [Fact]
    public void 前景色不同_不共享缓存条目() => Sta.Run(() =>
    {
        var data = Data(Grid(-10, 10));

        var light = GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, "same-content");
        var black = GeoRenderHelper.Render(data, Brushes.Black, CanvasWidth, CanvasHeight, "same-content");

        Assert.NotSame(light, black);
    });

    [Fact]
    public void 画布尺寸不同_不共享缓存条目() => Sta.Run(() =>
    {
        var data = Data(Grid(-10, 10));

        // 尺寸必须参与缓存键：AutoFitToCanvas 依赖画布尺寸，
        // 而历史调用点的尺寸并不一致（700x500 与 800x600）
        var small = GeoRenderHelper.Render(data, null, 700, 500, "same-content");
        var large = GeoRenderHelper.Render(data, null, 800, 600, "same-content");

        Assert.NotSame(small, large);
    });

    [Fact]
    public void 不传缓存键时不使用缓存() => Sta.Run(() =>
    {
        var data = Data(Grid(-10, 10));

        var first = GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, cacheKey: null);
        var second = GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, cacheKey: null);

        Assert.NotSame(first, second);
    });

    [Fact]
    public void 缓存有界_超出上限后淘汰最早的条目() => Sta.Run(() =>
    {
        var data = Data(Grid(-10, 10));

        // 上限 64：先塞满并记下第一条，再塞 10 条把它挤出去
        var firstEntry = GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, "key-000");

        for (int i = 1; i < 74; i++)
            GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, $"key-{i:000}");

        var afterEviction = GeoRenderHelper.Render(data, null, CanvasWidth, CanvasHeight, "key-000");

        // 被淘汰后重新渲染会得到新实例；若仍命中缓存则说明缓存没有上限
        Assert.NotSame(firstEntry, afterEviction);
    });

    /// <summary>回归：渲染不得改写调用方传入的坐标系（改动前 RenderEditData / DocScriptParser 会）。</summary>
    [Fact]
    public void 渲染不改写调用方的坐标系() => Sta.Run(() =>
    {
        var coord = new CoordinateSystem
        {
            Enabled = true,
            Origin = new MathPaperGenerator.Core.Point(300, 250),
            Scale = 40,
            XMin = -10,
            XMax = 10,
            YMin = -7,
            YMax = 7,
            AutoFit = false,
        };

        var originBefore = coord.Origin;
        var scaleBefore = coord.Scale;

        GeoRenderHelper.Render(Data(coord), null, CanvasWidth, CanvasHeight, cacheKey: null);

        Assert.Equal(originBefore, coord.Origin);
        Assert.Equal(scaleBefore, coord.Scale, 6);
        Assert.False(coord.AutoFit);
    });

    /// <summary>
    /// 回归（复用画布不串内容）：先渲染 A，再渲染一张明显不同的 B，然后重新渲染 A，
    /// 结果必须与"用全新画布渲染 A"逐像素一致。
    /// </summary>
    [Fact]
    public void 复用画布不串内容_与全新画布结果一致() => Sta.Run(() =>
    {
        var gridA = Grid(-10, 10);
        var gridB = Grid(-2, 2);
        gridB.ShowGrid = false;
        gridB.ShowAllTicks = false;
        gridB.TickInterval = 0.5;

        // 不传缓存键，确保每次都是真的重新渲染
        GeoRenderHelper.Render(Data(gridA), null, CanvasWidth, CanvasHeight, cacheKey: null);
        GeoRenderHelper.Render(Data(gridB), null, CanvasWidth, CanvasHeight, cacheKey: null);
        var reused = GeoRenderHelper.Render(Data(gridA), null, CanvasWidth, CanvasHeight, cacheKey: null);

        // 参照组：改动前的行为——每次新建画布
        var fresh = RenderWithFreshCanvas(Data(gridA));

        Assert.Equal(Rasterize(fresh), Rasterize(reused));
    });

    /// <summary>用全新画布渲染，作为"复用是否等价"的参照实现。</summary>
    private static DrawingImage RenderWithFreshCanvas(GeometryEditData data)
    {
        using var canvas = new GeometryCanvas(enableAnimation: false);

        canvas.Objects.Clear();
        canvas.Functions.Clear();

        var coord = (data.Coord ?? new CoordinateSystem()).Clone();
        coord.AutoFit = true;
        canvas.Coord = coord;
        canvas.UseMathCoords = data.UseMathCoords;

        canvas.Measure(new Size(CanvasWidth, CanvasHeight));
        canvas.Arrange(new Rect(0, 0, CanvasWidth, CanvasHeight));
        canvas.UpdateLayout();

        return canvas.ExportToDrawing(GeometryCanvas.DefaultForeground);
    }
}
