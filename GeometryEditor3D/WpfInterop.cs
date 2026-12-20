using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 内核便携类型 ⇄ WPF 类型的**边界转换**（桌面端专用）。
///
/// <para><b>为什么只能写成扩展方法，写不成隐式转换运算符</b>：
/// 转换运算符必须声明在参与转换的两个类型之一，而这两个类型都改不了 ——
/// 便携类型在 Core，WPF 类型在 WPF。<b>Core 绝对不能引用 WPF</b>
/// （一旦引用，手机端就无法复用，整个分层也就白做了），
/// 所以"让 WPF 端不用改代码"这条路在 C# 里根本不存在。</para>
///
/// <para><b>方向约定</b>：<c>ToWpf</c> 用于把内核算出来的结果交给 WPF 绘制/布局，
/// <c>ToCore</c> 用于把 WPF 的视口尺寸与鼠标坐标交给内核计算。
/// 命名按"目标类型"来定，避免 <c>ToPortable</c> / <c>ToNative</c> 这类
/// 在两端的含义会反过来叫法。</para>
///
/// <para><b>只做 <c>Point</c> / <c>Size</c> / <c>Color</c> 三类</b>：
/// <c>Point3D</c>/<c>Vector3D</c> 在桌面端是用<em>类型别名</em>直接指向便携类型的
/// （见 <c>GeometryCanvas3D</c> 等文件的 using 别名），因此无需转换；
/// 这样也不会与 WPF 的 <c>Size</c>/<c>Point</c>/<c>Color</c> 产生同名歧义。</para>
/// </summary>
internal static class WpfInterop
{
    public static System.Windows.Point ToWpf(this Point point) => new(point.X, point.Y);

    public static Point ToCore(this System.Windows.Point point) => new(point.X, point.Y);

    public static System.Windows.Size ToWpf(this Size size) => new(size.Width, size.Height);

    public static Size ToCore(this System.Windows.Size size) => new(size.Width, size.Height);

    public static System.Windows.Media.Color ToWpf(this Color color) =>
        System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B);

    public static Color ToCore(this System.Windows.Media.Color color) =>
        Color.FromArgb(color.A, color.R, color.G, color.B);

    public static System.Windows.Media.Media3D.Vector3D ToWpf(this Vector3D vector) =>
        new(vector.X, vector.Y, vector.Z);

    public static Vector3D ToCore(this System.Windows.Media.Media3D.Vector3D vector) =>
        new(vector.X, vector.Y, vector.Z);
}


