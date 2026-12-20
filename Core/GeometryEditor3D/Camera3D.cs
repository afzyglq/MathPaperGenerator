using System;
using System.Text.Json.Serialization;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>预设视角。</summary>
public enum ViewPreset
{
    /// <summary>斜俯视（默认）。</summary>
    Perspective,

    /// <summary>俯视图（沿 -Z 看）。</summary>
    Top,

    /// <summary>前视图（从 -Y 看向 +Y，X 向右、Z 向上）。</summary>
    Front,

    /// <summary>右视图（从 +X 看向 -X）。</summary>
    Side,
}

/// <summary>
/// UE 风格的 3D 相机。
///
/// <para><b>坐标系约定：右手系、Z 轴向上</b>。这与数学作图习惯一致（<c>z=f(x,y)</c> 里的 z 是高度），
/// 也与现有 2D 几何"y 轴向上"的方向感一致。注意这**不是** UE 自身的 Y-up 约定——
/// 我们采用的是数学/绘图工具（如 matplotlib）的通行约定。</para>
///
/// <para><b>为什么用"位置 + 偏航/俯仰"而不是"位置 + 朝向向量"</b>：
/// 自由飞行相机（右键拖动原地转向）需要的是欧拉角；若直接存朝向向量，
/// 每次转向都要做旋转并重新正交化，容易累积误差。因此这里以
/// <see cref="Yaw"/> / <see cref="Pitch"/> 为真值，<see cref="Forward"/> / <see cref="Right"/> /
/// <see cref="Up"/> 都是**按需计算**出来的，不存在两者不一致的可能。</para>
///
/// <para><b>角度约定</b>：<see cref="Pitch"/> 为正表示"相机在目标上方俯视"
/// （此时 <see cref="Forward"/> 的 z 分量为负）。<see cref="Pitch"/> 被限制在 ±89.9°，
/// 因为与 <see cref="WorldUp"/> 共线会使 <see cref="Right"/> 退化为零向量。</para>
/// </summary>
public sealed class Camera3D
{
    /// <summary>世界坐标的上方向（Z 轴向上）。</summary>
    public static readonly Vector3D WorldUp = new(0, 0, 1);

    /// <summary>俯仰角上限，避免与 <see cref="WorldUp"/> 共线导致右向量退化。</summary>
    public const double PitchLimit = 89.9;

    private const double MinFocusDistance = 0.1;
    private const double MinOrthographicHeight = 0.1;
    private const double ZoomStepRatio = 0.12;

    /// <summary>相机位置（世界坐标）。</summary>
    public Point3D Position { get; set; } = new(22, -22, 16);

    /// <summary>
    /// 偏航角（度），绕世界 Z 轴。表示相机朝向在 XY 平面内的方向。
    ///
    /// <para>默认值与默认 <see cref="Position"/> 必须**自洽**：相机在 <c>(22,-22,16)</c>，
    /// 看向原点要求朝向为 <c>(-0.61, 0.61, -0.5)</c>，对应 135°。
    /// 若写成 -45°（曾经如此），朝向恰好反向，相机是**背对原点**的 ——
    /// 于是新建的场景与所有 <c>#geo3d</c> 脚本块都会渲染成一张空白图，
    /// 而用户完全看不出是相机朝错了方向。</para>
    /// </summary>
    public double Yaw { get; set; } = 135;

    /// <summary>俯仰角（度）。<b>正数表示相机在目标上方俯视。</b></summary>
    public double Pitch { get; set; } = 30;

    /// <summary>透视模式的垂直视场角（度）。</summary>
    public double FieldOfView { get; set; } = 45;

    /// <summary>是否使用正交投影。正交视图没有透视畸变，用于按坐标严谨作图。</summary>
    public bool IsOrthographic { get; set; }

    /// <summary>正交模式下视口在世界空间中的高度（宽度 = 高度 × 纵横比）。</summary>
    public double OrthographicHeight { get; set; } = 26;

    /// <summary>近裁剪面距离。</summary>
    public double NearPlane { get; set; } = 0.05;

    /// <summary>远裁剪面距离。</summary>
    public double FarPlane { get; set; } = 5000;

    /// <summary>
    /// 聚焦点相对相机的距离。环绕与预设视角都以"聚焦点"为支点。
    ///
    /// <para>默认值取默认位置到原点的距离（≈35），使初始聚焦点正好是原点，
    /// 与 <see cref="Yaw"/> 一同保证"开箱即看到场景中心"。</para>
    /// </summary>
    public double FocusDistance { get; set; } = 35;

    /// <summary>WASD 位移速度（世界单位 / 次）。</summary>
    public double MoveSpeed { get; set; } = 2;

