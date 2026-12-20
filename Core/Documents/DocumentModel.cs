using System.Text.Json.Serialization;

namespace MathPaperGenerator.Documents;

/// <summary>
/// 段落对齐方式（与平台枚举无关的便携表示）。
/// </summary>
public enum DocAlignment
{
    Left,
    Center,
    Right,
    Justify,
}

/// <summary>
/// 内联元素相对基线的对齐（公式常用居中）。
/// </summary>
public enum DocBaselineAlignment
{
    Baseline,
    Center,
    Top,
    Bottom,
}

/// <summary>
/// 字符样式。
///
/// <para>每个字段都可为空："未指定"与"显式设为默认值"是**不同**的语义 ——
/// 段落继承文档默认样式，内联元素继承段落样式。若把"未指定"压成默认值，
/// 加载后再保存会把继承关系固化成硬编码，之后改文档默认字体时旧段落不会跟着变。</para>
/// </summary>
public sealed class TextStyle
{
    public string? FontFamily { get; set; }

    public double? FontSize { get; set; }

    public bool? Bold { get; set; }

    public bool? Italic { get; set; }

    public bool? Underline { get; set; }

    public Core.Color? Foreground { get; set; }

    /// <summary>是否什么都没指定（用于避免在序列化里写空对象）。</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        FontFamily == null && FontSize == null && Bold == null && Italic == null
        && Underline == null && Foreground == null;
}

/// <summary>文档中的节点基类。</summary>
public abstract class DocumentNode
{
}

/// <summary>
/// 块级节点。
///
/// <para><b>多态标注必须标在这一层，不能只标在 <see cref="DocumentNode"/> 上</b>：
/// 属性声明的类型是 <see cref="BlockNode"/>，而 System.Text.Json 只在**该类型自身**上查找
/// 多态元数据 —— 标在更上层会读到"没有无参构造函数"的错误（实测）。
/// 换句话说，多态配置要跟着"属性怎么声明"走。</para>
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ParagraphNode), "p")]
[JsonDerivedType(typeof(ListNode), "list")]
public abstract class BlockNode : DocumentNode
{
}

/// <summary>行内节点（多态标注的理由同 <see cref="BlockNode"/>）。</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RunNode), "run")]
[JsonDerivedType(typeof(SpanNode), "span")]
[JsonDerivedType(typeof(FormulaNode), "formula")]
[JsonDerivedType(typeof(GeoImageNode), "geo")]
[JsonDerivedType(typeof(ImageNode), "image")]
public abstract class InlineNode : DocumentNode
{
}

/// <summary>
/// 段落 —— 文档的**唯一主力块**（文本、标题、题号、提示行都由它承载）。
///
/// <para>刻意不含 <c>LineHeight</c>／<c>TextIndent</c>／段落级 <c>Padding</c>：
/// 实测全项目都没有使用，一并纳入只会让 IR 与两端后端都背上无人使用的分支。</para>
/// </summary>
public sealed class ParagraphNode : BlockNode
{
    public List<InlineNode> Inlines { get; set; } = new();

    public DocAlignment Alignment { get; set; } = DocAlignment.Left;

    /// <summary>段落外边距（用四个 double 而不是平台的 Thickness，保持平台无关）。</summary>
    public double MarginLeft { get; set; }

    public double MarginTop { get; set; }

    public double MarginRight { get; set; }

    public double MarginBottom { get; set; }

    /// <summary>
    /// 本段前分页。
    ///
    /// <para>它是文档里**分页的唯一载体**：插入分页符、几何图独占一页、脚本里的分页指令
    /// 最终都落在这个标记上。打印与 PDF 导出按它断页，因此 IR 必须保留。</para>
    /// </summary>
    public bool PageBreakBefore { get; set; }

    /// <summary>
    /// 段落底边框（"插入水平线"功能就是用段落底边框实现的）。
    ///
    /// <para>它属于**视觉语义**而非装饰细节：当正文里出现一条横线时，
    /// 两端都应画出横线，而不是有的端画边框、有的端忽略。</para>
    /// </summary>
    public bool BottomBorder { get; set; }

    /// <summary>样式覆盖（脚本里的标题/提示行会设置）。</summary>
    public TextStyle? Style { get; set; }
}

/// <summary>列表（项目符号或编号）—— 由编辑器的列表按钮产生，必须保留。</summary>
public sealed class ListNode : BlockNode
{
    public bool Numbered { get; set; }

    public List<ListItemNode> Items { get; set; } = new();
}

/// <summary>列表项：内部可以含多个块。</summary>
public sealed class ListItemNode
{
    public List<BlockNode> Blocks { get; set; } = new();
}

/// <summary>纯文本。</summary>
public sealed class RunNode : InlineNode
{
    public string Text { get; set; } = string.Empty;

    /// <summary>样式覆盖（空表示完全继承）。</summary>
    public TextStyle? Style { get; set; }
}

/// <summary>
/// 样式容器（对应 WPF 的 <c>Span</c>／<c>Bold</c>／<c>Italic</c>／<c>Underline</c>）。
///
/// <para>它们三者本质相同：都是"给一段内联内容套一组样式"。因此 IR 只用
/// <see cref="SpanNode"/> + <see cref="Style"/> 表达，不需要为粗体斜体各设一种节点。</para>
/// </summary>
public sealed class SpanNode : InlineNode
{
    public List<InlineNode> Inlines { get; set; } = new();

    public TextStyle Style { get; set; } = new();
}

