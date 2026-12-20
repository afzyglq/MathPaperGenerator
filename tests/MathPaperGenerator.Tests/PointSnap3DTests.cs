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
/// 立体几何的**点吸附**回归测试。
///
/// <para>这条行为是"连线丝滑"的关键：点击靠近已有点时必须**复用**那个点，
/// 而不是在附近新建一个点。不复用的话，正方体 12 条棱会变成 24 个互不相干的点——
/// 表面看画得出来，但拖动任一顶点时棱不会跟着动，图形随后就散了，
/// 而且不报任何错误。</para>
/// </summary>
public class PointSnap3DTests
{
    private static readonly Size Viewport = new(800, 600);

    private static GeometryCanvas3D CreateCanvas()
    {
        var canvas = new GeometryCanvas3D();
        canvas.Measure(new System.Windows.Size(Viewport.Width, Viewport.Height));
        canvas.Arrange(new Rect(0, 0, Viewport.Width, Viewport.Height));
        return canvas;
    }

    /// <summary>把一个世界坐标点投影到画布坐标（单视图下局部坐标即画布坐标）。</summary>
    private static bool TryProject(GeometryCanvas3D canvas, Point3D world, out Point screen) =>
        Projection3D.TryWorldToScreen(canvas.Scene.Camera, Viewport, world, out screen, out _);

    /// <summary>Core Point → WPF Point（画布公开 API 收 WPF 类型）。</summary>
    private static System.Windows.Point Wpf(MathPaperGenerator.Core.Point p) => new(p.X, p.Y);

    [Fact]
    public void 光标落在已有点上时吸附到该点() => Sta.Run(() =>
    {
        using var canvas = CreateCanvas();

        var point = new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" };
        canvas.Scene.Objects.Add(point);

        Assert.True(TryProject(canvas, point.Position, out var screen));

        // 正对点上：必须吸附到**同一个对象**（而不是坐标相同的副本）
        Assert.Same(point, canvas.FindSnapPointAt(Wpf(screen)));
    });

    [Fact]
    public void 光标远离已有点时不吸附() => Sta.Run(() =>
    {
        using var canvas = CreateCanvas();

        canvas.Scene.Objects.Add(new GeoPoint3D { Position = new Point3D(0, 0, 0) });

        Assert.True(TryProject(canvas, new Point3D(0, 0, 0), out var screen));

        // 偏移量明显超过默认容差（14 像素）
        var far = new Point(screen.X + 60, screen.Y + 60);
        Assert.Null(canvas.FindSnapPointAt(Wpf(far)));
    });

    /// <summary>容差边界：略小于容差应吸附，略大于则不吸附。</summary>
    [Fact]
    public void 吸附容差边界符合预期() => Sta.Run(() =>
    {
        using var canvas = CreateCanvas();

        var point = new GeoPoint3D { Position = new Point3D(0, 0, 0) };
        canvas.Scene.Objects.Add(point);

        Assert.True(TryProject(canvas, point.Position, out var screen));

        var inside = new Point(screen.X + canvas.SnapToPointTolerance - 3, screen.Y);
        var outside = new Point(screen.X + canvas.SnapToPointTolerance + 5, screen.Y);

        Assert.Same(point, canvas.FindSnapPointAt(Wpf(inside)));
        Assert.Null(canvas.FindSnapPointAt(Wpf(outside)));
    });

    /// <summary>多个已有点都在容差内时，取屏幕距离最近的那个。</summary>
    [Fact]
    public void 多个候选点时取最近的一个() => Sta.Run(() =>
    {
        using var canvas = CreateCanvas();

        var near = new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "N" };
        var far = new GeoPoint3D { Position = new Point3D(3, 0, 0), Label = "F" };

        canvas.Scene.Objects.Add(near);
        canvas.Scene.Objects.Add(far);

        Assert.True(TryProject(canvas, near.Position, out var nearScreen));
        Assert.True(TryProject(canvas, far.Position, out var farScreen));

        var toFar = farScreen - nearScreen;
        var separation = toFar.Length;

        // 若两点在屏幕上太近，这个用例就没有区分度，跳过让它保持稳定
        if (separation < canvas.SnapToPointTolerance * 3)
            return;

        // 从 near 朝 far 方向偏 8 像素：落在 near 的容差内、且远离 far 的容差。
        // 不用两点的正中 —— 那已经超出任何一个点的容差（本例中两点相距约 60 像素），
        // 结果是两边都不吸附，测不出"取最近的那个"。
        var step = 8.0 / separation;
        var probe = new Point(nearScreen.X + toFar.X * step, nearScreen.Y + toFar.Y * step);

        Assert.Same(near, canvas.FindSnapPointAt(Wpf(probe)));
    });

    /// <summary>隐藏的点不参与吸附（否则会吸到看不见的位置）。</summary>
    [Fact]
    public void 隐藏的点不参与吸附() => Sta.Run(() =>
    {
        using var canvas = CreateCanvas();

        var point = new GeoPoint3D { Position = new Point3D(0, 0, 0), IsVisible = false };
        canvas.Scene.Objects.Add(point);

        Assert.True(TryProject(canvas, point.Position, out var screen));

        Assert.Null(canvas.FindSnapPointAt(Wpf(screen)));
    });

    /// <summary>
    /// 复用已有点的画法必须建立**引用共享**：线段的两端就是场景里那两个点对象本身。
    /// 这是"拖顶点能带动所有挂在它上面的线段"的前提。
    /// </summary>
    [Fact]
    public void 复用已有点建立引用共享()
    {
        var a = new GeoPoint3D { Position = new Point3D(0, 0, 0), Label = "A" };
        var b = new GeoPoint3D { Position = new Point3D(1, 0, 0), Label = "B" };

        // 两条线段共用 a、b：这是吸附复用应有的结果
        var first = new GeoSegment3D { Start = a, End = b };
        var second = new GeoSegment3D { Start = b, End = a };

        Assert.Same(first.End, second.Start);

        // 移动共享点，两条线段应同时改变
        b.Position = new Point3D(5, 5, 5);

        Assert.Equal(new Point3D(5, 5, 5), first.End.Position);
        Assert.Equal(new Point3D(5, 5, 5), second.Start.Position);
    }
}
