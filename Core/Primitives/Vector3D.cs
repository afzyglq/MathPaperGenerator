using System.Text.Json.Serialization;

namespace MathPaperGenerator.Core;

/// <summary>
/// 平台无关的三维向量。
///
/// <para>与 <see cref="Point3D"/> 同理：替换 WPF 的 <c>System.Windows.Media.Media3D.Vector3D</c>，
/// 使 3D 子系统能被手机端复用。JSON 形态（<c>{"X":..,"Y":..,"Z":..}</c>）与 WPF 版本一致，
/// 旧工程照读。</para>
///
/// <para>API 面按现有代码的实际用量确定：<c>Length</c>、<c>LengthSquared</c>、<c>DotProduct</c>、
/// <c>Normalize</c>、<c>CrossProduct</c> 与四则运算。</para>
/// </summary>
public struct Vector3D : IEquatable<Vector3D>
{
    /// <summary>与 WPF 版本一致用可写属性，理由见 <see cref="Point3D"/>。</summary>
    public double X { get; set; }

    public double Y { get; set; }

    public double Z { get; set; }

    public Vector3D(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    /// <summary>
    /// 向量长度的平方。<b>比较长度时优先用它</b>，可省一次开方。
    ///
    /// <para><c>[JsonIgnore]</c> 是**必需**的，不是优化：STJ 默认序列化所有可读属性，
    /// 少了它这个派生值就会被写进工程文件 ——
    /// <c>{"X":0,"Y":1,"Z":-2,"LengthSquared":5,"Length":2.236…}</c>，
    /// 既让每个坐标白白变大，又与 WPF 版本的 JSON 形态不再一致，老工程将读不出来。
    /// 由 <c>PortableTypeJsonContractTests</c> 钉住，不要删除。</para>
    /// </summary>
    [JsonIgnore]
    public double LengthSquared => X * X + Y * Y + Z * Z;

    /// <inheritdoc cref="LengthSquared"/>
    [JsonIgnore]
    public double Length => Math.Sqrt(LengthSquared);

    /// <summary>
    /// 就地归一化（返回新值，本类型不可变）。
    ///
    /// <para>零向量归一化返回零向量而不是 NaN：调用方常对"退化但合法"的输入直接归一化
    /// （如两点重合时求方向），若返回 NaN，NaN 会顺着投影与深度排序扩散，
    /// 最终表现为**整块图形消失**且没有任何错误提示。</para>
    /// </summary>
    public Vector3D Normalize()
    {
        var length = Length;

        if (length <= double.Epsilon)
        {
            this = default;
            return this;
        }

        X /= length;
        Y /= length;
        Z /= length;
        return this;
    }

    /// <summary>与 <paramref name="other"/> 的点积。</summary>
    public static double DotProduct(Vector3D left, Vector3D right) =>
        left.X * right.X + left.Y * right.Y + left.Z * right.Z;

    /// <summary>与 <paramref name="other"/> 的叉积（右手系，与 WPF 一致）。</summary>
    public static Vector3D CrossProduct(Vector3D left, Vector3D right) => new(
        left.Y * right.Z - left.Z * right.Y,
        left.Z * right.X - left.X * right.Z,
        left.X * right.Y - left.Y * right.X);

    /// <summary>两向量夹角（弧度）。</summary>
    public static double AngleBetween(Vector3D left, Vector3D right)
    {
        var denominator = left.Length * right.Length;
        if (denominator <= double.Epsilon) return 0;

        // 夹紧到 [-1,1]：浮点误差会让比值略微越界，Math.Acos 于是返回 NaN
        var cosine = Math.Clamp(DotProduct(left, right) / denominator, -1.0, 1.0);
        return Math.Acos(cosine);
    }

    /// <summary>显式转成点（与 WPF 的显式转换对应）。</summary>
    public static explicit operator Point3D(Vector3D vector) => new(vector.X, vector.Y, vector.Z);

    // ===== 运算符 =====

    public static Vector3D operator +(Vector3D left, Vector3D right) =>
        new(left.X + right.X, left.Y + right.Y, left.Z + right.Z);

    public static Vector3D operator -(Vector3D left, Vector3D right) =>
        new(left.X - right.X, left.Y - right.Y, left.Z - right.Z);

    public static Vector3D operator -(Vector3D value) => new(-value.X, -value.Y, -value.Z);

    public static Vector3D operator *(Vector3D vector, double scalar) =>
        new(vector.X * scalar, vector.Y * scalar, vector.Z * scalar);

    public static Vector3D operator *(double scalar, Vector3D vector) => vector * scalar;

    public static Vector3D operator /(Vector3D vector, double scalar) =>
        new(vector.X / scalar, vector.Y / scalar, vector.Z / scalar);

    public static bool operator ==(Vector3D left, Vector3D right) => left.Equals(right);

    public static bool operator !=(Vector3D left, Vector3D right) => !left.Equals(right);

    public bool Equals(Vector3D other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

    public override bool Equals(object? obj) => obj is Vector3D other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y, Z);

    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({X:0.###}, {Y:0.###}, {Z:0.###})");
}
