namespace MathPaperGenerator.Core;

/// <summary>
/// 平台无关的二维尺寸（视口宽高）。
///
/// <para>替换 WPF 的 <c>System.Windows.Size</c>：投影与渲染上下文都以它描述视口，
/// 是 3D 数学搬进 Core 的前置件之一。</para>
///
/// <para><b>本类型不应出现在工程文件里</b>：视口尺寸是运行时概念。
/// 因此它不需要像 <see cref="Point3D"/> 那样维持与 WPF 一致的 JSON 形态 ——
/// 但如果将来有人把它放进某个被持久化的类型，就会凭空往工程文件里加字段，
/// 届时需要按 <see cref="Point3D"/> 的做法先测出形态再对齐。</para>
///
/// <para>（注：<c>System.Text.Json</c> 的 <c>[JsonIgnore]</c> 只能用于属性/字段，
/// 加在类型上会编译失败，所以这里只以文档约束。）</para>
/// </summary>
public struct Size : IEquatable<Size>
{
    public double Width { get; set; }

    public double Height { get; set; }

    public Size(double width, double height)
    {
        Width = width;
        Height = height;
    }

    public static Size Empty => new(0, 0);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public double AspectRatio => Height <= 0 ? 1 : Width / Height;

    public static bool operator ==(Size left, Size right) => left.Equals(right);

    public static bool operator !=(Size left, Size right) => !left.Equals(right);

    public bool Equals(Size other) => Width.Equals(other.Width) && Height.Equals(other.Height);

    public override bool Equals(object? obj) => obj is Size other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Width, Height);

    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Width:0.###}×{Height:0.###}");
}
