using System.Text.Json.Serialization;

namespace MathPaperGenerator.Core;

/// <summary>
/// 平台无关的颜色（8 位 sRGB + Alpha）。
///
/// <para><b>JSON 兼容性——这是本类型最需要小心的地方</b>：
/// 旧 `.mtg` 工程里 3D 对象的外观色是 WPF <c>Color</c> 序列化出来的，形态为</para>
///
/// <code>{"ColorContext":null,"A":255,"R":255,"G":0,"B":0,"ScA":1,"ScR":1,"ScG":0,"ScB":0}</code>
///
/// <para>本类型只声明 <c>A/R/G/B</c> 四个属性，因此：</para>
/// <list type="bullet">
///   <item>读旧文件：STJ 默认**忽略**未知字段，多出来的 <c>ColorContext</c> 与 <c>Sc*</c> 被跳过 ✓</item>
///   <item>写新文件：只写 <c>{"A":..,"R":..,"G":..,"B":..}</c>，更干净 ✓</item>
/// </list>
///
/// <para>刻意**不**复制 <c>ScA/ScR/ScG/ScB</c>：那是 scRGB 表示，本项目从不构造 scRGB 颜色，
/// 复制它们只会让每个颜色在工程文件里多占一倍字节，并引入"两套表示不一致"的隐患。</para>
/// </summary>
public readonly struct Color : IEquatable<Color>
{
    public byte A { get; init; }

    public byte R { get; init; }

    public byte G { get; init; }

    public byte B { get; init; }

    public Color(byte a, byte r, byte g, byte b)
    {
        A = a;
        R = r;
        G = g;
        B = b;
    }

    /// <summary>常用构造：不透明色。</summary>
    public static Color FromRgb(byte r, byte g, byte b) => new(255, r, g, b);

    public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);

    /// <summary>
    /// 按比例与目标色混合（0 = 全为本色，1 = 全为 <paramref name="target"/>）。
    ///
    /// <para>放在 Core 而不是各端绘制后端里：它是纯数值运算，
    /// 若两端各写一份，同一张图在桌面上与手机上会出现肉眼可见的色差 ✗</para>
    /// </summary>
    public static Color Blend(Color source, Color target, double amount)
    {
        // 夹紧到 [0,1]：调用方可能传入略越界的比例（浮点累积），
        // 不夹紧会让 (byte) 强转回绕 —— 白色变成近黑色，画面出现突兀的黑块
        amount = Math.Clamp(amount, 0, 1);

        static byte Mix(byte from, byte to, double t) => (byte)Math.Round(from + (to - from) * t);

        return new Color(
            Mix(source.A, target.A, amount),
            Mix(source.R, target.R, amount),
            Mix(source.G, target.G, amount),
            Mix(source.B, target.B, amount));
    }

    /// <summary>
    /// 感知亮度（0~1），用于深度提示与线宽决策。
    ///
    /// <para><c>[JsonIgnore]</c> 必需：否则 STJ 会把它写进工程文件
    /// （<c>{"A":255,"R":255,"G":0,"B":0,"Luminance":0.2126}</c>），
    /// 形态与 WPF 的 <c>Color</c> 不再一致。理由详见 <see cref="Vector3D.LengthSquared"/>。</para>
    /// </summary>
    [JsonIgnore]
    public double Luminance => (0.2126 * R + 0.7152 * G + 0.0722 * B) / 255.0;

    public static Color Transparent => new(0, 0, 0, 0);

    public static Color White => new(255, 255, 255, 255);

    public static Color Black => new(255, 0, 0, 0);

    public static Color Gray => new(255, 128, 128, 128);

    public static Color Red => new(255, 255, 0, 0);

    public static Color Green => new(255, 0, 128, 0);

    public static Color Blue => new(255, 0, 0, 255);

    public static Color Gold => new(255, 255, 215, 0);

    public static Color Orange => new(255, 255, 165, 0);

    public static bool operator ==(Color left, Color right) => left.Equals(right);

    public static bool operator !=(Color left, Color right) => !left.Equals(right);

    public bool Equals(Color other) => A == other.A && R == other.R && G == other.G && B == other.B;

    public override bool Equals(object? obj) => obj is Color other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(A, R, G, B);

    /// <summary>与 WPF 一致输出 <c>#AARRGGBB</c>。</summary>
    public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}
