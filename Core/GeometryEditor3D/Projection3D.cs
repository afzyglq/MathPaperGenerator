using System;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>空间射线（世界坐标）。用于鼠标拾取与工作平面求交。</summary>
public readonly struct Ray3D
{
    public Point3D Origin { get; }

    /// <summary>单位方向向量。</summary>
    public Vector3D Direction { get; }

    public Ray3D(Point3D origin, Vector3D direction)
    {
        Origin = origin;

        var dir = direction;
        if (dir.LengthSquared > 1e-18)
            dir.Normalize();

        Direction = dir;
    }

    public Point3D At(double t) => Origin + Direction * t;
}

/// <summary>
/// 三维工作平面。鼠标点击会投射到"当前工作平面"上落点，
/// 这是把鼠标位置变成精确三维坐标的唯一入口。
/// </summary>
public enum WorkPlane
{
    /// <summary>XY 平面（法线为 Z）。画底面图形时用。</summary>
    XY,

    /// <summary>XZ 平面（法线为 Y）。</summary>
    XZ,

    /// <summary>YZ 平面（法线为 X）。</summary>
    YZ,
}

/// <summary>
/// 投影与拾取的**唯一实现**。
///
/// <para><b>为什么必须集中在一处</b>：鼠标落点（屏幕→世界）与绘制（世界→屏幕）
/// 必须是严格互逆的两套换算。若两者各写一份，一旦投影约定（近裁剪面、NDC 方向、
/// 屏幕 Y 轴朝向）有一点不一致，表现就是"点到哪里、图形画在别处"，
/// 而且因为两边都"看起来正常"，极难定位。因此这里的正向与反向换算共用同一对矩阵。</para>
///
/// <para>约定：<b>NDC 为 x 向右、y 向上、z ∈ [-1, 1]</b>（近裁剪面 -1、远裁剪面 +1），
/// 而 WPF 屏幕坐标 y 向下，因此在换算是要做一次翻转。</para>
/// </summary>
public static class Projection3D
{
    /// <summary>透视投影下相机背后的判定阈值（<c>w</c> 必须为正才可见）。</summary>
    private const double MinW = 1e-9;

    /// <summary>
    /// 世界坐标 → 屏幕坐标。
    /// </summary>
    /// <param name="screen">视口内的像素坐标（y 向下，与 WPF 一致）</param>
    /// <param name="depth">
    /// NDC 深度，范围 [-1, 1]，**越小越近**。用于深度排序与远近提示。
    /// </param>
    /// <returns>点位于相机背后（透视）时返回 false，此时输出值无意义。</returns>
    public static bool TryWorldToScreen(Camera3D camera, Size viewport, Point3D world,
        out Point screen, out double depth)
    {
        screen = default;
        depth = 0;

        if (viewport.Width <= 0 || viewport.Height <= 0) return false;

        var view = camera.GetViewMatrix();
        var proj = camera.GetProjectionMatrix(viewport.Width / viewport.Height);

        var clip = new Point4D(world.X, world.Y, world.Z, 1) * (view * proj);

        if (clip.W <= MinW) return false;

        var ndcX = clip.X / clip.W;
        var ndcY = clip.Y / clip.W;

        if (!double.IsFinite(ndcX) || !double.IsFinite(ndcY)) return false;

        depth = clip.Z / clip.W;
        screen = NdcToScreen(ndcX, ndcY, viewport);
        return true;
    }

    /// <summary>
    /// 投影一条线段，并**在近裁剪面上裁掉相机背后的部分**。
    ///
    /// <para>不裁剪会出问题：一端在相机背后时，透视除法会把该端点投到屏幕的"反方向"，
    /// 画出的线会突然横穿整个视口。视角移动时这种线会疯狂闪动，是最容易被误判成
    /// "渲染坏了"的现象之一。</para>
    /// </summary>
    /// <param name="depth">两端点 NDC 深度的平均值，用于排序</param>
    /// <returns>整段都在相机背后时返回 false（应跳过绘制）</returns>
    public static bool TryProjectSegment(Camera3D camera, Size viewport, Point3D a, Point3D b,
        out Point screenA, out Point screenB, out double depth)
    {
        screenA = default;
        screenB = default;
        depth = 0;

        if (viewport.Width <= 0 || viewport.Height <= 0) return false;

        var view = camera.GetViewMatrix();
        var proj = camera.GetProjectionMatrix(viewport.Width / viewport.Height);

        // 相机空间里视线方向为 -Z，因此"在近裁剪面之前"即 z <= -near
        var nearZ = -camera.NearPlane;

        var ca = new Point4D(a.X, a.Y, a.Z, 1) * view;
        var cb = new Point4D(b.X, b.Y, b.Z, 1) * view;

        var pa = new Point3D(ca.X, ca.Y, ca.Z);
        var pb = new Point3D(cb.X, cb.Y, cb.Z);

        var aIn = ca.Z <= nearZ;
        var bIn = cb.Z <= nearZ;

        if (!aIn && !bIn) return false;

        if (!aIn)
            pa = ClipToNear(pa, pb, nearZ);
        else if (!bIn)
            pb = ClipToNear(pb, pa, nearZ);

        if (!TryProjectCameraSpacePoint(pa, proj, viewport, out screenA, out var depthA)) return false;
        if (!TryProjectCameraSpacePoint(pb, proj, viewport, out screenB, out var depthB)) return false;

        depth = (depthA + depthB) / 2;
        return true;
    }

