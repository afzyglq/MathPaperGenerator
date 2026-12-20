using MathPaperGenerator.Documents;

namespace MathPaperGenerator.Projects;

/// <summary>
/// 一个工程文件的**全部内容**（便携表示）。
///
/// <para>它是两端读写工程的统一载体：桌面端从 <c>FlowDocument</c> 转换而来，
/// 也可写回 <c>FlowDocument</c>；手机端直接按 IR 渲染。</para>
///
/// <para><b>几何数据不再单独存放</b>：v1 把几何编辑数据放在旁路的
/// <c>geometry.json</c> + <c>geo/i.json</c> 里，靠**出现顺序**与文档中的
/// <c>GeoImageContainer</c> 逐项配对 —— 一旦两端遍历顺序不一致，几何图就会与文档错位
/// （原实现为此专门写了注释与测试来守护顺序）。v2 把 JSON 放进对应的
/// <see cref="GeoImageNode"/> 节点内部，顺序问题从根上消失。</para>
/// </summary>
public sealed class ProjectDocument
{
    /// <summary>正文（便携文档 IR）。</summary>
    public DocumentModel Document { get; set; } = new();

    /// <summary>格式版本（读入时记录，便于判断是否需要迁移）。</summary>
    public ProjectFormat.Version SourceVersion { get; set; } = ProjectFormat.Version.V2;

    /// <summary>版本清单（写 v2 时使用）。</summary>
    public ProjectManifest Manifest { get; set; } = new();

    /// <summary>
    /// 读入时的诊断信息（如 v1 迁移中被跳过的元素）。
    /// 由调用方决定是否提示用户 —— <b>不静默丢弃</b>是本项目的一贯要求。
    /// </summary>
    public List<string> ImportWarnings { get; } = new();
}