    /// <summary>相机朝向（单位向量）。由 <see cref="Yaw"/> / <see cref="Pitch"/> 计算。</summary>
    /// <remarks>
    /// 只读派生属性，不参与 JSON 序列化：它们由 <see cref="Yaw"/> / <see cref="Pitch"/> 推算，
    /// 写进文件只会让工程体积无谓变大、且反序列化时无对应字段。
    /// </remarks>
    [JsonIgnore]
    public Vector3D Forward
    {
        get
        {
            var yaw = Yaw * Math.PI / 180.0;
            var pitch = Pitch * Math.PI / 180.0;
            var horizontal = Math.Cos(pitch);

            var forward = new Vector3D(
                horizontal * Math.Cos(yaw),
                horizontal * Math.Sin(yaw),
                -Math.Sin(pitch));

            forward.Normalize();
            return forward;
        }
    }

    /// <summary>相机右方向（单位向量）。</summary>
    [JsonIgnore]
    public Vector3D Right
    {
        get
        {
            var right = Vector3D.CrossProduct(Forward, WorldUp);
            if (right.LengthSquared < 1e-12)
                return new Vector3D(1, 0, 0);   // 理论上不可达（Pitch 有上限），兜底避免 NaN

            right.Normalize();
            return right;
        }
    }

    /// <summary>相机上方向（单位向量）。</summary>
    [JsonIgnore]
    public Vector3D Up => Vector3D.CrossProduct(Right, Forward);

    /// <summary>环绕与预设视角的支点（世界坐标）。</summary>
    [JsonIgnore]
    public Point3D FocusPoint => Position + Forward * FocusDistance;

    /// <summary>是否为正交投影下的俯视图（此时画网格要改用 XY 平面）。</summary>
    [JsonIgnore]
    public bool IsTopDown => Math.Abs(Pitch) > PitchLimit - 0.5;

    /// <summary>原地转向（右键拖动）。位置不变，只改朝向。</summary>
    /// <param name="deltaYaw">偏航增量（度）</param>
    /// <param name="deltaPitch">俯仰增量（度）</param>
    public void Fly(double deltaYaw, double deltaPitch)
    {
        Yaw = NormalizeAngle(Yaw + deltaYaw);
        Pitch = Math.Clamp(Pitch + deltaPitch, -PitchLimit, PitchLimit);
    }

    /// <summary>沿相机自身的基向量位移（WASD / QE）。</summary>
    /// <param name="forward">前后增量（正数向前）</param>
    /// <param name="right">左右增量（正数向右）</param>
    /// <param name="up">升降增量（沿世界 Z 轴，正数向上——与 UE 的 QE 一致）</param>
    public void MoveLocal(double forward, double right, double up)
    {
        var delta = Forward * forward + Right * right + WorldUp * up;
        Position += delta * MoveSpeed;
    }

    /// <summary>绕 <see cref="FocusPoint"/> 环绕（Alt+左键拖动）。支点保持不动。</summary>
    public void Orbit(double deltaYaw, double deltaPitch)
    {
        var focus = FocusPoint;

        Yaw = NormalizeAngle(Yaw + deltaYaw);
        Pitch = Math.Clamp(Pitch + deltaPitch, -PitchLimit, PitchLimit);

        Position = focus - Forward * FocusDistance;
    }

    /// <summary>
    /// 平移视角（中键拖动）。按"当前距离下屏幕 1 像素对应多少世界单位"换算，
    /// 因此手感与缩放级别无关。
    /// </summary>
    /// <param name="dxPixels">水平拖动像素</param>
    /// <param name="dyPixels">垂直拖动像素（屏幕坐标向下为正）</param>
    /// <param name="viewportHeight">视口高度（像素）</param>
    public void PanPixels(double dxPixels, double dyPixels, double viewportHeight)
    {
        if (viewportHeight <= 0) return;

        var scale = WorldUnitsPerPixel(viewportHeight);
        var delta = Right * (dxPixels * scale) + Up * (dyPixels * scale);
        Position -= delta;
    }

    /// <summary>缩放：透视模式为推拉相机（保持聚焦点不动），正交模式为改变正交高度。</summary>
    /// <param name="steps">滚轮步数，正数表示放大</param>
    /// <remarks>
    /// 缩放系数用 <b>指数步长</b> <c>(1 - ratio)^steps</c> 而不是线性步长 <c>1 - ratio*steps</c>：
    /// 后者"放大一次再缩小一次"回不到原值（20 → 17.6 → 19.712），
    /// 反复滚轮会让缩放级别缓慢漂移，用户会觉得"怎么滚都回不到刚才的样子"。
    /// 指数步长则严格互逆。
    /// </remarks>
    public void Zoom(double steps)
    {
        var factor = Math.Pow(1 - ZoomStepRatio, steps);

        if (IsOrthographic)
        {
            OrthographicHeight = Math.Clamp(
                OrthographicHeight * factor, MinOrthographicHeight, FarPlane);
            return;
        }

        var targetDistance = Math.Max(MinFocusDistance, FocusDistance * factor);
        var dolly = FocusDistance - targetDistance;

        // 位置与聚焦距离同步变化，使聚焦点保持不动：
        // 否则每次滚轮都会把"环绕支点"一起推走，Alt+左键的手感会越来越偏。
        Position += Forward * dolly;
        FocusDistance = targetDistance;
    }

