using System.Text.Json.Serialization;

namespace MathPaperGenerator.Core;

/// <summary>
/// 平台无关的二维点。
///
/// <para><b>为什么现在就加它</b>：3D 对象基类里有一个 <c>LabelOffset</c> 属性
/// （标签相对锚点的偏移）用的正是 WPF 的二维 <c>System.Windows.Point</c>，
/// 而它<b>会被写进工程文件</b>。所以只要开始替换 3D 数学类型，它就跟着需要。
/// 2D 几何子系统后续也会大量用到同一类型，届时无需再动。</para>
///
/// <para>JSON 形态与 WPF 版本一致：<c>{"X":7,"Y":-7}</c>（属性名与声明顺序对齐）。</para>
/// </summary>
public struct Point : IEquatable<Point>
{
    /// <summary>与 WPF 版本一致用可写属性，理由见 <see cref="Point3D"/>。</summary>
    public double X { get; set; }

    public double Y { get; set; }

    public Point(double x, double y)
    {
        X = x;
        Y = y;
    }

    public static Point Origin => new(0, 0);

    public static Point operator +(Point point, Vector vector) =>
        new(point.X + vector.X, point.Y + vector.Y);

    public static Point operator -(Point point, Vector vector) =>
        new(point.X - vector.X, point.Y - vector.Y);

    /// <summary>两点之差。</summary>
    public static Vector operator -(Point left, Point right) =>
        new(left.X - right.X, left.Y - right.Y);

    public double DistanceTo(Point other) => (this - other).Length;

    public static bool operator ==(Point left, Point right) => left.Equals(right);

    public static bool operator !=(Point left, Point right) => !left.Equals(right);

    public bool Equals(Point other) => X.Equals(other.X) && Y.Equals(other.Y);

    public override bool Equals(object? obj) => obj is Point other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y);

    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({X:0.###}, {Y:0.###})");
}

/// <summary>
/// 平台无关的二维向量。与 <see cref="Point"/> 成对出现，供偏移与方向运算使用。
/// </summary>
public struct Vector : IEquatable<Vector>
{
    /// <summary>与 WPF 版本一致用可写属性，理由见 <see cref="Point3D"/>。</summary>
    public double X { get; set; }

    public double Y { get; set; }

    public Vector(double x, double y)
    {
        X = x;
        Y = y;
    }

    /// <summary>派生值，<c>[JsonIgnore]</c> 理由见 <see cref="Vector3D.LengthSquared"/>。</summary>
    [JsonIgnore]
    public double LengthSquared => X * X + Y * Y;

    /// <inheritdoc cref="LengthSquared"/>
    [JsonIgnore]
    public double Length => Math.Sqrt(LengthSquared);

    /// <summary>零向量归一化返回零向量（理由见 <see cref="Vector3D.Normalize"/>）。</summary>
    public Vector Normalize()
    {
        var length = Length;

        if (length <= double.Epsilon)
        {
            this = default;
            return this;
        }

        X /= length;
        Y /= length;
        return this;
    }

    public double DotProduct(Vector other) => X * other.X + Y * other.Y;

    public static Vector operator +(Vector left, Vector right) => new(left.X + right.X, left.Y + right.Y);

    public static Vector operator -(Vector left, Vector right) => new(left.X - right.X, left.Y - right.Y);

    public static Vector operator -(Vector value) => new(-value.X, -value.Y);

    public static Vector operator *(Vector vector, double scalar) => new(vector.X * scalar, vector.Y * scalar);

    public static Vector operator *(double scalar, Vector vector) => vector * scalar;

    public static Vector operator /(Vector vector, double scalar) => new(vector.X / scalar, vector.Y / scalar);

    public static bool operator ==(Vector left, Vector right) => left.Equals(right);

    public static bool operator !=(Vector left, Vector right) => !left.Equals(right);

    public bool Equals(Vector other) => X.Equals(other.X) && Y.Equals(other.Y);

    public override bool Equals(object? obj) => obj is Vector other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y);

    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[{X:0.###}, {Y:0.###}]");
}
