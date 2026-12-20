using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace MathPaperGenerator.Services;

/// <summary>
/// 加载不可信 XAML 前的静态安全校验器。
///
/// 背景：工程文件（.mpg）与 XAML 文档可能来自网络，而 WPF 的 XamlReader 会
/// **按 XAML 指令实例化任意 CLR 类型**，并支持 ObjectDataProvider / x:Static 等
/// 可触发静态成员调用与任意对象构造的构造，属于典型的反序列化代码执行入口。
///
/// 本校验器在解析前拒绝以下内容：
///  1. 引用本程序以外命名空间 / 程序集的 xmlns 声明（阻止实例化外部类型）；
///  2. x:Class（阻止绑定到已设计类）；
///  3. ObjectDataProvider、x:Static 等可用于方法调用/静态成员访问的构造；
///  4. 若干在试卷文档中不可能出现的宿主类型元素（Window/Page/Frame/WebBrowser 等）；
///  5. 超长 XAML（防止解析期内存耗尽）。
///
/// 同时提供禁用了 DTD 与外部解析器的 <see cref="XmlReaderSettings"/>，
/// 以避免 XXE 与实体膨胀攻击。
/// </summary>
internal static class XamlGuard
{
    /// <summary>单个 XAML 文本允许的最大字符数（约 32M 字符）。</summary>
    public const int MaxXamlChars = 32 * 1024 * 1024;

    /// <summary>允许被引用的 CLR 命名空间前缀（仅本程序自有类型）。</summary>
    private const string AllowedNamespacePrefix = "MathPaperGenerator";

    /// <summary>允许被引用的程序集名（本程序自身）。</summary>
    private const string AllowedAssemblyName = "MathPaperGenerator";

    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>
    /// 明确禁止的元素（按本地名匹配，忽略大小写）。
    /// 这些类型不可能出现在本程序保存的试卷文档中，但可被用于构造攻击链。
    /// </summary>
    private static readonly HashSet<string> BlockedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        // 可用于调用任意静态方法/构造任意对象
        "ObjectDataProvider",
        "ObjectDataProviderBase",
        "XData",
        "Code",
        // 宿主类型：一旦能在解析期创建窗口/浏览器控件，可直接执行任意内容
        "Window",
        "Application",
        "Page",
        "Frame",
        "WebBrowser",
        "MediaElement",
        "ScriptObject",
    };

    /// <summary>禁止的标记扩展前缀（不可出现在本程序保存的文档中）。</summary>
    private static readonly string[] BlockedMarkupExtensions = { "{x:Static", "{x:Code" };

    /// <summary>
    /// 校验 XAML 文本是否可安全交给 XamlReader 解析；不通过则抛出
    /// <see cref="InvalidOperationException"/>（消息面向用户）。
    /// </summary>
    /// <param name="xaml">待校验的 XAML 文本</param>
    /// <param name="context">用于错误提示的上下文名称（如"工程文件中的文档 XAML"）</param>
    public static void Validate(string xaml, string context)
    {
        if (string.IsNullOrWhiteSpace(xaml))
            throw new InvalidOperationException($"{context}内容为空，无法加载");

        if (xaml.Length > MaxXamlChars)
            throw new InvalidOperationException(
                $"{context}过大（{xaml.Length} 字符，上限 {MaxXamlChars}），已拒绝加载以避免耗尽内存");

        XDocument doc;
        try
        {
            using var sr = new StringReader(xaml);
            using var reader = XmlReader.Create(sr, CreateSettings());
            doc = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException($"{context}不是合法的 XML：{ex.Message}", ex);
        }

        foreach (var el in doc.Descendants())
        {
            if (BlockedElements.Contains(el.Name.LocalName))
                throw new InvalidOperationException(
                    $"出于安全考虑，{context}中不允许出现 <{el.Name.LocalName}> 元素，已拒绝加载");

            foreach (var attr in el.Attributes())
            {
                if (attr.Name == XamlNs + "Class")
                    throw new InvalidOperationException(
                        $"出于安全考虑，{context}中不允许使用 x:Class，已拒绝加载");

                var value = attr.Value;
                if (string.IsNullOrEmpty(value)) continue;

                // 只有 xmlns / xmlns:xxx 声明中才会合法出现 clr-namespace:，
                // 因此仅检查命名空间声明，避免把用户正文中出现的同名字符串误判为攻击。
                if (attr.IsNamespaceDeclaration &&
                    value.Contains("clr-namespace:", StringComparison.Ordinal))
                {
                    EnsureNamespaceAllowed(value, context);
                }

                foreach (var ext in BlockedMarkupExtensions)
                {
                    if (value.StartsWith(ext, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            $"出于安全考虑，{context}中不允许使用 {ext.TrimStart('{')} 标记扩展，已拒绝加载");
                }
            }
        }
    }

    /// <summary>校验 xmlns 声明中的 CLR 命名空间/程序集是否属于本程序。</summary>
    private static void EnsureNamespaceAllowed(string nsDeclaration, string context)
    {
        int idx = nsDeclaration.IndexOf("clr-namespace:", StringComparison.Ordinal);
        var rest = nsDeclaration[(idx + "clr-namespace:".Length)..];
        var parts = rest.Split(';');

        var clrNamespace = parts[0].Trim();
        string assembly = "";
        for (int i = 1; i < parts.Length; i++)
        {
            var kv = parts[i].Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim().Equals("assembly", StringComparison.OrdinalIgnoreCase))
                assembly = kv[1].Trim();
        }

        if (!clrNamespace.StartsWith(AllowedNamespacePrefix, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"出于安全考虑，{context}不允许引用外部命名空间（{clrNamespace}），已拒绝加载");

        if (assembly.Length > 0)
        {
            // 程序集可能带版本/公钥后缀（如 "MathPaperGenerator, Version=1.0.0.0"），
            // 只比较简单名称部分，避免误拒本程序自己生成的文件。
            var simpleName = assembly.Split(',')[0].Trim();
            if (simpleName.Length > 0 &&
                !simpleName.Equals(AllowedAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"出于安全考虑，{context}不允许引用外部程序集（{assembly}），已拒绝加载");
            }
        }
    }

    /// <summary>
    /// 创建安全的 XML 读取设置：禁用 DTD、禁用外部解析、限制文档大小，
    /// 用于后续交给 XamlReader.Load 解析。
    /// </summary>
    public static XmlReaderSettings CreateSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxXamlChars,
        MaxCharactersFromEntities = 0,
        IgnoreComments = false,
        IgnoreWhitespace = false,
    };
}