    /// <summary>
    /// 由屏幕点构造世界空间射线。与 <see cref="TryWorldToScreen"/> 严格互逆。
    /// </summary>
    public static Ray3D CreateRay(Camera3D camera, Size viewport, Point screen)
    {
        var view = camera.GetViewMatrix();
        var proj = camera.GetProjectionMatrix(viewport.Width <= 0 ? 1 : viewport.Width / viewport.Height);

        var combined = view * proj;

        if (!combined.HasInverse)
        {
            // 理论上不可达（近远裁剪面不同、FOV 有效时矩阵必然可逆），兜底避免抛异常
            return new Ray3D(camera.Position, camera.Forward);
        }

        combined.Invert();

        var ndcX = viewport.Width <= 0 ? 0 : screen.X / viewport.Width * 2 - 1;
        var ndcY = viewport.Height <= 0 ? 0 : 1 - screen.Y / viewport.Height * 2;

        var nearPoint = UnprojectNdc(combined, ndcX, ndcY, -1);
        var farPoint = UnprojectNdc(combined, ndcX, ndcY, 1);

        var direction = farPoint - nearPoint;
        return new Ray3D(nearPoint, direction);
    }

    /// <summary>射线与工作平面求交。平面由"类型 + 沿法线的偏移"确定（如 XY 平面 z = 0）。</summary>
    /// <returns>射线与平面平行、或交点落在射线反向延长线上时返回 false</returns>
    public static bool TryIntersectPlane(Ray3D ray, WorkPlane plane, double offset, out Point3D hit)
    {
        hit = default;

        var normal = GetPlaneNormal(plane);
        var origin = GetPlaneOrigin(plane, offset);

        var denominator = Vector3D.DotProduct(ray.Direction, normal);
        if (Math.Abs(denominator) < 1e-9) return false;   // 与平面平行

        var toOrigin = origin - ray.Origin;
        var t = Vector3D.DotProduct(toOrigin, normal) / denominator;

        if (t <= 0) return false;                          // 交点不在射线正方向
        if (!double.IsFinite(t)) return false;

        hit = ray.At(t);
        return true;
    }

    /// <summary>屏幕点 → 工作平面的落点（"描点"的入口）。</summary>
    public static bool TryPickWorkPlane(Camera3D camera, Size viewport, Point screen,
        WorkPlane plane, double offset, out Point3D hit)
    {
        return TryIntersectPlane(CreateRay(camera, viewport, screen), plane, offset, out hit);
    }

    /// <summary>工作平面的法线方向（单位向量）。</summary>
    public static Vector3D GetPlaneNormal(WorkPlane plane) => plane switch
    {
        WorkPlane.XY => new Vector3D(0, 0, 1),
        WorkPlane.XZ => new Vector3D(0, 1, 0),
        _ => new Vector3D(1, 0, 0),
    };

    /// <summary>
    /// 推荐一个与相机朝向"最正对"的工作平面。
    ///
    /// <para><b>正交视图里这一步是必需的</b>：前视图沿 +Y 看，若工作平面仍是 XOY，
    /// 鼠标射线就完全躺在该平面内、求交无解 —— 表现是"点不下去"，
    /// 而且纵向（Z 方向）位置根本没法选。三视图要能用，工作平面必须跟着视图走。</para>
    /// </summary>
    public static WorkPlane SuggestWorkPlane(Camera3D camera)
    {
        var forward = camera.Forward;

        var ax = Math.Abs(forward.X);
        var ay = Math.Abs(forward.Y);
        var az = Math.Abs(forward.Z);

        if (az >= ax && az >= ay) return WorkPlane.XY;   // 沿 Z 看 → 在 XOY 平面上作图
        if (ay >= ax) return WorkPlane.XZ;               // 沿 Y 看 → 在 XOZ 平面上作图

        return WorkPlane.YZ;                             // 沿 X 看 → 在 YOZ 平面上作图
    }

