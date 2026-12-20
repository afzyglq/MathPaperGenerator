using MathPaperGenerator.GeometryEditor;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="GeoScriptParser"/>（几何脚本解析，681 行）的回归测试。
///
/// <para>这块此前零测试，而它被脚本导入与 AI 生成两条路径共用；
/// 解析出的对象还要经过 <see cref="GeoObject.IsRenderable"/> 过滤后才能渲染，
/// 因此"解析成功但对象残缺"这类问题会表现为"图形画不出来"。</para>
///
/// <para>测试体包在 <see cref="Sta.Run"/> 中：几何对象会创建 WPF 画笔等资源。</para>
/// </summary>
public class GeoScriptParserTests
{
    [Fact]
    public void 定义点与线段() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();
        var (objects, _, _, errors) = parser.Parse("P A(0,0); P B(3,0)\nS A-B");

        Assert.Empty(errors);
        Assert.Equal(2, objects.OfType<GeoPoint>().Count());
        Assert.Single(objects.OfType<GeoSegment>());
    });

    [Fact]
    public void 圆_以点为圆心过另一点() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();
        var (objects, _, _, errors) = parser.Parse("P O(0,0); P A(3,0)\nC O-A");

        Assert.Empty(errors);
        Assert.Single(objects.OfType<GeoCircle>());
    });

    [Fact]
    public void 坐标系指令() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();
        var (_, coord, _, errors) = parser.Parse("grid on\nrange x[-5,5] y[-4,4]\ntick 2");

        Assert.Empty(errors);
        Assert.True(coord.Enabled);
        Assert.Equal(-5, coord.XMin, 6);
        Assert.Equal(5, coord.XMax, 6);
        Assert.Equal(-4, coord.YMin, 6);
        Assert.Equal(4, coord.YMax, 6);
        Assert.Equal(2, coord.TickInterval, 6);
    });

    [Fact]
    public void 显函数() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();
        var (_, _, functions, errors) = parser.Parse("f y=x^2");

        Assert.Empty(errors);
        Assert.Single(functions);
    });

    [Fact]
    public void 注释行被忽略() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();
        var (objects, _, _, errors) = parser.Parse("// 这是一行注释\nP A(1,2)");

        Assert.Empty(errors);
        Assert.Single(objects.OfType<GeoPoint>());
    });

    [Fact]
    public void 空脚本得到空结果() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();
        var (objects, _, functions, errors) = parser.Parse("");

        Assert.Empty(objects);
        Assert.Empty(functions);
        Assert.Empty(errors);
    });

    /// <summary>
    /// 非法指令必须"给出错误"而不是静默忽略或抛异常：
    /// 静默忽略会让用户以为脚本生效了，抛异常则会让整篇文档导入中断。
    /// </summary>
    [Fact]
    public void 无法识别的指令被记录为错误() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();

        Exception? failure = null;
        List<string>? errors = null;
        try
        {
            var (_, _, _, parsed) = parser.Parse("这既不是指令也不是注释");
            errors = parsed;
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        Assert.Null(failure);
        Assert.NotNull(errors);
        Assert.NotEmpty(errors!);
    });

    [Fact]
    public void 解析出的对象都通过可渲染性检查() => Sta.Run(() =>
    {
        var parser = new GeoScriptParser();
        var (objects, _, _, errors) = parser.Parse(
            "P A(0,0); P B(3,0); P C(0,4)\nS A-B; S B-C; S C-A\nC A-B\nA C-A-B");

        Assert.Empty(errors);

        // 解析结果会直接进入渲染；任何"不完整"的对象都会在渲染时抛 NullReferenceException
        Assert.All(objects, obj => Assert.True(
            GeoObject.IsRenderable(obj),
            $"解析出的 {obj.GetType().Name} 未通过 IsRenderable 检查"));
    });
}
