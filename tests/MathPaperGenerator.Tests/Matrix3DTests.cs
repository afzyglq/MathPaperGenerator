using MathPaperGenerator.Core;
using Xunit;

using CoreMatrix = MathPaperGenerator.Core.Matrix3D;
using CorePoint4D = MathPaperGenerator.Core.Point4D;
using CoreSize = MathPaperGenerator.Core.Size;
using WpfMatrix = System.Windows.Media.Media3D.Matrix3D;
using WpfPoint4D = System.Windows.Media.Media3D.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 便携 <see cref="CoreMatrix"/> 与 WPF <c>Matrix3D</c> 的**交叉验证测试**。
///
/// <para><b>为什么必须交叉验证</b>：投影管线里的矩阵是按"行向量约定"逐项填写的
/// （见 <c>Camera3D.GetViewMatrix</c>）。把 WPF 的矩阵换成自研实现时，
/// 一旦约定弄反（行向量 ↔ 列向量），图形会变成镜像或错位 ——
/// <b>不报错、不崩溃，只是全错</b>，而且很容易被误当成"相机参数不对"。</para>
///
/// <para>做法是拿同一批数值同时喂给两个实现，逐元素比对。这样"等价"是被<em>证明</em>的，
/// 而不是靠读公式确认。</para>
/// </summary>
public class Matrix3DTests
{
    /// <summary>一个有代表性的可逆矩阵（含旋转/缩放/平移成分，非对角）。</summary>
    private static readonly double[] Sample =
    {
        0.8, -0.6, 0.0, 0.0,
        0.6, 0.8, 0.0, 0.0,
        0.0, 0.0, 1.5, 0.0,
        1.0, 2.0, -3.0, 1.0,
    };

    /// <summary>第二个矩阵：故意与第一个不同，才能暴露乘法顺序写错。</summary>
    private static readonly double[] Other =
    {
        1.2, 0.0, 0.3, 0.0,
        0.0, 0.9, -0.4, 0.0,
        0.1, 0.2, 2.0, 0.0,
        -2.0, 1.0, 0.5, 1.0,
    };

