using System.Windows.Controls;
using System.Windows.Documents;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// <see cref="DocumentTraversal"/> 的回归测试。
///
/// 重点覆盖两类**历史上真实出错**的场景：
/// <list type="number">
/// <item>表格单元格内、被 <see cref="Span"/> 包裹的容器——旧的 4 份遍历实现里有 3 份会漏掉它们。
/// 后果是导出 PNG 时带着编辑态边框与底色（<c>MainWindow</c> 用的副本缺 <c>Table</c> 分支），
/// 以及位于表格内或被格式包裹的几何图粘贴后双击无法编辑
/// （<c>RichTextBoxEx</c> 用的副本既缺 <c>Table</c> 也不递归 <c>Span</c>）。</item>
/// <item>每个元素**恰好产出一次**——重复产出会让 <c>DocumentRenderScope</c> 把"已经被改写过的值"
/// 记录成原值，还原时永久丢失编辑态装饰。这是一条正确性约束，不是优化。</item>
/// </list>
///
/// 所有测试体都包在 <see cref="Sta.Run"/> 中：<see cref="InlineUIContainer.Child"/> 需要真实控件，
/// 而构造 WPF <c>FrameworkElement</c> 要求 STA 线程。
/// </summary>
public class DocumentTraversalTests
{
    private static InlineUIContainer Container() => new(new Border());

    private static Paragraph ParagraphWith(params Inline[] inlines)
    {
        var paragraph = new Paragraph();
        foreach (var inline in inlines)
            paragraph.Inlines.Add(inline);
        return paragraph;
    }

    private static Table TableWith(Block content)
    {
        var row = new TableRow();
        row.Cells.Add(new TableCell(content));

        var rowGroup = new TableRowGroup();
        rowGroup.Rows.Add(row);

        var table = new Table();
        table.RowGroups.Add(rowGroup);
        return table;
    }

    private static List ListWith(Block content)
    {
        // ListItem 的构造函数只接受 Paragraph，这里用 Blocks.Add 以便塞入任意块
        // （本测试需要构造"列表项 → 节 → 表格"这类深层嵌套）。
        var item = new ListItem();
        item.Blocks.Add(content);

        var list = new List();
        list.ListItems.Add(item);
        return list;
    }

    private static Section SectionWith(params Block[] blocks)
    {
        var section = new Section();
        foreach (var block in blocks)
            section.Blocks.Add(block);
        return section;
    }

    [Fact]
    public void 空文档返回空() => Sta.Run(() =>
    {
        Assert.Empty(DocumentTraversal.EnumerateContainers(new FlowDocument()));
    });

    [Fact]
    public void 顶层段落中的容器能被找到() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var first = Container();
        var second = Container();
        doc.Blocks.Add(ParagraphWith(first));
        doc.Blocks.Add(ParagraphWith(second));

        Assert.Equal(new[] { first, second }, DocumentTraversal.EnumerateContainers(doc));
    });

    [Fact]
    public void 节内的容器能被找到() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var container = Container();
        doc.Blocks.Add(SectionWith(ParagraphWith(container)));

        Assert.Equal(new[] { container }, DocumentTraversal.EnumerateContainers(doc));
    });

    [Fact]
    public void 列表项内的容器能被找到() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var container = Container();
        doc.Blocks.Add(ListWith(ParagraphWith(container)));

        Assert.Equal(new[] { container }, DocumentTraversal.EnumerateContainers(doc));
    });

    /// <summary>回归：旧 MainWindow / RichTextBoxEx 的副本缺 Table 分支，会漏掉这里的容器。</summary>
    [Fact]
    public void 表格单元格内的容器能被找到() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var container = Container();
        doc.Blocks.Add(TableWith(ParagraphWith(container)));

        Assert.Equal(new[] { container }, DocumentTraversal.EnumerateContainers(doc));
    });

    /// <summary>回归：旧的 RichTextBoxEx 副本只看 Paragraph 的直接子项，被 Span 包裹的容器会被漏掉。</summary>
    [Fact]
    public void 被Span包裹的容器能被找到() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var container = Container();

        var span = new Span();
        span.Inlines.Add(container);
        doc.Blocks.Add(ParagraphWith(span));

        Assert.Equal(new[] { container }, DocumentTraversal.EnumerateContainers(doc));
    });

    /// <summary>Figure / Floater 是内联级元素但内部承载块，需要跨内联与块两侧下钻。</summary>
    [Fact]
    public void Figure内的容器能被找到() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var container = Container();

        var figure = new Figure(ParagraphWith(container));
        doc.Blocks.Add(ParagraphWith(figure));

        Assert.Equal(new[] { container }, DocumentTraversal.EnumerateContainers(doc));
    });

    /// <summary>
    /// 回归（不重不漏）：把容器放在"表格里的节里的列表里的 Span 中"，
    /// 若遍历从多个入口重复进入嵌套块，同一个容器会被产出多次。
    /// </summary>
    [Fact]
    public void 深层嵌套时每个容器恰好产出一次() => Sta.Run(() =>
    {
        var doc = new FlowDocument();

        var deep = Container();
        var deepSpan = new Span();
        deepSpan.Inlines.Add(deep);

        doc.Blocks.Add(TableWith(SectionWith(ListWith(ParagraphWith(deepSpan)))));

        var top = Container();
        doc.Blocks.Add(ParagraphWith(top));

        var found = DocumentTraversal.EnumerateContainers(doc).ToList();

        Assert.Equal(2, found.Count);
        Assert.Equal(new[] { deep, top }, found);
    });

    [Fact]
    public void 表格与列表中的块也能被枚举() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var inTable = ParagraphWith(Container());
        var inList = ParagraphWith(Container());
        doc.Blocks.Add(TableWith(inTable));
        doc.Blocks.Add(ListWith(inList));

        var blocks = DocumentTraversal.EnumerateBlocks(doc).ToList();

        // Table / List 本身是块；TableCell / ListItem / TableRowGroup / TableRow 都不是 Block，
        // 因此不出现在结果里。真正要保证的是**它们内部的段落必须出现**——
        // 这是"表格/列表里的公式与几何图能被找到"的前提。
        Assert.Contains(inTable, blocks);
        Assert.Contains(inList, blocks);
        Assert.Contains(blocks, b => b is Table);
        Assert.Contains(blocks, b => b is List);
    });

    [Fact]
    public void 按子项类型过滤() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        var withBorder = Container();
        var withText = new InlineUIContainer(new TextBlock());
        doc.Blocks.Add(ParagraphWith(withBorder, withText));

        var borders = DocumentTraversal.EnumerateContainers<Border>(doc).ToList();
        var texts = DocumentTraversal.EnumerateContainers<TextBlock>(doc).ToList();

        Assert.Equal(new[] { (Border)withBorder.Child }, borders);
        Assert.Equal(new[] { (TextBlock)withText.Child }, texts);
    });

    [Fact]
    public void 深度上限内不抛异常() => Sta.Run(() =>
    {
        // 构造超过 MaxDepth(200) 的嵌套深度，验证遍历会截断而不是栈溢出
        var doc = new FlowDocument();

        Block current = ParagraphWith(Container());
        for (int i = 0; i < 260; i++)
            current = SectionWith(current);
        doc.Blocks.Add(current);

        var blocks = DocumentTraversal.EnumerateBlocks(doc).ToList();

        Assert.NotEmpty(blocks);
        Assert.True(blocks.Count <= 205, $"深度上限未生效，枚举到 {blocks.Count} 个块");
    });
}
