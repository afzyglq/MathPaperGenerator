using System.Text.Json;
using Xunit;

// 用别名引入：便携类型的名字与 WPF 的同名类型冲突（Point/Point3D/Vector3D/Color），
// 显式别名可以让本文件同时引用两边而不产生歧义。
using CoreColor = MathPaperGenerator.Core.Color;
using CorePoint = MathPaperGenerator.Core.Point;
using CorePoint3D = MathPaperGenerator.Core.Point3D;
using CoreVector = MathPaperGenerator.Core.Vector;
using CoreVector3D = MathPaperGenerator.Core.Vector3D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 便携类型的 **JSON 契约测试**。
///
/// <para><b>为什么这批断言必须存在</b>：旧 <c>.mtg</c> 工程里存的是 WPF 类型序列化出来的 JSON。
/// 把 3D 数学类型换成 Core 的便携类型时，只要属性名或类型有一处不一致，
/// <b>旧工程的 3D 场景就会读不出来</b> —— 而且不会报错：JSON 里少了字段就默认成 0，
/// 表现为"图形塌到原点/消失"。这类契约必须由测试钉住，不能靠人工核对。</para>
///
/// <para>WPF 侧的真实形态由 <see cref="SerializationShapeProbeTests"/> 实测打印，
/// 本文件把那个形态固化成断言。</para>
/// </summary>
public class PortableTypeJsonContractTests
{
    // ===== 一、写出方向：新形态必须与旧形态一致（点与向量）=====

    [Fact]
    public void 便携Point3D的JSON形态与WPF一致()
    {
        // WPF: {"X":1.5,"Y":2.5,"Z":3.5}
        Assert.Equal(@"{""X"":1.5,""Y"":2.5,""Z"":3.5}", JsonSerializer.Serialize(new CorePoint3D(1.5, 2.5, 3.5)));
    }

    [Fact]
    public void 便携Vector3D的JSON形态与WPF一致()
    {
        Assert.Equal(@"{""X"":0,""Y"":1,""Z"":-2}", JsonSerializer.Serialize(new CoreVector3D(0, 1, -2)));
    }

    [Fact]
    public void 便携Point的JSON形态与WPF一致()
    {
        // 3D 对象基类的 LabelOffset 是这个类型，会被写进工程文件
        Assert.Equal(@"{""X"":7,""Y"":-7}", JsonSerializer.Serialize(new CorePoint(7, -7)));
    }

    // ===== 二、读入方向：必须能读旧工程里的 WPF 形态 =====

    /// <summary>
    /// <b>本文件最要紧的一条。</b>
    /// 旧工程里 3D 对象的外观色是 WPF <c>Color</c> 序列化的形态，
    /// 含 <c>ColorContext</c> 与 <c>ScA/ScR/ScG/ScB</c> 四个额外字段。
    /// 便携类型只声明 <c>A/R/G/B</c>，靠 STJ"忽略未知字段"的默认行为把多出来的跳过。
    /// </summary>
    [Fact]
    public void 便携Color能读旧工程里的WPF形态()
    {
        const string legacyColorJson =
            @"{""ColorContext"":null,""A"":255,""R"":255,""G"":0,""B"":0,""ScA"":1,""ScR"":1,""ScG"":0,""ScB"":0}";

        var color = JsonSerializer.Deserialize<CoreColor>(legacyColorJson);

        Assert.Equal(255, color.A);
        Assert.Equal(255, color.R);
        Assert.Equal(0, color.G);
        Assert.Equal(0, color.B);
    }

    /// <summary>新写出的颜色形态是精简的四字段（更小，且旧版本也能读到 A/R/G/B）。</summary>
    [Fact]
    public void 便携Color写出的形态是精简四字段()
    {
        Assert.Equal(@"{""A"":255,""R"":255,""G"":0,""B"":0}",
            JsonSerializer.Serialize(CoreColor.FromRgb(255, 0, 0)));
    }

    /// <summary>读旧工程里的 WPF 三维点（与便携形态本就相同，此处防止将来误改）。</summary>
    [Fact]
    public void 便携Point3D能读旧工程形态()
    {
        var point = JsonSerializer.Deserialize<CorePoint3D>(@"{""X"":22,""Y"":-22,""Z"":16}");

        Assert.Equal(22, point.X);
        Assert.Equal(-22, point.Y);
        Assert.Equal(16, point.Z);
    }

    // ===== 三、行为契约（新写法引入的逻辑）=====

