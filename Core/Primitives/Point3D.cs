namespace MathPaperGenerator.Core;

/// <summary>
/// 平台无关的三维点。
///
/// <para><b>为什么不用 WPF 的 <c>System.Windows.Media.Media3D.Point3D</c></b>：
/// 它会把整个 3D 子系统锁死在 Windows 上，手机端无法复用。
/// 3D 子系统里 <c>Point3D</c> 出现在坐标、球心、柱底面中心、顶点表等**贯穿全模块**的位置，
/// 因此这层替换是整个分层的前提。</para>
///
/// <para><b>JSON 形态必须与 WPF 类型一致</b>：旧 `.mtg` 工程里存的是 WPF <c>Point3D</c>
/// 序列化出来的 <c>{"X":1.5,"Y":2.5,"Z":3.5}</c>。本类型的属性名、类型与声明顺序都与之对齐，
/// 因此旧文件照读、新文件照写。<b>改动属性名或顺序会静默破坏老工程</b>，
/// 已有测试（<c>PortableTypeJsonContractTests</c>）钉住这一点。</para>
/// </summary>
public struct Point3D : IEquatable<Point3D>
{
    // 刻意用可写属性（而非 readonly struct + init）：WPF 的 Point3D 就是可写的，
    // 保持同一形态才能让 3D 代码"机械替换"时不产生成百上千个
    // "无法对只读属性赋值"之类的编译错误。
    public double X { get; set; }

    public double Y { get; set; }

    public double Z { get; set; }

    public Point3D(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public static Point3D Origin => new(0, 0, 0);

    // ===== 与 Vector3D 的互转与运算 =====

    public Vector3D ToVector3D() => new(X, Y, Z);

    /// <summary>
    /// 显式转成向量（WPF 的 <c>Point3D</c> 同样提供这个显式转换，既有代码里有
    /// <c>(Vector3D)somePoint</c> 这样的写法）。
    /// </summary>
    public static explicit operator Vector3D(Point3D point) => new(point.X, point.Y, point.Z);

    public static Point3D operator +(Point3D point, Vector3D vector) =>
        new(point.X + vector.X, point.Y + vector.Y, point.Z + vector.Z);

    public static Point3D operator -(Point3D point, Vector3D vector) =>
        new(point.X - vector.X, point.Y - vector.Y, point.Z - vector.Z);

    /// <summary>两点之差是向量（方向由 <paramref name="right"/> 指向 <paramref name="left"/> 的反向，与 WPF 一致）。</summary>
    public static Vector3D operator -(Point3D left, Point3D right) =>
        new(left.X - right.X, left.Y - right.Y, left.Z - right.Z);

    /// <summary>两点距离。</summary>
    public double DistanceTo(Point3D other) => (this - other).Length;

    public static bool operator ==(Point3D left, Point3D right) => left.Equals(right);

    public static bool operator !=(Point3D left, Point3D right) => !left.Equals(right);

    public bool Equals(Point3D other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

    public override bool Equals(object? obj) => obj is Point3D other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y, Z);

    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({X:0.###}, {Y:0.###}, {Z:0.###})");
}
