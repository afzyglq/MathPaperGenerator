using System.Collections.Generic;
using System.Windows.Documents;

namespace MathPaperGenerator.Services;

/// <summary>
/// <see cref="FlowDocument"/> 遍历的唯一实现。
///
/// <para><b>为什么需要它</b>：此前项目里散落着 4 份"递归遍历文档找元素"的副本，且已经分叉——
/// 两份能进入 <see cref="Table"/> 单元格，两份不能；内联侧有的递归 <see cref="Span"/>，有的不递归。
/// 分叉导致的后果是"同一份文档在不同功能里被看到的内容不一致"：</para>
/// <list type="bullet">
/// <item>导出 PNG 时摘不掉位于表格内的公式/几何图的编辑态底色与边框（用的是缺 Table 的副本）；</item>
/// <item>位于表格内或被 <see cref="Span"/> 包裹的几何图，粘贴后编辑事件不会被重新挂接，
/// 表现为双击无法进入编辑（用的是缺 Table、且不递归 Span 的副本）。</item>
/// </list>
///
/// <para><b>覆盖范围</b>：块级 <see cref="Paragraph"/> / <see cref="Section"/> / <see cref="List"/> /
/// <see cref="Table"/>；内联级 <see cref="InlineUIContainer"/> / <see cref="Span"/>（含 <c>Hyperlink</c>）/
/// <see cref="AnchoredBlock"/>（<c>Figure</c>、<c>Floater</c>，它们内部还能再嵌块）。
/// 即"四份旧实现的超集"，因此替换后各调用点能看到的内容只多不少。</para>
///
/// <para><b>不重不漏</b>：遍历从 <see cref="FlowDocument.Blocks"/> 的顶层块开始，由
/// <see cref="EnumerateInlinesInBlock"/> 负责向下递归，因此每个元素恰好产出一次。
/// 这一点是硬要求而不是优化——<c>DocumentRenderScope</c> 会"先记录原值再改写"，
/// 一旦同一元素被处理两次，它记录的"原值"就是已被改写过的值，还原时编辑态装饰会被永久丢失。</para>
///
/// <para><b>为什么用结构递归而不是 TextPointer 线性扫描</b>：后者要对文档中每个字符位置调用
/// <see cref="TextPointer.GetNextContextPosition"/>，开销随文本长度线性放大，
/// 而粘贴与加载工程都属于热路径；结构递归只遍历实际存在的节点。</para>
/// </summary>
internal static class DocumentTraversal
{
    /// <summary>
    /// 嵌套深度上限。真实文档的块嵌套只有两三层，这里只为防御"外部粘贴进来的
    /// 极端嵌套 XAML"导致栈溢出（与项目中既有的深递归护栏思路一致）。
    /// </summary>
    private const int MaxDepth = 200;

    /// <summary>按文档顺序深度优先枚举全部块（含表格单元格、列表项、节与图形块内部的块）。</summary>
    public static IEnumerable<Block> EnumerateBlocks(FlowDocument doc)
    {
        if (doc == null) yield break;

        foreach (var block in doc.Blocks)
        {
            foreach (var item in EnumerateBlocksCore(block, 0))
                yield return item;
        }
    }

    /// <summary>
    /// 按文档顺序枚举全部 <see cref="InlineUIContainer"/>。
    /// 内联公式（<c>FormulaInlineControl</c>）与几何图（<c>GeoImageContainer</c>）都承载于它。
    /// </summary>
    public static IEnumerable<InlineUIContainer> EnumerateContainers(FlowDocument doc)
    {
        foreach (var inline in EnumerateInlines(doc))
        {
            if (inline is InlineUIContainer container)
                yield return container;
        }
    }

