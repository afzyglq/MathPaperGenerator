using System;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 场景自动取景：把相机对准场景（含坐标范围）并调整到合适大小。
///
/// <para><b>为什么必须有这一步</b>：平面几何的坐标范围会被自动铺满画布
/// （<c>Coord.AutoFit</c>），所以图形永远占满画面、点标与图形的比例恒定。
/// 立体几何最初没有对应机制，而相机的取景参数（<c>FocusDistance</c> /
/// <c>OrthographicHeight</c>）是**绝对**的：用户声明 <c>range x[-1,1]</c> 这样一个 2×2 的场景时，
/// 图形在画面里只占很小一块，而点标与点标签都是**固定像素**大小 ——
/// 于是看起来"小圆点特别大、点标也跟着乱"。根因在取景，不在点标。</para>
///
/// <para>取景范围优先采用**声明的坐标范围**（与平面几何"用坐标系统划定范围"完全对应），
/// 坐标系关闭或范围无效时才退回到图形自身的包围盒。</para>
/// </summary>
public static class Scene3DFraming
{
    /// <summary>
    /// 自动取景的默认余量。
    ///
    /// <para>略大于 1：图形不该顶到画面边缘，否则点标签与坐标轴末端的字母会被裁掉。</para>
    /// </summary>
    public const double DefaultMargin = 1.25;

    /// <summary>
    /// 把相机对准场景并调整取景尺度。
    /// </summary>
    /// <param name="aspect">目标视口的宽高比（宽 / 高）。必须传入，否则宽屏下左右两侧会被裁掉。</param>
    /// <returns>是否成功取景（空场景返回 false，调用方应保留原视角）。</returns>
    public static bool FitCameraToScene(Scene3D scene, Camera3D camera, double aspect,
        double margin = DefaultMargin)
    {
        if (scene == null || camera == null) return false;
        if (!TryGetFramingSphere(scene, out var center, out var radius)) return false;

        FitCamera(camera, center, radius, aspect, margin);
        return true;
    }

    /// <summary>
    /// 按给定的包围球摆放相机。
    ///
    /// <para>与 <see cref="FitCameraToScene"/> 分开，是为了让**多视图**用同一个包围球
    /// 分别适配四台相机 —— 各视图各算一次包围球既浪费，还可能算出色度不一致的结果。</para>
    /// </summary>
    public static void FitCamera(Camera3D camera, Point3D center, double radius, double aspect,
        double margin = DefaultMargin)
    {
        if (camera == null) return;

        if (!double.IsFinite(aspect) || aspect <= 0) aspect = 1;
        if (!double.IsFinite(margin) || margin < 1) margin = DefaultMargin;

        // 单个点或退化场景也要有一个最小尺度，否则会缩放到"贴脸"
        radius = Math.Max(double.IsFinite(radius) ? radius : 0.5, 0.5);

        var halfFov = Math.Clamp(camera.FieldOfView, 5, 150) * Math.PI / 360.0;
        var tangent = Math.Max(Math.Tan(halfFov), 1e-4);

        if (camera.IsOrthographic)
        {
            // 竖屏（aspect < 1）时宽度方向更紧，取景高度要按纵横比放大才装得下
            camera.SetOrthographicVisibleHeight(2 * radius * margin * Math.Max(1, 1 / aspect));

            // 相机放在场景外，避免"相机跑到物体内部"导致近裁剪面切掉图形
            camera.LookAt(center, Math.Max(radius * 3, 3));
            return;
        }

        // 透视：以包围球为准定距离。竖直半张角是 halfFov，水平约为 atan(tan·aspect)，
        // 取两者中较小者定距，才能保证两个方向都装得下
        var halfFovHorizontal = Math.Atan(tangent * aspect);
        var limiting = Math.Max(Math.Min(halfFov, halfFovHorizontal), 1e-4);

        camera.LookAt(center, Math.Max(radius / Math.Sin(limiting) * margin, 3));
    }

    /// <summary>
    /// 取景范围：优先用声明的坐标范围（与平面几何一致），否则用图形包围盒。
    ///
    /// <para>与平面几何保持同一套语义，用户对"range 决定画面范围"的预期才不会被打破。</para>
    /// </summary>
    public static bool TryGetFramingSphere(Scene3D scene, out Point3D center, out double radius)
    {
        center = default;
        radius = 0;

        double minX, minY, minZ, maxX, maxY, maxZ;

        if (TryGetCoordinateBox(scene.Coord, out var coordMin, out var coordMax))
        {
            (minX, minY, minZ) = (coordMin.X, coordMin.Y, coordMin.Z);
            (maxX, maxY, maxZ) = (coordMax.X, coordMax.Y, coordMax.Z);
        }
        else if (scene.TryGetBounds(out var min, out var max))
        {
            (minX, minY, minZ) = (min.X, min.Y, min.Z);
            (maxX, maxY, maxZ) = (max.X, max.Y, max.Z);
        }
        else
        {
            return false;
        }

        center = new Point3D((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2);

        // 用包围球半径而不是逐轴跨度：与观察方向无关，任何预设视角下都不会裁掉图形
        var dx = maxX - minX;
        var dy = maxY - minY;
        var dz = maxZ - minZ;

        radius = 0.5 * Math.Sqrt(dx * dx + dy * dy + dz * dz);

        return double.IsFinite(radius);
    }

    /// <summary>取声明的坐标范围；未启用坐标系或范围非法时返回 false。</summary>
    private static bool TryGetCoordinateBox(CoordinateSystem3D? coord, out Point3D min, out Point3D max)
    {
        min = default;
        max = default;

        if (coord == null || !coord.Enabled) return false;

        // 范围可能被用户写成反的，这里不纠正、只判定无效 —— 悄悄调换会让"我明明设了范围"
        // 和"画面突然变了"同时成立，反而更难查
        if (!(coord.XMin < coord.XMax) || !(coord.YMin < coord.YMax) || !(coord.ZMin < coord.ZMax))
            return false;

        if (!double.IsFinite(coord.XMin) || !double.IsFinite(coord.XMax) ||
            !double.IsFinite(coord.YMin) || !double.IsFinite(coord.YMax) ||
            !double.IsFinite(coord.ZMin) || !double.IsFinite(coord.ZMax))
            return false;

        min = new Point3D(coord.XMin, coord.YMin, coord.ZMin);
        max = new Point3D(coord.XMax, coord.YMax, coord.ZMax);
        return true;
    }
}
