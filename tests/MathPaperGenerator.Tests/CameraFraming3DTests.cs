using MathPaperGenerator.GeometryEditor3D;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 投影模式切换时的**取景尺度**回归测试。
///
/// <para>用户报告"点击透视以外的按钮（顶/前/侧），编辑界面只有下面有几何图形、还没显示完全"。
/// 根因是 <c>ApplyPreset</c> 只改了投影模式，没有换算取景尺度：透视看
/// <c>FocusDistance</c>、正交看 <c>OrthographicHeight</c>，两者互不相干，
/// 于是切过去之后画面突然放大，图形被裁掉。</para>
///
/// <para>这里断言的核心契约是：**切换模式前后"每像素对应多少世界单位"必须一致**，
/// 也就是用户眼里图形大小不变。这条一旦被破坏，画面就会跳变。</para>
/// </summary>
public class CameraFraming3DTests
{
    private const double ViewportHeight = 600;

    /// <summary>透视 → 正交：视觉大小不变。</summary>
    [Fact]
    public void 透视切正交保持视觉大小()
    {
        var camera = new Camera3D();

        var before = camera.WorldUnitsPerPixel(ViewportHeight);
        camera.SetOrthographic(true);
        var after = camera.WorldUnitsPerPixel(ViewportHeight);

        Assert.Equal(before, after, 6);
    }

    /// <summary>正交 → 透视：同样不变（两边都要能换算，不能只单向）。</summary>
    [Fact]
    public void 正交切透视保持视觉大小()
    {
        var camera = new Camera3D();
        camera.SetOrthographic(true);

        var before = camera.WorldUnitsPerPixel(ViewportHeight);
        camera.SetOrthographic(false);
        var after = camera.WorldUnitsPerPixel(ViewportHeight);

        Assert.Equal(before, after, 6);
    }

    /// <summary>
    /// 在透视下先缩放（改变 FocusDistance），再切到正交 —— 这一步最容易出问题，
    /// 因为两个参数一个变了、另一个没变。
    /// </summary>
    [Fact]
    public void 透视缩放过再切正交仍保持视觉大小()
    {
        var camera = new Camera3D();

        camera.Zoom(6);   // 放大若干档，FocusDistance 明显变小

        var before = camera.WorldUnitsPerPixel(ViewportHeight);
        camera.SetOrthographic(true);

        Assert.Equal(before, camera.WorldUnitsPerPixel(ViewportHeight), 6);
    }

    /// <summary>
    /// 切到顶/前/侧任意一个预设，画面大小都必须与切换前一致 ——
    /// 这正是用户看到"显示不全"的那一步操作。
    /// </summary>
    [Theory]
    [InlineData(ViewPreset.Top)]
    [InlineData(ViewPreset.Front)]
    [InlineData(ViewPreset.Side)]
    [InlineData(ViewPreset.Perspective)]
    public void 切换预设视角不改变视觉大小(ViewPreset preset)
    {
        var camera = new Camera3D();

        var before = camera.WorldUnitsPerPixel(ViewportHeight);
        camera.ApplyPreset(preset);

        Assert.Equal(before, camera.WorldUnitsPerPixel(ViewportHeight), 6);
    }

    /// <summary>反复来回切换不应产生累积漂移（否则切几次之后画面就跑了）。</summary>
    [Fact]
    public void 反复切换投影模式不漂移()
    {
        var camera = new Camera3D();

        var original = camera.WorldUnitsPerPixel(ViewportHeight);

        for (var i = 0; i < 10; i++)
        {
            camera.SetOrthographic(true);
            camera.SetOrthographic(false);
        }

        Assert.Equal(original, camera.WorldUnitsPerPixel(ViewportHeight), 6);
    }

    /// <summary>
    /// 重复调用同一个模式不应改变任何东西 —— 否则界面上"点一下已经选中的按钮"
    /// 也会把画面动一下。
    /// </summary>
    [Fact]
    public void 重复设置同一模式不变更取景参数()
    {
        var camera = new Camera3D();
        camera.SetOrthographic(true);

        var height = camera.OrthographicHeight;
        camera.SetOrthographic(true);

        Assert.Equal(height, camera.OrthographicHeight, 9);
    }

    /// <summary>非法取景高度应被忽略，而不是把相机弄成一个无法挽回的状态。</summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    public void 非法取景高度被忽略(double height)
    {
        var camera = new Camera3D();
        camera.SetOrthographic(true);

        var before = camera.OrthographicHeight;
        camera.SetOrthographicVisibleHeight(height);

        Assert.Equal(before, camera.OrthographicHeight, 9);
    }

    /// <summary>正交模式下设定了取景高度后，可见范围必须真的按它变化。</summary>
    [Fact]
    public void 设定取景高度后可见范围随之变化()
    {
        var camera = new Camera3D();
        camera.SetOrthographic(true);

        camera.SetOrthographicVisibleHeight(10);
        Assert.Equal(10.0 / ViewportHeight, camera.WorldUnitsPerPixel(ViewportHeight), 9);

        camera.SetOrthographicVisibleHeight(20);
        Assert.Equal(20.0 / ViewportHeight, camera.WorldUnitsPerPixel(ViewportHeight), 9);
    }
}
