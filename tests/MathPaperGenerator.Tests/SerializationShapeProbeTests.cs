using System.Windows.Media;
using MathPaperGenerator.GeometryEditor3D;
using Xunit;
using Xunit.Abstractions;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 探针：打印 3D 场景真实的 JSON 形态。
///
/// <para><b>为什么必须实测</b>：下一步要把 WPF 的 <c>Point3D</c>/<c>Vector3D</c>/<c>Color</c>
/// 换成 Core 里的便携类型，而**旧工程文件里存的是 WPF 类型序列化出来的 JSON**。
/// 便携类型的 JSON 形态必须与之逐字段一致，否则老工程里的 3D 场景会读不出来 ——
/// 而这类不兼容不会报错，只会表现为"图形没了"。</para>
///
/// <para>尤其 <c>Color</c>：它是 WPF 结构体，除 <c>A/R/G/B</c> 外还有
/// <c>ScA/ScR/ScG/ScB</c>、<c>ColorContext</c>、<c>IsScRGB</c> 等只读属性，
/// 而 STJ 会把所有可读属性都写出来。凭推理无法断定最终形态，只能打印出来看。</para>
/// </summary>
public class SerializationShapeProbeTests
{
    private readonly ITestOutputHelper _output;

    public SerializationShapeProbeTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void 探针_颜色与坐标的实际JSON形态()
    {
        var scene = new Scene3D();

        var point = new GeoPoint3D
        {
            Position = new Point3D(1.5, 2.5, 3.5),
            OverrideColor = MathPaperGenerator.Core.Color.Red,
            Label = "A",
        };

        scene.Objects.Add(point);

        _output.WriteLine(scene.ToJson());
    }

    /// <summary>未设置外观色时（绝大多数情况）的形态，用于对比。</summary>
    [Fact]
    public void 探针_未设置外观色时的JSON形态()
    {
        var scene = new Scene3D();

        scene.Objects.Add(new GeoPoint3D
        {
            Position = new Point3D(0, 0, 0),
        });

        _output.WriteLine(scene.ToJson());
    }

    /// <summary>向量与相机的形态（相机含 Point3D/Vector3D 字段）。</summary>
    [Fact]
    public void 探针_相机与向量的JSON形态()
    {
        var scene = new Scene3D();
        scene.Camera.Position = new Point3D(22, -22, 16);

        _output.WriteLine(scene.ToJson());
    }

    /// <summary>
    /// 把 WPF <c>Color</c> 的实测形态固化成断言。
    ///
    /// <para>Core 里便携 <c>Color</c> 的旧工程兼容性**完全建立在这个形态上**：
    /// 它只声明 <c>A/R/G/B</c>，靠 STJ"忽略未知字段"的默认行为跳过
    /// <c>ColorContext</c> 与 <c>ScA/ScR/ScG/ScB</c>。</para>
    ///
    /// <para>若 .NET/WPF 升级后改变该形态（例如把 <c>A/R/G/B</c> 改名或去掉），
    /// 这条测试会立刻失败 —— 而不是等用户打开老工程时才发现颜色全黑。</para>
    /// </summary>
    [Fact]
    public void WPF颜色的序列化形态被钉住()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Colors.Red);

        Assert.Contains(@"""R"":255", json);
        Assert.Contains(@"""G"":0", json);
        Assert.Contains(@"""B"":0", json);
    }
}
