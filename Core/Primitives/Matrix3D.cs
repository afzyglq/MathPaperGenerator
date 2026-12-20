namespace MathPaperGenerator.Core;

/// <summary>
/// 齐次坐标下的四维点（x, y, z, w）。仅用于与 <see cref="Matrix3D"/> 做行向量变换。
///
/// <para>替换 WPF 的 <c>System.Windows.Media.Media3D.Point4D</c>。
/// 投影管线里 <c>new Point4D(x, y, z, 1) * 矩阵</c> 完成仿射变换，
/// 之后除以 <c>W</c> 得到 NDC —— 这是投影与近裁剪面裁剪的基础。</para>
///
/// <para>不参与序列化（运行时的中间量）。</para>
/// </summary>
public struct Point4D : IEquatable<Point4D>
{
    public double X { get; set; }

    public double Y { get; set; }

    public double Z { get; set; }

    public double W { get; set; }

    public Point4D(double x, double y, double z, double w)
    {
        X = x;
        Y = y;
        Z = z;
        W = w;
    }

    /// <summary>点积（WPF 的 <c>DotProduct</c> 对应物）。</summary>
    public double DotProduct(Point4D other) =>
        X * other.X + Y * other.Y + Z * other.Z + W * other.W;

    /// <summary>
    /// 行向量变换：<c>v' = v · M</c>（与 WPF 的 <c>Point4D * Matrix3D</c> 完全同义）。
    ///
    /// <para>写成运算符而不是扩展方法：投影管线的既有代码写法就是
    /// <c>new Point4D(x,y,z,1) * (view * proj)</c>，若只提供扩展方法，
    /// 所有调用点都得改成 <c>.Transform(...)</c>，白白增加搬迁改动面。</para>
    /// </summary>
    public static Point4D operator *(Point4D point, Matrix3D matrix) => new(
        point.X * matrix.M11 + point.Y * matrix.M21 + point.Z * matrix.M31 + point.W * matrix.OffsetX,
        point.X * matrix.M12 + point.Y * matrix.M22 + point.Z * matrix.M32 + point.W * matrix.OffsetY,
        point.X * matrix.M13 + point.Y * matrix.M23 + point.Z * matrix.M33 + point.W * matrix.OffsetZ,
        point.X * matrix.M14 + point.Y * matrix.M24 + point.Z * matrix.M34 + point.W * matrix.M44);

    public static bool operator ==(Point4D left, Point4D right) => left.Equals(right);

    public static bool operator !=(Point4D left, Point4D right) => !left.Equals(right);