    /// <summary>
    /// 零向量归一化返回零向量而不是 NaN。
    ///
    /// <para>这条不是洁癖：调用方常对"退化但合法"的输入直接归一化（两点重合求方向），
    /// 一旦返回 NaN，NaN 会顺着投影与深度排序扩散，最终表现为**整块图形消失且无任何报错**。</para>
    /// </summary>
    [Fact]
    public void 零向量归一化不产生NaN()
    {
        var normalized = new CoreVector3D(0, 0, 0).Normalize();

        Assert.Equal(0, normalized.X);
        Assert.Equal(0, normalized.Y);
        Assert.Equal(0, normalized.Z);
        Assert.False(double.IsNaN(normalized.X));
    }

    [Fact]
    public void 向量叉积与点积符合右手系定义()
    {
        var x = new CoreVector3D(1, 0, 0);
        var y = new CoreVector3D(0, 1, 0);

        // 右手系：x × y = z
        var cross = CoreVector3D.CrossProduct(x, y);
        Assert.Equal(0, cross.X, 12);
        Assert.Equal(0, cross.Y, 12);
        Assert.Equal(1, cross.Z, 12);

        // 正交向量点积为 0
        Assert.Equal(0, CoreVector3D.DotProduct(x, y), 12);
    }

    /// <summary>
    /// 夹角计算必须夹紧余弦值：浮点误差会让比值略微越过 ±1，
    /// 而 <c>Math.Acos</c> 对越界输入返回 NaN —— 同样是"图形消失"级别的后果。
    /// </summary>
    [Fact]
    public void 平行向量的夹角为零而不是NaN()
    {
        var a = new CoreVector3D(3, 0, 0);
        var b = new CoreVector3D(7, 0, 0);

        var angle = CoreVector3D.AngleBetween(a, b);

        Assert.False(double.IsNaN(angle));
        Assert.Equal(0, angle, 12);
    }

    [Fact]
    public void 相反向量的夹角为PI()
    {
        var angle = CoreVector3D.AngleBetween(new CoreVector3D(1, 0, 0), new CoreVector3D(-1, 0, 0));

        Assert.False(double.IsNaN(angle));
        Assert.Equal(Math.PI, angle, 12);
    }

    /// <summary>颜色混合的比例要被夹紧：越界传入会让 byte 强转回绕，白色变成近黑色（画面出现黑块）。</summary>
    [Theory]
    [InlineData(-5.0)]
    [InlineData(5.0)]
    public void 颜色混合比例越界时被夹紧(double amount)
    {
        var blended = CoreColor.Blend(CoreColor.White, CoreColor.Black, amount);

        // 夹紧后只会得到两个端点色之一，不会因为回绕变成中间值
        var isEndpoint = blended == CoreColor.White || blended == CoreColor.Black;
        Assert.True(isEndpoint, $"越界比例 {amount} 不应产生回绕色，实际 {blended}");
    }

    [Fact]
    public void 颜色混合到一半介于两色之间()
    {
        var blended = CoreColor.Blend(CoreColor.White, CoreColor.Black, 0.5);

        Assert.Equal(128, blended.R);
    }

    // ===== 四、运算契约（搬迁时会大量用到）=====

    [Fact]
    public void 点与向量的加减与WPF语义一致()
    {
        var point = new CorePoint3D(1, 2, 3);
        var vector = new CoreVector3D(10, 20, 30);

        var moved = point + vector;
        Assert.Equal(new CorePoint3D(11, 22, 33), moved);

        // 点 - 点 = 向量
        var delta = moved - point;
        Assert.Equal(vector.X, delta.X, 12);
        Assert.Equal(vector.Y, delta.Y, 12);
        Assert.Equal(vector.Z, delta.Z, 12);

        Assert.Equal(Math.Sqrt(3), new CorePoint3D(1, 1, 1).DistanceTo(CorePoint3D.Origin), 12);
    }

    [Fact]
    public void 二维向量归一化同样不产生NaN()
    {
        var vector = new CoreVector(0, 0).Normalize();

        Assert.Equal(0, vector.X);
        Assert.Equal(0, vector.Y);
    }

    [Fact]
    public void 颜色的字符串形态与WPF一致()
    {
        Assert.Equal("#FFFF0000", CoreColor.FromRgb(255, 0, 0).ToString());
        Assert.Equal("#00000000", CoreColor.Transparent.ToString());
    }
}
