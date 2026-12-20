using System;
using System.Windows.Documents;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="XamlGuard"/>（XAML 反序列化的安全闸门）的回归测试。
///
/// <para>这块是纯安全逻辑，零测试风险最高：<c>.mpg</c> 工程文件可能来自网络，
/// 而 <c>XamlReader</c> 会按 XAML 指令实例化任意 CLR 类型。
/// 一旦这里的白名单被无意放宽，后果是"打开一个文件就能执行任意代码"。</para>
/// </summary>
public class XamlGuardTests
{
    private const string PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Document(string inner) =>
        $"<FlowDocument xmlns=\"{PresentationNs}\" xmlns:x=\"{XamlNs}\">{inner}</FlowDocument>";

    [Fact]
    public void 空内容被拒绝()
    {
        Assert.Throws<InvalidOperationException>(() => XamlGuard.Validate("   ", "测试文件"));
    }

    [Fact]
    public void 非法XML被拒绝()
    {
        Assert.Throws<InvalidOperationException>(() => XamlGuard.Validate("<FlowDocument>", "测试文件"));
    }

    [Fact]
    public void 合法文档通过()
    {
        var xaml = Document("<Paragraph><Run>第一题</Run></Paragraph>");

        Assert.Null(Record.Exception(() => XamlGuard.Validate(xaml, "测试文件")));
    }

    [Theory]
    [InlineData("Page")]
    [InlineData("Window")]
    [InlineData("Frame")]
    [InlineData("WebBrowser")]
    [InlineData("MediaElement")]
    public void 宿主类型元素被拒绝(string elementName)
    {
        // 这些类型一旦能在解析期被创建，就等于给了文件执行任意内容的能力
        var xaml = Document($"<Paragraph></Paragraph>").Replace(
            "</FlowDocument>", $"<{elementName} /></FlowDocument>");

        Assert.Throws<InvalidOperationException>(() => XamlGuard.Validate(xaml, "测试文件"));
    }

    [Fact]
    public void xClass被拒绝()
    {
        var xaml = $"<FlowDocument xmlns=\"{WpfNs()}\" xmlns:x=\"{XamlNs}\" x:Class=\"Evil.Window\">" +
                   "<Paragraph><Run>hi</Run></Paragraph></FlowDocument>";

        Assert.Throws<InvalidOperationException>(() => XamlGuard.Validate(xaml, "测试文件"));
    }

    [Theory]
    [InlineData("{x:Static sys:Environment.OSVersion}")]
    [InlineData("{x:Code}")]
    public void 危险标记扩展被拒绝(string payload)
    {
        var xaml = $"<FlowDocument xmlns=\"{WpfNs()}\" xmlns:x=\"{XamlNs}\">" +
                   $"<Paragraph><Run Tag=\"{payload}\">hi</Run></Paragraph></FlowDocument>";

        Assert.Throws<InvalidOperationException>(() => XamlGuard.Validate(xaml, "测试文件"));
    }

    [Fact]
    public void 引用外部CLR命名空间被拒绝()
    {
        var xaml = $"<FlowDocument xmlns=\"{WpfNs()}\" " +
                   "xmlns:sys=\"clr-namespace:System.Diagnostics;assembly=System.Diagnostics.Process\">" +
                   "<Paragraph><Run>hi</Run></Paragraph></FlowDocument>";

        Assert.Throws<InvalidOperationException>(() => XamlGuard.Validate(xaml, "测试文件"));
    }

    [Fact]
    public void 引用本程序自身命名空间通过()
    {
        // 本程序自己保存的文档会引用这些类型，不能误拒
        var xaml = $"<FlowDocument xmlns=\"{WpfNs()}\" " +
                   "xmlns:geo=\"clr-namespace:MathPaperGenerator.GeometryEditor;assembly=MathPaperGenerator\">" +
                   "<Paragraph><Run>hi</Run></Paragraph></FlowDocument>";

        Assert.Null(Record.Exception(() => XamlGuard.Validate(xaml, "测试文件")));
    }

    [Fact]
    public void 禁止DTD与实体膨胀()
    {
        // XXE / 实体膨胀防护。
        // 注意：XmlResolver 是只写属性（无 get 访问器），无法在此断言，
        // 它由 XamlGuard.CreateSettings 一并置为 null。
        var settings = XamlGuard.CreateSettings();

        Assert.Equal(System.Xml.DtdProcessing.Prohibit, settings.DtdProcessing);
        Assert.Equal(0, settings.MaxCharactersFromEntities);
        Assert.Equal(XamlGuard.MaxXamlChars, settings.MaxCharactersInDocument);
    }

    private static string WpfNs() => PresentationNs;
}