    private static CoreMatrix Core(double[] v) => new(
        v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7],
        v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);

    private static WpfMatrix Wpf(double[] v) => new(
        v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7],
        v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);

    /// <summary>逐元素比对两个实现。</summary>
    private static void AssertSame(CoreMatrix core, WpfMatrix wpf, string what)
    {
        Assert.Equal(wpf.M11, core.M11, 9e-9);
        Assert.Equal(wpf.M12, core.M12, 9e-9);
        Assert.Equal(wpf.M13, core.M13, 9e-9);
        Assert.Equal(wpf.M14, core.M14, 9e-9);
        Assert.Equal(wpf.M21, core.M21, 9e-9);
        Assert.Equal(wpf.M22, core.M22, 9e-9);
        Assert.Equal(wpf.M23, core.M23, 9e-9);
        Assert.Equal(wpf.M24, core.M24, 9e-9);
        Assert.Equal(wpf.M31, core.M31, 9e-9);
        Assert.Equal(wpf.M32, core.M32, 9e-9);
        Assert.Equal(wpf.M33, core.M33, 9e-9);
        Assert.Equal(wpf.M34, core.M34, 9e-9);
        Assert.Equal(wpf.OffsetX, core.OffsetX, 9e-9);
        Assert.Equal(wpf.OffsetY, core.OffsetY, 9e-9);
        Assert.Equal(wpf.OffsetZ, core.OffsetZ, 9e-9);
        Assert.Equal(wpf.M44, core.M44, 9e-9);

        Assert.True(true, what);
    }

    [Fact]
    public void 单位矩阵与WPF一致()
    {
        AssertSame(CoreMatrix.Identity, WpfMatrix.Identity, "Identity");
    }

    [Fact]
    public void 构造函数按行主序存放与WPF一致()
    {
        AssertSame(Core(Sample), Wpf(Sample), "构造函数");
    }

    /// <summary>
    /// 矩阵乘法必须与 WPF 一致 —— 这条能同时抓住"行/列向量约定弄反"与"乘法顺序颠倒"两类错误。
    /// </summary>
    [Fact]
    public void 矩阵乘法与WPF逐元素一致()
    {
        AssertSame(Core(Sample) * Core(Other), Wpf(Sample) * Wpf(Other), "A*B");
        AssertSame(Core(Other) * Core(Sample), Wpf(Other) * Wpf(Sample), "B*A");
    }

    [Fact]
    public void 求逆与WPF逐元素一致()
    {
        var core = Core(Sample);
        var wpf = Wpf(Sample);

        core.Invert();
        wpf.Invert();

        AssertSame(core, wpf, "Invert");
    }

    /// <summary>
    /// 行向量变换必须与 WPF 一致：<c>v' = v · M</c>。
    /// 这是投影（<c>world * (view * proj)</c>）与近裁剪面裁剪的直接依据。
    /// </summary>
    [Fact]
    public void 行向量变换与WPF一致()
    {
        var point = new CorePoint4D(3.5, -1.25, 7.0, 1.0);
        var wpfPoint = new WpfPoint4D(3.5, -1.25, 7.0, 1.0);

        var coreResult = point.Transform(Core(Sample));
        var wpfResult = wpfPoint * Wpf(Sample);

        Assert.Equal(wpfResult.X, coreResult.X, 9e-9);
        Assert.Equal(wpfResult.Y, coreResult.Y, 9e-9);
        Assert.Equal(wpfResult.Z, coreResult.Z, 9e-9);
        Assert.Equal(wpfResult.W, coreResult.W, 9e-9);
    }

    /// <summary>组合变换必须一致：投影里用的是 <c>world * (view * proj)</c> 这种"先乘矩阵再作用"的写法。</summary>
    [Fact]
    public void 组合变换的顺序与WPF一致()
    {
        var coreCombined = Core(Sample) * Core(Other);
        var wpfCombined = Wpf(Sample) * Wpf(Other);

        var coreResult = new CorePoint4D(1, 2, 3, 1).Transform(coreCombined);
        var wpfResult = new WpfPoint4D(1, 2, 3, 1) * wpfCombined;

        Assert.Equal(wpfResult.X, coreResult.X, 9e-9);
        Assert.Equal(wpfResult.Y, coreResult.Y, 9e-9);
        Assert.Equal(wpfResult.Z, coreResult.Z, 9e-9);
        Assert.Equal(wpfResult.W, coreResult.W, 9e-9);
    }

    /// <summary>行列式与 WPF 一致（求逆公式的分母，写错会让所有逆矩阵整体偏一个倍数）。</summary>
    [Fact]
    public void 行列式与WPF一致()
    {
        Assert.Equal(Wpf(Sample).Determinant, Core(Sample).Determinant, 9e-9);
        Assert.Equal(Wpf(Other).Determinant, Core(Other).Determinant, 9e-9);
    }

    /// <summary><c>M · M⁻¹ = E</c>：自洽性检查，与 WPF 无关，能抓住求逆公式的笔误。</summary>
    [Fact]
    public void 求逆后乘回原矩阵得到单位矩阵()
    {
        var matrix = Core(Sample);
        var inverse = matrix;

        inverse.Invert();

        AssertSame(matrix * inverse, WpfMatrix.Identity, "M*M⁻¹");
    }

    /// <summary>
    /// 不可逆矩阵退化为单位矩阵，而不是产生 NaN 或抛异常。
    ///
    /// <para>调用方是"屏幕坐标 → 世界射线"这类交互路径：一次求逆失败就让整个工具崩掉
    /// 是不可接受的；退化为单位矩阵只会得到一条方向不对的射线，下一次操作即可恢复。</para>
    /// </summary>
    [Fact]
    public void 奇异矩阵求逆退化为单位矩阵而不是NaN()
    {
        // 第三行与第一行成比例 → 行列式为 0
        var singular = new CoreMatrix(
            1, 2, 3, 0,
            2, 4, 6, 0,
            0, 0, 1, 0,
            0, 0, 0, 1);

        singular.Invert();

        Assert.True(singular.IsIdentity, $"不可逆矩阵应退化为单位矩阵，实际 {singular.M11},{singular.M12}…");
        Assert.True(double.IsFinite(singular.M11));
    }

    // ===== Size 的基本契约 =====

    [Fact]
    public void Size的宽高比在高度为零时退回1()
    {
        // 除零会让 aspect 变成 ∞ 或 NaN，进而污染整个投影矩阵 —— 必须显式兜住
        Assert.Equal(1, new CoreSize(800, 0).AspectRatio);
        Assert.Equal(2, new CoreSize(800, 400).AspectRatio);
    }
}