    /// <summary>
    /// 该工作平面在当前相机下是否可用于求交。
    ///
    /// <para>判据是"视线方向与平面法线的夹角"：两者垂直时射线躺在平面内，求交必然无解。</para>
    /// </summary>
    public static bool IsWorkPlaneUsable(Camera3D camera, WorkPlane plane)
    {
        var normal = GetPlaneNormal(plane);

        if (normal.LengthSquared < 1e-18) return false;

        normal.Normalize();

        // 约 85.4°：再接近垂直就认为射线几乎躺在平面内，交点位置会极其不稳定
        return Math.Abs(Vector3D.DotProduct(camera.Forward, normal)) > 0.08;
    }

    /// <summary>平面上的一个基准点（沿法线偏移 <paramref name="offset"/>）。</summary>
    public static Point3D GetPlaneOrigin(WorkPlane plane, double offset) => plane switch
    {
        WorkPlane.XY => new Point3D(0, 0, offset),
        WorkPlane.XZ => new Point3D(0, offset, 0),
        _ => new Point3D(offset, 0, 0),
    };

    /// <summary>
    /// 平面内的两个坐标轴（u、v），用于绘制网格、刻度与把落点吸附到网格交点。
    /// 返回顺序刻意与"屏幕上方为第二个轴"的直觉一致，便于标签排版。
    /// </summary>
    public static void GetPlaneAxes(WorkPlane plane, out Vector3D u, out Vector3D v)
    {
        switch (plane)
        {
            case WorkPlane.XZ:
                u = new Vector3D(1, 0, 0);
                v = new Vector3D(0, 0, 1);
                break;

            case WorkPlane.YZ:
                u = new Vector3D(0, 1, 0);
                v = new Vector3D(0, 0, 1);
                break;

            default:
                u = new Vector3D(1, 0, 0);
                v = new Vector3D(0, 1, 0);
                break;
        }
    }

    /// <summary>把一个世界坐标点压到指定工作平面上（丢弃面外分量）。</summary>
    public static Point3D ProjectOntoPlane(Point3D point, WorkPlane plane, double offset) => plane switch
    {
        WorkPlane.XY => new Point3D(point.X, point.Y, offset),
        WorkPlane.XZ => new Point3D(point.X, offset, point.Z),
        _ => new Point3D(offset, point.Y, point.Z),
    };

    /// <summary>把平面内的两个坐标分量（u, v）还原成世界点。</summary>
    public static Point3D FromPlaneCoordinates(WorkPlane plane, double offset, double u, double v) => plane switch
    {
        WorkPlane.XY => new Point3D(u, v, offset),
        WorkPlane.XZ => new Point3D(u, offset, v),
        _ => new Point3D(offset, u, v),
    };

    private static bool TryProjectCameraSpacePoint(Point3D cameraSpace, Matrix3D proj,
        Size viewport, out Point screen, out double depth)
    {
        screen = default;
        depth = 0;

        var clip = new Point4D(cameraSpace.X, cameraSpace.Y, cameraSpace.Z, 1) * proj;
        if (clip.W <= MinW) return false;

        var ndcX = clip.X / clip.W;
        var ndcY = clip.Y / clip.W;

        if (!double.IsFinite(ndcX) || !double.IsFinite(ndcY)) return false;

        depth = clip.Z / clip.W;
        screen = NdcToScreen(ndcX, ndcY, viewport);
        return true;
    }

    private static Point3D ClipToNear(Point3D behind, Point3D inFront, double nearZ)
    {
        var dz = inFront.Z - behind.Z;
        if (Math.Abs(dz) < 1e-12) return new Point3D(inFront.X, inFront.Y, nearZ);

        var t = (nearZ - behind.Z) / dz;
        return new Point3D(
            behind.X + (inFront.X - behind.X) * t,
            behind.Y + (inFront.Y - behind.Y) * t,
            nearZ);
    }

    private static Point3D UnprojectNdc(Matrix3D inverse, double ndcX, double ndcY, double ndcZ)
    {
        var v = new Point4D(ndcX, ndcY, ndcZ, 1) * inverse;

        if (Math.Abs(v.W) < 1e-12)
            return new Point3D(v.X, v.Y, v.Z);

        return new Point3D(v.X / v.W, v.Y / v.W, v.Z / v.W);
    }

    /// <summary>NDC → 屏幕像素。注意 Y 轴要翻转（NDC 向上、屏幕向下）。</summary>
    private static Point NdcToScreen(double ndcX, double ndcY, Size viewport)
        => new(
            (ndcX * 0.5 + 0.5) * viewport.Width,
            (1 - (ndcY * 0.5 + 0.5)) * viewport.Height);
}
