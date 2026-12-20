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
/// 工作平面与视图匹配的回归测试。
///
/// <para>三视图此前"点不下去、纵向也没法选位置"，根因是工作平面被固定在 XOY：
/// 前视图沿 +Y 看时，鼠标射线完全躺在 XOY 平面内，求交无解。
/// 这类问题的表现是"操作没反应"，用户无从判断原因。</para>
/// </summary>
public class WorkPlane3DTests
{
    private static Camera3D PresetCamera(ViewPreset preset)
    {
        var camera = new Camera3D { IsOrthographic = preset != ViewPreset.Perspective };
        camera.ApplyPreset(preset);
        return camera;
    }

    /// <summary>每个正交视图推荐的工作平面必须与它的视线方向垂直。</summary>
    [Theory]
    [InlineData(ViewPreset.Top, WorkPlane.XY)]
    [InlineData(ViewPreset.Front, WorkPlane.XZ)]
    [InlineData(ViewPreset.Side, WorkPlane.YZ)]
    public void 正交视图推荐与之垂直的工作平面(ViewPreset preset, WorkPlane expected)
    {
        Assert.Equal(expected, Projection3D.SuggestWorkPlane(PresetCamera(preset)));
    }

    /// <summary>推荐的平面必须在对应视图下可用（这是"能点下去"的直接前提）。</summary>
    [Theory]
    [InlineData(ViewPreset.Top, WorkPlane.XY)]
    [InlineData(ViewPreset.Front, WorkPlane.XZ)]
    [InlineData(ViewPreset.Side, WorkPlane.YZ)]
    public void 推荐的平面在对应视图下可用(ViewPreset preset, WorkPlane plane)
    {
        Assert.True(Projection3D.IsWorkPlaneUsable(PresetCamera(preset), plane));
    }

    /// <summary>
    /// 反过来：XOY 平面在前视图与侧视图下**不可用** —— 这正是三视图点不下去的根因，
    /// 也说明"自动跟着视图换平面"不是锦上添花而是必需。
    /// </summary>
    [Theory]
    [InlineData(ViewPreset.Front)]
    [InlineData(ViewPreset.Side)]
    public void XOY平面在前视图与侧视图下不可用(ViewPreset preset)
    {
        Assert.False(Projection3D.IsWorkPlaneUsable(PresetCamera(preset), WorkPlane.XY));
    }

    /// <summary>顶视图沿 -Z 看，XOY 平面正是它该用的平面。</summary>
    [Fact]
    public void XOY平面在顶视图下可用()
    {
        Assert.True(Projection3D.IsWorkPlaneUsable(PresetCamera(ViewPreset.Top), WorkPlane.XY));
    }

    /// <summary>
    /// 推荐平面必须真的能求出交点（不只是"夹角够大"）：用屏幕中心发一条射线验证。
    /// </summary>
    [Theory]
    [InlineData(ViewPreset.Top)]
    [InlineData(ViewPreset.Front)]
    [InlineData(ViewPreset.Side)]
    public void 推荐平面能求出交点(ViewPreset preset)
    {
        var camera = PresetCamera(preset);
        var viewport = new Size(400, 300);
        var center = new Point(viewport.Width / 2, viewport.Height / 2);

        var plane = Projection3D.SuggestWorkPlane(camera);

        Assert.True(Projection3D.TryPickWorkPlane(camera, viewport, center, plane, 0, out var hit),
            $"在 {preset} 视图下，推荐的 {plane} 平面应当能求出落点");

        // 落点必须真的落在该平面上
        var normal = Projection3D.GetPlaneNormal(plane);
        Assert.Equal(0.0, Vector3D.DotProduct((Vector3D)hit, normal), 6);
    }

