using System.Linq;
using MathPaperGenerator.GeometryEditor;
using Xunit;

using Point = MathPaperGenerator.Core.Point;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 2D 吸附引擎的回归测试。
///
/// <para>这些用例覆盖"平面几何编辑器最难用的一环"：点必须能吸到线/圆上，
/// 端点必须复用已有点，交点/中点要能精确落位，且吸附半径按屏幕像素换算。</para>
/// </summary>
public class SnapEngine2DTests
{
    private static GeoSnapEngine2D CreateEngine(double tolerancePixels = 12) =>
        new() { TolerancePixels = tolerancePixels };

    [Fact]
    public void 光标靠近已有点时复用该对象()
    {
        var engine = CreateEngine();
        var point = new GeoPoint(new Point(0, 0), "A");

        var result = engine.Snap(new GeoObject[] { point }, new Point(4, 3));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.Point, result!.Kind);
        Assert.Same(point, result.ExistingPoint);
        Assert.Equal(new Point(0, 0), result.Position);
    }

    [Fact]
    public void 吸附半径按像素换算()
    {
        var point = new GeoPoint(new Point(0, 0), "A");
        var objects = new GeoObject[] { point };

        // 12px × 0.1 = 1.2 个模型单位：距离 1.5 不应吸附
        Assert.Null(CreateEngine(12).Snap(objects, new Point(1.5, 0), unitsPerPixel: 0.1));

        // 12px × 0.2 = 2.4 个模型单位：距离 1.5 应当吸附
        Assert.NotNull(CreateEngine(12).Snap(objects, new Point(1.5, 0), unitsPerPixel: 0.2));
    }

    [Fact]
    public void 光标在线段附近时吸附到线段上的投影点()
    {
        var start = new GeoPoint(new Point(0, 0), "A");
        var end = new GeoPoint(new Point(100, 0), "B");
        var segment = new GeoSegment(start, end);

        var result = CreateEngine().Snap(new GeoObject[] { segment }, new Point(10, 0.5));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.OnSegment, result!.Kind);
        Assert.Same(segment, result.Target);
        Assert.Equal(10, result.Position.X, 6);
        Assert.Equal(0, result.Position.Y, 6);
        Assert.Equal(0.1, result.Parameter, 6);
    }

    [Fact]
    public void 光标在圆附近时吸附到圆周()
    {
        var center = new GeoPoint(new Point(0, 0), "O");
        var radiusPoint = new GeoPoint(new Point(5, 0), "A");
        var circle = new GeoCircle(center, radiusPoint);

        var result = CreateEngine().Snap(new GeoObject[] { circle }, new Point(0, 5.4));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.OnCircle, result!.Kind);
        Assert.Same(circle, result.Target);
        Assert.Equal(0, result.Position.X, 6);
        Assert.Equal(5, result.Position.Y, 6);
        Assert.Equal(System.Math.PI / 2, result.Parameter, 6);
    }

    [Fact]
    public void 光标在椭圆附近时吸附到椭圆轮廓()
    {
        var center = new GeoPoint(new Point(0, 0), "O");
        var rx = new GeoPoint(new Point(10, 0), "X");
        var ry = new GeoPoint(new Point(0, 5), "Y");
        var ellipse = new GeoEllipse(center, rx, ry);

        var result = CreateEngine().Snap(new GeoObject[] { ellipse }, new Point(0, 5.5));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.OnEllipse, result!.Kind);
        Assert.Equal(0, result.Position.X, 6);
        Assert.Equal(5, result.Position.Y, 6);
    }

    [Fact]
    public void 两条线段的交点优先于点在中点()
    {
        var a1 = new GeoPoint(new Point(0, 0));
        var a2 = new GeoPoint(new Point(10, 0));
        var b1 = new GeoPoint(new Point(5, -5));
        var b2 = new GeoPoint(new Point(5, 5));

        var horizontal = new GeoSegment(a1, a2);
        var vertical = new GeoSegment(b1, b2);

        var result = CreateEngine().Snap(
            new GeoObject[] { horizontal, vertical }, new Point(5.3, 0.2));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.Intersection, result!.Kind);
        Assert.Equal(5, result.Position.X, 6);
        Assert.Equal(0, result.Position.Y, 6);
    }

    [Fact]
    public void 线段与圆的交点可被吸附()
    {
        var center = new GeoPoint(new Point(0, 0), "O");
        var radiusPoint = new GeoPoint(new Point(5, 0), "A");
        var circle = new GeoCircle(center, radiusPoint);
        var s1 = new GeoPoint(new Point(-10, 0));
        var s2 = new GeoPoint(new Point(10, 0));
        var diameter = new GeoSegment(s1, s2);

        var result = CreateEngine().Snap(
            new GeoObject[] { circle, diameter }, new Point(5.2, 0.1));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.Intersection, result!.Kind);
        Assert.Equal(5, result.Position.X, 6);
        Assert.Equal(0, result.Position.Y, 6);
    }

    [Fact]
    public void 两圆的交点可被吸附()
    {
        var c1 = new GeoCircle(
            new GeoPoint(new Point(0, 0)), new GeoPoint(new Point(5, 0)));
        var c2 = new GeoCircle(
            new GeoPoint(new Point(8, 0)), new GeoPoint(new Point(13, 0)));

        var result = CreateEngine().Snap(new GeoObject[] { c1, c2 }, new Point(4.2, 3.1));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.Intersection, result!.Kind);
        Assert.Equal(4, result.Position.X, 6);
        Assert.Equal(3, result.Position.Y, 6);
    }

    [Fact]
    public void 线段中点可被吸附并带附着参数()
    {
        var start = new GeoPoint(new Point(0, 0));
        var end = new GeoPoint(new Point(100, 0));
        var segment = new GeoSegment(start, end);

        var result = CreateEngine().Snap(new GeoObject[] { segment }, new Point(50, 2));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.Midpoint, result!.Kind);
        Assert.Same(segment, result.Target);
        Assert.Equal(0.5, result.Parameter, 6);
        Assert.Equal(50, result.Position.X, 6);
    }

    [Fact]
    public void 射线只吸附起点前方的区域()
    {
        var start = new GeoPoint(new Point(0, 0));
        var through = new GeoPoint(new Point(10, 0));
        var ray = new GeoRay(start, through);

        Assert.NotNull(CreateEngine(5).Snap(new GeoObject[] { ray }, new Point(10.4, 0.3)));
        Assert.Null(CreateEngine(5).Snap(new GeoObject[] { ray }, new Point(-10, 0.3)));
    }

    [Fact]
    public void 已有点优先于对象上的投影点()
    {
        var start = new GeoPoint(new Point(0, 0));
        var end = new GeoPoint(new Point(100, 0));
        var segment = new GeoSegment(start, end);
        var point = new GeoPoint(new Point(50, 0.3), "P");

        var result = CreateEngine().Snap(
            new GeoObject[] { segment, point }, new Point(50, 0.4));

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.Point, result!.Kind);
        Assert.Same(point, result.ExistingPoint);
    }

    [Fact]
    public void 附着点会跟随线段端点移动()
    {
        var start = new GeoPoint(new Point(0, 0), "A");
        var end = new GeoPoint(new Point(10, 0), "B");
        var segment = new GeoSegment(start, end);
        var attached = new GeoPoint(new Point(5, 0), "P")
        {
            IsInterpolated = true,
            AttachedObjectId = segment.Id,
            AttachedParameter = 0.5,
        };

        var objects = new GeoObject[] { start, end, segment, attached };

        end.Position = new Point(20, 0);
        GeoAttachment2D.RefreshAttachedPoints(objects);

        Assert.Equal(10, attached.Position.X, 6);
        Assert.Equal(0, attached.Position.Y, 6);
    }

    [Fact]
    public void 圆上的附着点会跟随圆心与半径变化()
    {
        var center = new GeoPoint(new Point(0, 0), "O");
        var radiusPoint = new GeoPoint(new Point(5, 0), "A");
        var circle = new GeoCircle(center, radiusPoint);
        var attached = new GeoPoint(new Point(0, 5), "P")
        {
            IsInterpolated = true,
            AttachedObjectId = circle.Id,
            AttachedParameter = System.Math.PI / 2,
        };

        var objects = new GeoObject[] { center, radiusPoint, circle, attached };

        center.Position = new Point(10, 0);
        radiusPoint.Position = new Point(15, 0);
        GeoAttachment2D.RefreshAttachedPoints(objects);

        Assert.Equal(10, attached.Position.X, 6);
        Assert.Equal(5, attached.Position.Y, 6);
    }

    [Fact]
    public void 附着对象被删除后退化为自由点()
    {
        var start = new GeoPoint(new Point(0, 0));
        var end = new GeoPoint(new Point(10, 0));
        var segment = new GeoSegment(start, end);
        var attached = new GeoPoint(new Point(5, 0))
        {
            IsInterpolated = true,
            AttachedObjectId = segment.Id,
            AttachedParameter = 0.5,
        };

        // 只保留点和附着点，线段被删掉
        var objects = new GeoObject[] { start, end, attached };
        GeoAttachment2D.RefreshAttachedPoints(objects);

        Assert.False(attached.IsInterpolated);
        Assert.Null(attached.AttachedObjectId);
    }

    [Fact]
    public void 排除正在拖动的点()
    {
        var dragged = new GeoPoint(new Point(0, 0), "A");
        var other = new GeoPoint(new Point(6, 0), "B");

        var result = CreateEngine().Snap(
            new GeoObject[] { dragged, other }, new Point(1, 0), exclude: dragged);

        Assert.NotNull(result);
        Assert.Equal(GeoSnapKind.Point, result!.Kind);
        Assert.Same(other, result.ExistingPoint);
    }
}
