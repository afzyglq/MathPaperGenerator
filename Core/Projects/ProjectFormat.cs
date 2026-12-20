using System.IO.Compression;

namespace MathPaperGenerator.Projects;

/// <summary>
/// 工程文件（<c>.mtg</c>）的格式定义与版本判定。
///
/// <para><b>两个版本并存</b>：</para>
/// <list type="bullet">
/// <item><description><b>v1</b>：ZIP 内含 <c>document.xaml</c> —— WPF <c>FlowDocument</c> 的 XAML 转储。
/// 它含 WPF 控件与画刷，**只有桌面端能读**（需要 <c>XamlReader</c>）。</description></item>
/// <item><description><b>v2</b>：ZIP 内含 <c>document.json</c> —— 便携文档 IR（纯数据）。
/// 两端都能读写，几何数据就嵌在 IR 节点里，不再需要旁路索引。</description></item>
/// </list>
///
/// <para><b>为什么 v1 的读取不能进内核</b>：解析 WPF 的文档 XAML 必须用 <c>XamlReader</c>，
/// 那是桌面端独有的能力。因此旧工程由**桌面端打开时迁移**为 v2，
/// 迁移后手机端才能打开 —— 这是"手机端能打开桌面旧文件"的真实前提，
/// 而不是凭空假设旧文件天然可读。</para>
/// </summary>
public static class ProjectFormat
{
    /// <summary>当前版本的 ZIP 条目名。</summary>
    public const string DocumentEntryV2 = "document.json";

    /// <summary>v1 的文档条目名（仅桌面端可解析）。</summary>
    public const string DocumentEntryV1 = "document.xaml";

    /// <summary>v1 的几何数据索引条目名。</summary>
    public const string GeometryIndexEntryV1 = "geometry.json";

    /// <summary>版本清单条目名（v2 起使用）。</summary>
    public const string ManifestEntry = "manifest.json";

    /// <summary>工程文件扩展名（**全项目唯一定义处**）。</summary>
    public const string ProjectExtension = ".mtg";

    /// <summary>
    /// 历史扩展名。
    ///
    /// <para><b>必须继续支持打开</b>：改用 <c>.mtg</c> 之前保存的工程全是这个后缀，
    /// 不认它等于让用户的老文件直接打不开。只用于**打开**，不再用于保存。</para>
    /// </summary>
    public const string LegacyProjectExtension = ".mpg";

    /// <summary>工程格式版本。</summary>
    public enum Version
    {
        /// <summary>无法识别（不是本程序的工程文件，或条目缺失）。</summary>
        Unknown = 0,

        /// <summary>WPF 文档 XAML（仅桌面端可读）。</summary>
        V1 = 1,

        /// <summary>便携文档 IR（两端可读）。</summary>
        V2 = 2,
    }

    /// <summary>
    /// 判定工程文件的版本（**只看 ZIP 条目名，不解析内容**）。
    ///
    /// <para>判定必须廉价且不抛异常：它会在"用户选中了一个可能损坏的文件"时被调用，
    /// 那时需要的是给出可读的错误，而不是在解析中途炸掉。</para>
    /// </summary>
    public static Version Detect(ZipArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);

        if (archive.GetEntry(DocumentEntryV2) != null) return Version.V2;
        if (archive.GetEntry(DocumentEntryV1) != null) return Version.V1;

        return Version.Unknown;
    }

    /// <summary>判断路径是否为本程序可打开的工程文件（含历史扩展名）。</summary>
    public static bool IsProjectPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        return path.EndsWith(ProjectExtension, StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(LegacyProjectExtension, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>版本清单（v2 起写入，便于将来诊断"这个文件是谁写的"）。</summary>
public sealed class ProjectManifest
{
    /// <summary>格式版本号。</summary>
    public int Version { get; set; } = 2;

    /// <summary>写出该文件的程序版本（诊断用，不参与兼容判断）。</summary>
    public string? AppVersion { get; set; }

    /// <summary>写出时间（UTC，诊断用）。</summary>
    public DateTimeOffset? SavedAtUtc { get; set; }
}