    /// <summary>
    /// 前视图下用推荐的 XOZ 平面，落点的 Y 必须恒为 0 —— 这样纵向（Z）位置才是可控的，
    /// 也就是"能在不同高度上添加点"。
    /// </summary>
    [Fact]
    public void 前视图下可以在不同高度落点()
    {
        var camera = PresetCamera(ViewPreset.Front);
        var viewport = new Size(400, 300);

        var low = new Point(viewport.Width / 2, viewport.Height * 0.85);
        var high = new Point(viewport.Width / 2, viewport.Height * 0.15);

        Assert.True(Projection3D.TryPickWorkPlane(camera, viewport, low, WorkPlane.XZ, 0, out var lowHit));
        Assert.True(Projection3D.TryPickWorkPlane(camera, viewport, high, WorkPlane.XZ, 0, out var highHit));

        // 屏幕上方的点应对应更大的世界 Z（否则"上下颠倒"，用户会更难定位）
        Assert.True(highHit.Z > lowHit.Z,
            $"前视图里屏幕上方的点应落在更高的 Z 上：低处 Z={lowHit.Z:0.##}，高处 Z={highHit.Z:0.##}");

        // 两个落点都必须落在 XOZ 平面内
        Assert.Equal(0.0, lowHit.Y, 6);
        Assert.Equal(0.0, highHit.Y, 6);
    }

    // ===== 手柄灵敏度 =====

    /// <summary>
    /// 平移的换算必须按"该轴在屏幕上的投影比例"归一化，并且对**垂直于轴的鼠标移动不敏感**。
    ///
    /// <para>此前用射线投影：轴接近正对视线时标量会被放大几十倍（"轻轻一拖就飞出去"），
    /// 而且垂直方向拖动也会让物体乱走。</para>
    /// </summary>
    /// <summary>Core Point → WPF Point（gizmo 公开 API 收 WPF 类型）。</summary>
    private static System.Windows.Point Wpf(MathPaperGenerator.Core.Point p) => new(p.X, p.Y);

    [Fact]
    public void 平移只响应当前轴方向的鼠标移动()
    {
        var camera = new Camera3D();
        camera.ApplyPreset(ViewPreset.Perspective);

        var scene = new Scene3D { Camera = camera, Coord = new CoordinateSystem3D { Enabled = false } };
        var ctx = new RenderContext3D(camera, new MathPaperGenerator.Core.Size(600, 400), scene.Coord,
            MathPaperGenerator.Core.Color.White);

        var origin = new Point3D(0, 0, 0);
        var gizmo = new TransformGizmo { Mode = GizmoMode.Translate };

        // 找一个轴上可命中的屏幕点：直接取 X 轴的屏幕中点
        GizmoScreenAxis? target = null;

        foreach (var item in gizmo.BuildScreenAxes(origin, ctx))
        {
            if (item.Axis == GizmoAxis.X) target = item;
        }

        Assert.True(target.HasValue, "应当能取到 X 轴的屏幕线段");

        var grab = new Point(
            (target!.Value.Origin.X + target.Value.Tip.X) / 2,
            (target.Value.Origin.Y + target.Value.Tip.Y) / 2);

        var session = gizmo.TryBeginDrag(grab, origin, ctx);
        Assert.NotNull(session);

        // 投影比例应当是个合理值（正对视线时才趋近 0）
        Assert.True(session!.PixelsPerWorldUnit >= TransformGizmo.MinPixelsPerWorldUnit,
            $"默认视角下 X 轴的投影比例应足够大，实际 {session.PixelsPerWorldUnit:0.##}");

        // 1) 沿轴方向拖 20 像素 → 必须产生位移
        var along = new Point(grab.X + session.ScreenAxisDirection.X * 20,
            grab.Y + session.ScreenAxisDirection.Y * 20);

        Assert.True(gizmo.TryUpdate(session, along, ctx, new SnapSettings { PositionSnapEnabled = false },
            out var moved));

        Assert.True(moved.Translation.Length > 1e-6, "沿轴方向拖动应当产生位移");

        // 2) 垂直于轴拖 20 像素 → 位移应当为 0（这是"不再乱走"的关键）
        var perpendicular = new Point(grab.X - session.ScreenAxisDirection.Y * 20,
            grab.Y + session.ScreenAxisDirection.X * 20);

        Assert.True(gizmo.TryUpdate(session, perpendicular, ctx,
            new SnapSettings { PositionSnapEnabled = false }, out var side));

        Assert.True(side.Translation.Length < 1e-9,
            $"垂直于箭头拖动不应产生位移，实际位移 {side.Translation.Length:0.####}");
    }
}
