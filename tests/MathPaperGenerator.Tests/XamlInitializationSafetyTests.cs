using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 约束"XAML 初始化期就可能触发的事件处理器必须带就绪守卫"。
///
/// <para><b>为什么需要这条测试</b>：XAML 里给控件写初始值（<c>SelectedIndex="0"</c>、
/// <c>Text="1"</c>、<c>IsChecked="True"</c>）时，赋值会**立即**触发
/// <c>SelectionChanged</c> / <c>TextChanged</c> / <c>Checked</c> —— 而此刻
/// <c>InitializeComponent()</c> 还没返回。XAML 解析器按**文档顺序**逐个赋值具名字段，
/// 因此排在后面的控件此时仍是 <c>null</c>，处理器一碰就抛 NullReferenceException，
/// 表现为"点按钮就崩"。</para>
///
/// <para>它曾真实发生过：3D 编辑器的 <c>CmbPlane</c>（<c>SelectedIndex="0"</c>）在初始化期回调，
/// 访问到仍是 null 的 <c>Canvas</c>。同型地雷还有 4 处，只是排在后面尚未被触发。</para>
///
/// <para>这类缺陷编译器看不见、运行期只在"打开窗口"这一瞬间暴露，因此用一条源码级不变量来守：
/// 凡是初始化期可触发的事件处理器，其方法体内必须出现就绪守卫标志。</para>
/// </summary>
public class XamlInitializationSafetyTests
{
    /// <summary>
    /// 初始化期就可能触发的事件。
    /// <c>Click</c> 刻意不在其中：它只在用户操作时触发，初始化期间不会回调。
    /// </summary>
    private static readonly string[] InitializationTimeEvents =
    {
        "TextChanged", "SelectionChanged", "Checked", "Unchecked", "ValueChanged",
    };

    /// <summary>就绪守卫的标志（各窗口构造函数在 InitializeComponent 之后置为 true）。</summary>
    private const string ReadyFlag = "_uiReady";

    [Theory]
    [InlineData("GeometryEditor3D/GeometryEditor3DWindow.xaml")]
    [InlineData("GeometryEditor3D/ScriptImportWindow3D.xaml")]
    public void 初始化期可触发的事件处理器必须带就绪守卫(string relativeXamlPath)
    {
        var xamlPath = Path.Combine(RepositoryRoot(), relativeXamlPath.Replace('/', Path.DirectorySeparatorChar));
        var codePath = xamlPath + ".cs";

        Assert.True(File.Exists(xamlPath), $"找不到 XAML：{xamlPath}");
        Assert.True(File.Exists(codePath), $"找不到代码隐藏文件：{codePath}");

        var xaml = File.ReadAllText(xamlPath);
        var code = File.ReadAllText(codePath);

        var handlers = ExtractInitializationTimeHandlers(xaml);

        Assert.True(handlers.Count > 0,
            $"{relativeXamlPath} 没有解析到初始化期事件处理器 —— 提取逻辑可能已经失效，请检查本测试");

        var missing = new List<string>();

        foreach (var handler in handlers)
        {
            var body = TryExtractMethodBody(code, handler);

            if (body == null)
            {
                missing.Add($"{handler}：在代码隐藏文件中找不到该方法");
                continue;
            }

            if (!body.Contains(ReadyFlag, StringComparison.Ordinal))
                missing.Add($"{handler}：缺少 {ReadyFlag} 守卫");
        }

        Assert.True(missing.Count == 0,
            $"{relativeXamlPath} 中存在初始化期可触发但未加就绪守卫的处理器：\n  "
            + string.Join("\n  ", missing)
            + "\n\n修复方式：在处理器开头加 `if (!_uiReady) return;`（理由见本测试的文档注释）。");
    }

    /// <summary>从 XAML 中提取所有"初始化期可触发"的事件处理器名。</summary>
    private static List<string> ExtractInitializationTimeHandlers(string xaml)
    {
        var result = new List<string>();

        foreach (var eventName in InitializationTimeEvents)
        {
            // 形如 TextChanged="SnapStep_Changed"
            var pattern = $@"\b{eventName}\s*=\s*""([A-Za-z_][A-Za-z0-9_]*)""";

            foreach (Match match in Regex.Matches(xaml, pattern))
            {
                var handler = match.Groups[1].Value;

                if (!result.Contains(handler))
                    result.Add(handler);
            }
        }

        return result;
    }

    /// <summary>
    /// 取出方法的完整方法体。找不到方法返回 null。
    ///
    /// <para>按"声明行 → 下一个 4 空格缩进的右花括号"截取：本工程的方法都写在类型内部，
    /// 缩进固定为 4 空格，因此这个界标是可靠的。</para>
    /// </summary>
    private static string? TryExtractMethodBody(string code, string methodName)
    {
        var declaration = Regex.Match(code,
            $@"(?:private|public|protected|internal)[^\n]*\b{Regex.Escape(methodName)}\s*\(");

        if (!declaration.Success) return null;

        var start = declaration.Index;
        var closing = code.IndexOf("\n    }", start, StringComparison.Ordinal);

        return closing < 0 ? code[start..] : code[start..closing];
    }

    /// <summary>
    /// 仓库根目录。
    ///
    /// <para>用 <see cref="CallerFilePathAttribute"/> 拿到本文件的编译期路径再上溯三层
    /// （<c>tests/MathPaperGenerator.Tests/文件.cs</c> → 仓库根），
    /// 比"从程序集位置往上数目录"更稳，也不依赖测试运行时的当前目录。</para>
    /// </summary>
    private static string RepositoryRoot([CallerFilePath] string thisFile = "")
    {
        var directory = Path.GetDirectoryName(thisFile);

        Assert.False(string.IsNullOrEmpty(directory), "无法确定测试源文件所在目录");

        // tests/MathPaperGenerator.Tests → tests → 仓库根
        return Path.GetFullPath(Path.Combine(directory!, "..", ".."));
    }
}