    /// <summary>屏幕 1 像素对应多少世界单位（用于 gizmo 尺寸与平移手感）。</summary>
    public double WorldUnitsPerPixel(double viewportHeight)
    {
        if (viewportHeight <= 0) return 1;

        if (IsOrthographic)
            return OrthographicHeight / viewportHeight;

        // 透视：以聚焦点所在的深度为基准（这也是用户视觉上的"工作距离"）
        var halfHeight = FocusDistance * Math.Tan(FieldOfView * Math.PI / 360.0);
        return 2 * halfHeight / viewportHeight;
    }

    /// <summary>
    /// 切换投影模式，并保持画面上的**视觉大小**不变。
    ///
    /// <para><b>必须走这里，不要直接给 <see cref="IsOrthographic"/> 赋值。</b>
    /// 两种模式的取景参数是两套：透视看 <see cref="FocusDistance"/>、
    /// 正交看 <see cref="OrthographicHeight"/>。只改模式不改参数，画面就会突然放大或缩小 ——
    /// 用户看到的是"切到顶视图后图形显示不全"，而根因仅仅在于取景尺度没有跟着换。</para>
    ///
    /// <para>换算是"聚焦点所在深度的可见高度"：透视下为
    /// <c>2·d·tan(fov/2)</c>，正交下就是 <see cref="OrthographicHeight"/> 本身。
    /// 两者相等即可让切换前后看起来一样大。</para>
    /// </summary>
    public void SetOrthographic(bool orthographic)
    {
        if (IsOrthographic == orthographic) return;

        var halfAngle = FieldOfView * Math.PI / 360.0;
        var tangent = Math.Max(Math.Tan(halfAngle), 1e-6);

        // 先按**旧**模式算出聚焦点处的可见高度
        var visibleHeight = IsOrthographic
            ? OrthographicHeight
            : 2 * Math.Max(FocusDistance, MinFocusDistance) * tangent;

        IsOrthographic = orthographic;

        if (orthographic)
        {
            OrthographicHeight = Math.Clamp(visibleHeight, MinOrthographicHeight, FarPlane);
        }
        else
        {
            FocusDistance = Math.Clamp(visibleHeight / (2 * tangent), MinFocusDistance, FarPlane);
        }
    }

    /// <summary>按"聚焦点处的可见高度"设定正交取景高度（供适配视图用）。</summary>
    public void SetOrthographicVisibleHeight(double height)
    {
        if (!double.IsFinite(height) || height <= 0) return;

        OrthographicHeight = Math.Clamp(height, MinOrthographicHeight, FarPlane);
    }

    /// <summary>切换到预设视角。相机位置按"以聚焦点为支点、保持距离"重新摆放，不会跳变到别处。</summary>
    public void ApplyPreset(ViewPreset preset)
    {
        // 必须先取支点：下面会改朝向，而 FocusPoint 是由 Forward 推算出来的。
        // 若放到后面算，得到的就是"新朝向 + 旧位置"的点，视角会整体漂移。
        var focus = FocusPoint;

        double yaw;
        double pitch;
        bool orthographic;

        switch (preset)
        {
            case ViewPreset.Top:
                // 俯视要沿 -Z 看。注意偏航取 +90 而不是 -90：
                // 后者会让屏幕的"上"对应 -Y，俯视图相对数学习惯（X 向右、Y 向上）旋转 180°。
                // 俯仰不能取整 90°（与 WorldUp 共线会使 Right 退化为零向量），故用上限值。
                yaw = 90;
                pitch = PitchLimit;
                orthographic = true;
                break;

            case ViewPreset.Front:
                // 从 -Y 看向 +Y：X 向右、Z 向上（与数学绘图的"正面"一致）
                yaw = 90;
                pitch = 0;
                orthographic = true;
                break;

            case ViewPreset.Side:
                // 从 +X 看向 -X
                yaw = 180;
                pitch = 0;
                orthographic = true;
                break;

            default:
                yaw = -45;
                pitch = 30;
                orthographic = false;
                break;
        }

        // 先换投影模式（会按聚焦点处的可见高度换算取景尺度），再据此摆放相机位置。
        // 顺序不能反：正交↔透视会改变 FocusDistance，位置必须用换算后的值来算。
        SetOrthographic(orthographic);

        Yaw = yaw;
        Pitch = pitch;

        Position = focus - Forward * FocusDistance;
    }