    /// <summary>
    /// 按文档顺序枚举承载了指定类型子项的容器内容，例如
    /// <c>EnumerateContainers&lt;GeoImageContainer&gt;(doc)</c>。
    /// </summary>
    /// <remarks>
    /// 结果已"不重不漏"，这里的按引用去重只是额外保险：调用方（保存工程、重连事件）
    /// 都不希望拿到重复项。这些控件类型未重写 <c>Equals</c>/<c>GetHashCode</c>，故默认比较器即引用比较。
    /// </remarks>
    public static IEnumerable<T> EnumerateContainers<T>(FlowDocument doc) where T : class
    {
        var seen = new HashSet<T>();

        foreach (var container in EnumerateContainers(doc))
        {
            if (container.Child is T typed && seen.Add(typed))
                yield return typed;
        }
    }

    /// <summary>枚举文档中全部内联元素。</summary>
    private static IEnumerable<Inline> EnumerateInlines(FlowDocument doc)
    {
        // 只从顶层块进入：后代块由 EnumerateInlinesInBlock 自行向下递归。
        // 若这里改成遍历 EnumerateBlocks(doc)，嵌套块会被进入两次，导致容器重复产出。
        foreach (var block in doc.Blocks)
        {
            foreach (var inline in EnumerateInlinesInBlock(block))
                yield return inline;
        }
    }

    /// <summary>枚举一个块内部（含其全部后代块）的内联元素。</summary>
    private static IEnumerable<Inline> EnumerateInlinesInBlock(Block block)
    {
        if (block is Paragraph paragraph)
        {
            foreach (var inline in EnumerateInlines(paragraph.Inlines))
                yield return inline;
        }

        // 复用 GetChildBlocks，"子块在哪"这件事只定义一处
        foreach (var child in GetChildBlocks(block))
        {
            foreach (var inline in EnumerateInlinesInBlock(child))
                yield return inline;
        }
    }

    private static IEnumerable<Inline> EnumerateInlines(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            yield return inline;

            if (inline is Span span)
            {
                // Span（含 Hyperlink 等派生类型）内部还可以再嵌 InlineUIContainer，
                // 必须递归，否则被格式包裹的公式/几何图会被漏掉。
                foreach (var child in EnumerateInlines(span.Inlines))
                    yield return child;
            }
            else if (inline is AnchoredBlock anchored)
            {
                // Figure / Floater：内联级元素，但内部承载的是块（可能再嵌套表格、列表等），
                // 因此借用块侧递归下钻。
                foreach (var child in anchored.Blocks)
                {
                    foreach (var nested in EnumerateInlinesInBlock(child))
                        yield return nested;
                }
            }
        }
    }

    private static IEnumerable<Block> EnumerateBlocksCore(Block block, int depth)
    {
        yield return block;

        if (depth >= MaxDepth) yield break;

        foreach (var child in GetChildBlocks(block))
        {
            foreach (var item in EnumerateBlocksCore(child, depth + 1))
                yield return item;
        }
    }

    /// <summary>
    /// 取出一个块直接包含的子块。
    ///
    /// 层级说明：<c>TableRowGroup</c> / <c>TableRow</c> / <c>TableCell</c> / <c>ListItem</c>
    /// **都不是 <see cref="Block"/>**（编译器可验证），所以这里直接下钻到它们内部的块，
    /// 结果就是 Table → 单元格内的块、List → 列表项内的块，中间容器不出现在枚举结果中。
    /// <see cref="BlockUIContainer"/> 的子项是 UIElement，故不在此列。
    /// </summary>
    private static IEnumerable<Block> GetChildBlocks(Block block)
    {
        switch (block)
        {
            case Section section:
                foreach (var child in section.Blocks)
                    yield return child;
                break;

            case List list:
                foreach (var item in list.ListItems)
                    foreach (var child in item.Blocks)
                        yield return child;
                break;

            case Table table:
                foreach (var rowGroup in table.RowGroups)
                    foreach (var row in rowGroup.Rows)
                        foreach (var cell in row.Cells)
                            foreach (var child in cell.Blocks)
                                yield return child;
                break;
        }
    }
}