/// <summary>
/// 内联的"活内容"（对应 WPF 的 <c>InlineUIContainer</c>）。
///
/// <para>公式与几何图在文档里不是文字，而是要**在两端各自渲染出来的对象**；
/// IR 只携带它们的**源数据**（LaTeX / 几何编辑数据 / 位图字节），
/// 具体渲染由两端的后端负责 —— 这正是"同一份文档、两端各自画出"的关键。</para>
/// </summary>
public abstract class InlineObjectNode : InlineNode
{
    public DocBaselineAlignment BaselineAlignment { get; set; } = DocBaselineAlignment.Baseline;
}

/// <summary>公式（内联 <c>$..$</c> 或独立成行 <c>$$..$$</c>）。</summary>
public sealed class FormulaNode : InlineObjectNode
{
    /// <summary>LaTeX 源码（渲染由两端各自的公式后端完成）。</summary>
    public string Latex { get; set; } = string.Empty;

    /// <summary>是否独立成行的显示模式（决定字号与是否居中）。</summary>
    public bool DisplayMode { get; set; }

    /// <summary>是否处于"显示源码"状态（编辑器里可切换）。</summary>
    public bool ShowCode { get; set; }
}

/// <summary>
/// 几何图（2D／3D 共用同一节点）。
///
/// <para>几何编辑数据本身就是 JSON（且只是普通 POCO），因此这里直接携带字符串，
/// 不必为它再建一层 IR —— 转换只在两端各自的几何编辑器打开时才需要。
/// 这样做的另一个好处：几何数据的新旧字段演化和文档 IR 解耦。</para>
/// </summary>
public sealed class GeoImageNode : InlineObjectNode
{
    public string EditDataJson { get; set; } = string.Empty;

    /// <summary>文档中的显示宽高（用户可拖动缩放）。</summary>
    public double DisplayWidth { get; set; }

    public double DisplayHeight { get; set; }
}

/// <summary>插入的位图。</summary>
public sealed class ImageNode : InlineObjectNode
{
    /// <summary>图片字节（PNG 等自描述格式），避免携带平台相关的图像对象。</summary>
    public byte[]? Data { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }
}

/// <summary>页面与文档级设置。</summary>
public sealed class DocPageSetup
{
    public double PageWidth { get; set; } = 794;      // A4 宽（96dpi）
    public double PageHeight { get; set; } = 1123;

    /// <summary>
    /// 多栏排版时的列宽；<c>null</c> 表示**不限制**（单栏铺满）。
    ///
    /// <para>WPF 用 <c>double.PositiveInfinity</c> 表达"不限制"，但无穷大**不能写进 JSON**
    /// （实测保存时抛 <c>ArgumentException</c>）。更重要的是：那是平台约定，
    /// 不该渗进便携格式 —— 用 <c>null</c> 表达"无限制"才是各端都明确的意思。</para>
    /// </summary>
    public double? ColumnWidth { get; set; }

    public double PaddingLeft { get; set; }
    public double PaddingTop { get; set; }
    public double PaddingRight { get; set; }
    public double PaddingBottom { get; set; }

    public Core.Color? Background { get; set; }
}

/// <summary>
/// 便携文档模型 —— 工程文件（`.mtg` v2）的正文部分。
///
/// <para><b>为什么需要它</b>：桌面版把整个文档序列化成 WPF 的 <c>FlowDocument</c> XAML，
/// 那份 XAML 里含 WPF 控件与画刷，Android 端无法反序列化。IR 之后，文档变成
/// "纯数据 + 平台无关类型"，两端各自渲染，`.mtg` v2 也因此可以跨平台读写。</para>
///
/// <para><b>覆盖范围</b>：只包含**实际用到**的元素（实测清单）：
/// 段落、列表、文本、样式容器、公式、几何图、位图。
/// 表格／节／超链接／软换行等在本项目里既无生产者也无消费者，刻意不纳入 ——
/// 否则两端后端都要为永不出现的东西写分支。</para>
/// </summary>
public sealed class DocumentModel
{
    public List<BlockNode> Blocks { get; set; } = new();

    public DocPageSetup Page { get; set; } = new();

    /// <summary>文档默认字符样式（段落与内联未指定时继承它）。</summary>
    public TextStyle DefaultText { get; set; } = new();

    /// <summary>供诊断与测试：统计各类型节点数量（例如"文档里有几个公式"）。</summary>
    public DocumentStats CountNodes()
    {
        var stats = new DocumentStats();

        foreach (var block in Blocks) CountBlock(block, stats);

        return stats;
    }

    private static void CountBlock(BlockNode block, DocumentStats stats)
    {
        switch (block)
        {
            case ParagraphNode paragraph:
                stats.Paragraphs++;
                foreach (var inline in paragraph.Inlines) CountInline(inline, stats);
                break;

            case ListNode list:
                stats.Lists++;
                foreach (var item in list.Items)
                    foreach (var inner in item.Blocks)
                        CountBlock(inner, stats);
                break;
        }
    }

    private static void CountInline(InlineNode inline, DocumentStats stats)
    {
        switch (inline)
        {
            case RunNode:
                stats.Runs++;
                break;

            case SpanNode span:
                stats.Spans++;
                foreach (var inner in span.Inlines) CountInline(inner, stats);
                break;

            case FormulaNode:
                stats.Formulas++;
                break;

            case GeoImageNode:
                stats.GeoImages++;
                break;

            case ImageNode:
                stats.Images++;
                break;
        }
    }
}

/// <summary>节点计数（诊断与测试用）。</summary>
public sealed class DocumentStats
{
    public int Paragraphs { get; set; }

    public int Lists { get; set; }

    public int Runs { get; set; }

    public int Spans { get; set; }

    public int Formulas { get; set; }

    public int GeoImages { get; set; }

    public int Images { get; set; }

    public override string ToString() =>
        $"段落 {Paragraphs}、列表 {Lists}、文本 {Runs}、样式容器 {Spans}、" +
        $"公式 {Formulas}、几何图 {GeoImages}、图片 {Images}";
}