    /// <summary>把视角对准指定点（用于"缩放到合适大小"与脚本导入后的自动取景）。</summary>
    public void LookAt(Point3D target, double? distance = null)
    {
        if (distance.HasValue && distance.Value > MinFocusDistance)
            FocusDistance = distance.Value;

        Position = target - Forward * FocusDistance;
    }

    /// <summary>
    /// 把相机摆到指定位置并看向指定目标。朝向由方向反解出偏航/俯仰，
    /// 因此不会出现"位置与朝向不一致"的状态。
    /// </summary>
    /// <remarks>
    /// 用于脚本导入后的自动取景，以及测试中构造"从某个方向观察"的相机。
    /// 目标与位置重合时保持原朝向不变（无方向可解）。
    /// </remarks>
    public void LookFrom(Point3D position, Point3D target)
    {
        var direction = target - position;
        var distance = direction.Length;

        if (distance < 1e-9) return;

        direction.Normalize();

        // Forward.z = -sin(pitch) ⇒ sin(pitch) = -direction.Z
        Pitch = Math.Clamp(Math.Asin(-direction.Z) * 180.0 / Math.PI, -PitchLimit, PitchLimit);
        Yaw = NormalizeAngle(Math.Atan2(direction.Y, direction.X) * 180.0 / Math.PI);

        FocusDistance = Math.Max(MinFocusDistance, distance);
        Position = position;
    }

    /// <summary>
    /// 视角矩阵：世界坐标 → 相机坐标（右手系、相机看向 -Z）。
    ///
    /// <para>WPF 的 <see cref="Matrix3D"/> 采用**行向量**约定（<c>v * M</c>），
    /// 因此这里按该约定逐项填写，而不是照搬列向量写法的公式。</para>
    /// </summary>
    public Matrix3D GetViewMatrix()
    {
        var r = Right;
        var u = Up;
        var f = Forward;
        var eye = Position;

        return new Matrix3D(
            r.X, u.X, -f.X, 0,
            r.Y, u.Y, -f.Y, 0,
            r.Z, u.Z, -f.Z, 0,
            -Dot(r, eye), -Dot(u, eye), Dot(f, eye), 1);
    }

    /// <summary>
    /// 投影矩阵：相机坐标 → 裁剪空间（行向量约定）。
    ///
    /// <para>近裁剪面映射到 NDC z = -1、远裁剪面映射到 +1（OpenGL 风格）。
    /// 透视投影下 <c>w = -z_camera</c>，因此"相机前方"的点 <c>w &gt; 0</c>，
    /// 除以 w 即得到 NDC —— 这也是 <c>TryWorldToScreen</c> 能判断可见性的依据。</para>
    /// </summary>
    /// <param name="aspect">视口宽高比（宽 / 高）</param>
    public Matrix3D GetProjectionMatrix(double aspect)
    {
        if (aspect <= 0) aspect = 1;

        var near = NearPlane;
        var far = FarPlane;

        if (IsOrthographic)
        {
            var halfHeight = Math.Max(OrthographicHeight, MinOrthographicHeight) / 2;
            var halfWidth = halfHeight * aspect;

            return new Matrix3D(
                1 / halfWidth, 0, 0, 0,
                0, 1 / halfHeight, 0, 0,
                0, 0, -2 / (far - near), 0,
                0, 0, -(far + near) / (far - near), 1);
        }

        var f = 1.0 / Math.Tan(FieldOfView * Math.PI / 360.0);

        return new Matrix3D(
            f / aspect, 0, 0, 0,
            0, f, 0, 0,
            0, 0, (far + near) / (near - far), -1,
            0, 0, 2 * far * near / (near - far), 0);
    }

    /// <summary>复制一份相机（多视图各自需要独立相机，但初始状态相同）。</summary>
    public Camera3D Clone() => new()
    {
        Position = Position,
        Yaw = Yaw,
        Pitch = Pitch,
        FieldOfView = FieldOfView,
        IsOrthographic = IsOrthographic,
        OrthographicHeight = OrthographicHeight,
        NearPlane = NearPlane,
        FarPlane = FarPlane,
        FocusDistance = FocusDistance,
        MoveSpeed = MoveSpeed,
    };

    /// <summary>把角度规范到 (-180, 180]，避免长时间拖动后数值无限增长。</summary>
    private static double NormalizeAngle(double angle)
    {
        while (angle > 180) angle -= 360;
        while (angle <= -180) angle += 360;
        return angle;
    }

    private static double Dot(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>向量与"点"位置的点积（视图矩阵的平移项需要它）。</summary>
    private static double Dot(Vector3D a, Point3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}