    public bool Equals(Point4D other) =>
        X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z) && W.Equals(other.W);

    public override bool Equals(object? obj) => obj is Point4D other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y, Z, W);

    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({X:0.###}, {Y:0.###}, {Z:0.###}, {W:0.###})");
}

/// <summary>
/// 平台无关的 4×4 变换矩阵，**与 WPF <c>Matrix3D</c> 完全同构**：
/// 按行主序存放 <c>M11..M44</c>，采用**行向量约定** <c>v' = v · M</c>。
///
/// <para><b>为什么必须逐元素同构</b>：相机的视角矩阵与投影矩阵是按行向量约定逐项填写的
/// （见 <c>Camera3D.GetViewMatrix</c> 的注释）。如果这里换成列向量约定，
/// 图形会静默地变成镜像/错位 —— 不报错但全错。因此本类型的行为由
/// <c>Matrix3DTests</c> 与 WPF 的 <c>Matrix3D</c> 做**逐元素交叉验证**钉住。</para>
///
/// <para>只实现现有代码实际用到的能力：16 值构造、矩阵乘、就地求逆、以及
/// 借助 <see cref="Point4D"/> 的行向量变换。不追求覆盖 WPF 的全部 API。</para>
///
/// <para>不参与序列化（运行时的中间量）。</para>
/// </summary>
public struct Matrix3D : IEquatable<Matrix3D>
{
    public double M11 { get; set; }
    public double M12 { get; set; }
    public double M13 { get; set; }
    public double M14 { get; set; }

    public double M21 { get; set; }
    public double M22 { get; set; }
    public double M23 { get; set; }
    public double M24 { get; set; }

    public double M31 { get; set; }
    public double M32 { get; set; }
    public double M33 { get; set; }
    public double M34 { get; set; }

    // 末行前三项**必须叫 OffsetX/OffsetY/OffsetZ**：WPF 的 Matrix3D 就是这么命名的
    // （没有 OffsetX/OffsetY/OffsetZ 这三个属性）。便携类型要与它逐项同名，
    // 搬迁时所有访问末行的代码才不用改 —— 这是编译器实测出来的，不是猜的。
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double OffsetZ { get; set; }
    public double M44 { get; set; }

    /// <summary>参数顺序与 WPF <c>Matrix3D</c> 的构造函数一致（按行）。</summary>
    public Matrix3D(
        double m11, double m12, double m13, double m14,
        double m21, double m22, double m23, double m24,
        double m31, double m32, double m33, double m34,
        double m41, double m42, double m43, double m44)
    {
        M11 = m11; M12 = m12; M13 = m13; M14 = m14;
        M21 = m21; M22 = m22; M23 = m23; M24 = m24;
        M31 = m31; M32 = m32; M33 = m33; M34 = m34;
        OffsetX = m41; OffsetY = m42; OffsetZ = m43; M44 = m44;
    }

    public static Matrix3D Identity => new(
        1, 0, 0, 0,
        0, 1, 0, 0,
        0, 0, 1, 0,
        0, 0, 0, 1);

    /// <summary>是否为（近似）单位矩阵，用于求逆失败的判定。</summary>
    public bool IsIdentity
    {
        get
        {
            const double tolerance = 1e-12;
            return Math.Abs(M11 - 1) < tolerance && Math.Abs(M22 - 1) < tolerance
                && Math.Abs(M33 - 1) < tolerance && Math.Abs(M44 - 1) < tolerance
                && Math.Abs(M12) < tolerance && Math.Abs(M13) < tolerance && Math.Abs(M14) < tolerance
                && Math.Abs(M21) < tolerance && Math.Abs(M23) < tolerance && Math.Abs(M24) < tolerance
                && Math.Abs(M31) < tolerance && Math.Abs(M32) < tolerance && Math.Abs(M34) < tolerance
                && Math.Abs(OffsetX) < tolerance && Math.Abs(OffsetY) < tolerance && Math.Abs(OffsetZ) < tolerance;
        }
    }

    public double Determinant =>
        M11 * M22 * M33 * M44 - M11 * M22 * M34 * OffsetZ + M11 * M23 * M34 * OffsetY - M11 * M23 * M32 * M44
        + M11 * M24 * M32 * OffsetZ - M11 * M24 * M33 * OffsetY - M12 * M23 * M34 * OffsetX + M12 * M23 * M31 * M44
        - M12 * M24 * M31 * OffsetZ + M12 * M24 * M33 * OffsetX - M12 * M21 * M33 * M44 + M12 * M21 * M34 * OffsetZ
        + M13 * M24 * M31 * OffsetY - M13 * M24 * M32 * OffsetX + M13 * M21 * M32 * M44 - M13 * M21 * M34 * OffsetY
        + M13 * M22 * M34 * OffsetX - M13 * M22 * M31 * M44 - M14 * M21 * M32 * OffsetZ + M14 * M21 * M33 * OffsetY
        - M14 * M22 * M33 * OffsetX + M14 * M22 * M31 * OffsetZ - M14 * M23 * M31 * OffsetY + M14 * M23 * M32 * OffsetX;

    /// <summary>
    /// 矩阵乘法（行向量约定下 <c>combined = view * projection</c>，
    /// 表示"先做 <paramref name="left"/> 再做 <paramref name="right"/>"）。
    /// </summary>
    public static Matrix3D operator *(Matrix3D left, Matrix3D right) => new(
        left.M11 * right.M11 + left.M12 * right.M21 + left.M13 * right.M31 + left.M14 * right.OffsetX,
        left.M11 * right.M12 + left.M12 * right.M22 + left.M13 * right.M32 + left.M14 * right.OffsetY,
        left.M11 * right.M13 + left.M12 * right.M23 + left.M13 * right.M33 + left.M14 * right.OffsetZ,
        left.M11 * right.M14 + left.M12 * right.M24 + left.M13 * right.M34 + left.M14 * right.M44,

        left.M21 * right.M11 + left.M22 * right.M21 + left.M23 * right.M31 + left.M24 * right.OffsetX,
        left.M21 * right.M12 + left.M22 * right.M22 + left.M23 * right.M32 + left.M24 * right.OffsetY,
        left.M21 * right.M13 + left.M22 * right.M23 + left.M23 * right.M33 + left.M24 * right.OffsetZ,
        left.M21 * right.M14 + left.M22 * right.M24 + left.M23 * right.M34 + left.M24 * right.M44,

        left.M31 * right.M11 + left.M32 * right.M21 + left.M33 * right.M31 + left.M34 * right.OffsetX,
        left.M31 * right.M12 + left.M32 * right.M22 + left.M33 * right.M32 + left.M34 * right.OffsetY,
        left.M31 * right.M13 + left.M32 * right.M23 + left.M33 * right.M33 + left.M34 * right.OffsetZ,
        left.M31 * right.M14 + left.M32 * right.M24 + left.M33 * right.M34 + left.M34 * right.M44,

        left.OffsetX * right.M11 + left.OffsetY * right.M21 + left.OffsetZ * right.M31 + left.M44 * right.OffsetX,
        left.OffsetX * right.M12 + left.OffsetY * right.M22 + left.OffsetZ * right.M32 + left.M44 * right.OffsetY,
        left.OffsetX * right.M13 + left.OffsetY * right.M23 + left.OffsetZ * right.M33 + left.M44 * right.OffsetZ,
        left.OffsetX * right.M14 + left.OffsetY * right.M24 + left.OffsetZ * right.M34 + left.M44 * right.M44);

    /// <summary>
    /// 是否可逆（对应 WPF 的 <c>Matrix3D.HasInverse</c>）。
    ///
    /// <para>调用方用它做前置判断：不可逆时跳过投影，而不是让 <see cref="Invert"/>
    /// 退化成单位矩阵后再算出一条方向错误的射线。</para>
    /// </summary>
    public bool HasInverse
    {
        get
        {
            var determinant = Determinant;
            return double.IsFinite(determinant) && Math.Abs(determinant) > 1e-12;
        }
    }

    /// <summary>
    /// 就地求逆（与 WPF <c>Matrix3D.Invert()</c> 的调用形态一致：作用于本变量）。
    ///
    /// <para><b>用高斯-约当消元，而不是手写 4×4 余子式展开</b>：余子式公式有 16 项、
    /// 每一项又是 6 个乘积的和，极易写错且几乎无法复核 —— 本实现最初就是那样写的，
    /// 结果被 <c>Matrix3DTests</c> 与 WPF 的交叉验证当场抓出错误。
    /// 消元法逻辑短到可以逐行检查，配部分主元后数值稳定性也更好。</para>
    ///
    /// <para>矩阵不可逆时置为单位矩阵（而不是抛异常或留下 NaN）：
    /// 调用方是"屏幕坐标 → 世界射线"这类交互路径，一次求逆失败就让整个工具崩掉是不可接受的；
    /// 退化为单位矩阵只会得到一条方向不对的射线，下一次操作即可恢复。</para>
    /// </summary>
    public void Invert()
    {
        var matrix = new[,]
        {
            { M11, M12, M13, M14 },
            { M21, M22, M23, M24 },
            { M31, M32, M33, M34 },
            { OffsetX, OffsetY, OffsetZ, M44 },
        };

        var inverse = new[,]
        {
            { 1.0, 0.0, 0.0, 0.0 },
            { 0.0, 1.0, 0.0, 0.0 },
            { 0.0, 0.0, 1.0, 0.0 },
            { 0.0, 0.0, 0.0, 1.0 },
        };

        for (var column = 0; column < 4; column++)
        {
            // 部分主元：取该列绝对值最大的行交换上来。
            // 不这么做时，主元接近 0 会放大舍入误差（视图矩阵的行列式常常很小）。
            var pivotRow = column;
            for (var row = column + 1; row < 4; row++)
            {
                if (Math.Abs(matrix[row, column]) > Math.Abs(matrix[pivotRow, column]))
                    pivotRow = row;
            }

            // 主元为 0 ⇒ 矩阵奇异，退化为单位矩阵
            if (Math.Abs(matrix[pivotRow, column]) < 1e-12)
            {
                this = Identity;
                return;
            }

            if (pivotRow != column)
            {
                for (var k = 0; k < 4; k++)
                {
                    (matrix[column, k], matrix[pivotRow, k]) = (matrix[pivotRow, k], matrix[column, k]);
                    (inverse[column, k], inverse[pivotRow, k]) = (inverse[pivotRow, k], inverse[column, k]);
                }
            }

            var pivot = matrix[column, column];
            for (var k = 0; k < 4; k++)
            {
                matrix[column, k] /= pivot;
                inverse[column, k] /= pivot;
            }

            // 把该列的其它行全部消成 0（约当消元：一次到位得到单位矩阵左半边）
            for (var row = 0; row < 4; row++)
            {
                if (row == column) continue;

                var factor = matrix[row, column];
                if (factor == 0) continue;

                for (var k = 0; k < 4; k++)
                {
                    matrix[row, k] -= factor * matrix[column, k];
                    inverse[row, k] -= factor * inverse[column, k];
                }
            }
        }

        M11 = inverse[0, 0]; M12 = inverse[0, 1]; M13 = inverse[0, 2]; M14 = inverse[0, 3];
        M21 = inverse[1, 0]; M22 = inverse[1, 1]; M23 = inverse[1, 2]; M24 = inverse[1, 3];
        M31 = inverse[2, 0]; M32 = inverse[2, 1]; M33 = inverse[2, 2]; M34 = inverse[2, 3];
        OffsetX = inverse[3, 0]; OffsetY = inverse[3, 1]; OffsetZ = inverse[3, 2]; M44 = inverse[3, 3];
    }

    public static bool operator ==(Matrix3D left, Matrix3D right) => left.Equals(right);

    public static bool operator !=(Matrix3D left, Matrix3D right) => !left.Equals(right);

    public bool Equals(Matrix3D other) =>
        M11.Equals(other.M11) && M12.Equals(other.M12) && M13.Equals(other.M13) && M14.Equals(other.M14)
        && M21.Equals(other.M21) && M22.Equals(other.M22) && M23.Equals(other.M23) && M24.Equals(other.M24)
        && M31.Equals(other.M31) && M32.Equals(other.M32) && M33.Equals(other.M33) && M34.Equals(other.M34)
        && OffsetX.Equals(other.OffsetX) && OffsetY.Equals(other.OffsetY)
        && OffsetZ.Equals(other.OffsetZ) && M44.Equals(other.M44);

    public override bool Equals(object? obj) => obj is Matrix3D other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(HashCode.Combine(M11, M12, M13, M14, M21, M22, M23, M24),
            HashCode.Combine(M31, M32, M33, M34, OffsetX, OffsetY, OffsetZ, M44));
}

/// <summary>
/// <see cref="Point4D"/> 与 <see cref="Matrix3D"/> 之间的行向量变换。
///
/// <para>写成扩展方法而不是运算符重载：运算符必须定义在参与运算的两个类型之一，
/// 而这两个类型都在本程序集内、本可以定义运算符 —— 这里用扩展方法只是为了
/// 与"边界转换用扩展方法"的既有约定保持一致，并让调用点
/// <c>point * matrix</c> 的写法与 WPF 完全一致（见 <c>Matrix3D</c> 的运算符）。</para>
/// </summary>
public static class Point4DExtensions
{
    /// <summary>行向量变换：<c>v' = v · M</c>（与 WPF 的 <c>Point4D * Matrix3D</c> 同义）。</summary>
    public static Point4D Transform(this Point4D point, Matrix3D matrix) => new(
        point.X * matrix.M11 + point.Y * matrix.M21 + point.Z * matrix.M31 + point.W * matrix.OffsetX,
        point.X * matrix.M12 + point.Y * matrix.M22 + point.Z * matrix.M32 + point.W * matrix.OffsetY,
        point.X * matrix.M13 + point.Y * matrix.M23 + point.Z * matrix.M33 + point.W * matrix.OffsetZ,
        point.X * matrix.M14 + point.Y * matrix.M24 + point.Z * matrix.M34 + point.W * matrix.M44);
}
