using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using MathPaperGenerator.Documents;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 文档 IR 与 WPF 文档之间的双向转换。
///
/// <para>这些用例守的是**"换平台后文档内容不丢、不变样"**这件事：
/// 工程文件从 WPF XAML 改为 IR 之后，任何一处漏映射都会表现为
/// "某类内容在手机端消失"或"两端排版不一致"，而那种问题在桌面端看是正常的。</para>
/// </summary>
public class DocumentIrConverterTests
{
    /// <summary>段落与文本往返：结构、文字、对齐都要保住。</summary>
    [Fact]
    public void 段落与文本往返() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph(new Run("第一段")) { TextAlignment = TextAlignment.Center });

        var ir = DocumentIrConverter.ToIr(doc);

        Assert.True(ir.IsLossless, string.Join("、", ir.Warnings));

        var paragraph = Assert.IsType<ParagraphNode>(Assert.Single(ir.Document.Blocks));
        Assert.Equal(DocAlignment.Center, paragraph.Alignment);
        Assert.Equal("第一段", Assert.IsType<RunNode>(Assert.Single(paragraph.Inlines)).Text);

        var back = DocumentIrConverter.ToFlowDocument(ir.Document);
        var backParagraph = Assert.IsType<Paragraph>(Assert.Single(back.Blocks.ToList()));
        Assert.Equal(TextAlignment.Center, backParagraph.TextAlignment);
        Assert.Equal("第一段", ((Run)backParagraph.Inlines.FirstInline!).Text);
    });

    /// <summary>
    /// <b>只采集"本地设置"的样式</b>。
    ///
    /// <para>这是最容易做错、也最难被发现的一条：WPF 读取属性会沿元素树继承，
    /// 若把继承值当成"显式样式"写进 IR，每个文本都会带上一整套字体字号 ——
    /// 于是以后改文档默认字体，旧内容不会跟着变（继承关系被固化成了硬编码）。
    /// 这里断言"文档默认字号不落到段落上"。</para>
    /// </summary>
    [Fact]
    public void 继承的样式不被固化() => Sta.Run(() =>
    {
        var doc = new FlowDocument { FontSize = 20 };
        doc.Blocks.Add(new Paragraph(new Run("正文")));

        var ir = DocumentIrConverter.ToIr(doc);
        var paragraph = (ParagraphNode)ir.Document.Blocks[0];

        Assert.Equal(20, ir.Document.DefaultText.FontSize);
        Assert.Null(paragraph.Style);                       // 段落本身没设过样式
        Assert.Null(((RunNode)paragraph.Inlines[0]).Style); // 文本也没有
    });

    /// <summary>显式设置的样式必须被采集并还原。</summary>
    [Fact]
    public void 显式样式往返() => Sta.Run(() =>
    {
        var run = new Run("标题") { FontSize = 18, FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic };
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph(run));

        var ir = DocumentIrConverter.ToIr(doc);
        var node = (RunNode)((ParagraphNode)ir.Document.Blocks[0]).Inlines[0];

        Assert.NotNull(node.Style);
        Assert.Equal(18, node.Style!.FontSize);
        Assert.True(node.Style.Bold);
        Assert.True(node.Style.Italic);

        var back = DocumentIrConverter.ToFlowDocument(ir.Document);
        var backRun = (Run)((Paragraph)back.Blocks.FirstBlock!).Inlines.FirstInline!;

        Assert.Equal(18, backRun.FontSize);
        Assert.Equal(FontWeights.Bold, backRun.FontWeight);
        Assert.Equal(FontStyles.Italic, backRun.FontStyle);
    });

    /// <summary>分页标记与水平线（段落底边框）必须保留 —— 它们影响打印与 PDF 的分页结果。</summary>
    [Fact]
    public void 分页标记与水平线保留() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph(new Run("第一页")) { BreakPageBefore = true });
        doc.Blocks.Add(new Paragraph { BorderThickness = new Thickness(0, 0, 0, 1) });

        var ir = DocumentIrConverter.ToIr(doc);

        Assert.True(((ParagraphNode)ir.Document.Blocks[0]).PageBreakBefore);
        Assert.True(((ParagraphNode)ir.Document.Blocks[1]).BottomBorder);

        var back = DocumentIrConverter.ToFlowDocument(ir.Document);
        var blocks = back.Blocks.ToList();

        Assert.True(((Paragraph)blocks[0]).BreakPageBefore);
        Assert.Equal(1, ((Paragraph)blocks[1]).BorderThickness.Bottom);
    });

    /// <summary>加粗/斜体等"样式容器"要转成 Span 并保留内部内容。</summary>
    [Fact]
    public void 样式容器往返() => Sta.Run(() =>
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph(new Bold(new Run("重点"))));

        var ir = DocumentIrConverter.ToIr(doc);
        var span = Assert.IsType<SpanNode>(((ParagraphNode)ir.Document.Blocks[0]).Inlines[0]);

        Assert.True(span.Style.Bold);
        Assert.Equal("重点", Assert.IsType<RunNode>(Assert.Single(span.Inlines)).Text);
    });

    /// <summary>列表（项目符号/编号）要保留类型与条目。</summary>
    [Fact]
    public void 列表往返() => Sta.Run(() =>
    {
        var list = new List { MarkerStyle = TextMarkerStyle.Decimal };
        var item = new ListItem(new Paragraph(new Run("第一条")));
        list.ListItems.Add(item);

        var doc = new FlowDocument();
        doc.Blocks.Add(list);

        var ir = DocumentIrConverter.ToIr(doc);
        var node = Assert.IsType<ListNode>(Assert.Single(ir.Document.Blocks));

        Assert.True(node.Numbered);
        Assert.Equal("第一条", ((RunNode)((ParagraphNode)node.Items[0].Blocks[0]).Inlines[0]).Text);
    });

    /// <summary>
    /// 公式节点携带 LaTeX 与显示模式，并在写回时重建为公式控件。
    ///
    /// <para>IR 里**不存位图**：位图是各端自己的渲染产物（桌面用 WpfMath、手机用 AvaloniaMath），
    /// 存下来反而会锁死在一个平台的渲染结果上。</para>
    /// </summary>
    [Fact]
    public void 公式节点往返() => Sta.Run(() =>
    {
        var ir = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new FormulaNode { Latex = @"x=\frac{1}{2}", DisplayMode = true });
        ir.Blocks.Add(paragraph);

        var doc = DocumentIrConverter.ToFlowDocument(ir);
        var container = (InlineUIContainer)((Paragraph)doc.Blocks.FirstBlock!).Inlines.FirstInline!;
        var formula = Assert.IsType<MathPaperGenerator.Editor.FormulaInlineControl>(container.Child);

        Assert.Equal(@"x=\frac{1}{2}", formula.Latex);
        Assert.True(formula.IsDisplayMode);

        // 再读回来应当与原 IR 一致
        var back = DocumentIrConverter.ToIr(doc);
        var node = Assert.IsType<FormulaNode>(((ParagraphNode)back.Document.Blocks[0]).Inlines[0]);

        Assert.Equal(@"x=\frac{1}{2}", node.Latex);
        Assert.True(node.DisplayMode);
    });

    /// <summary>几何图携带的编辑数据 JSON 必须原样保留（它是几何图能否重新编辑的关键）。</summary>
    [Fact]
    public void 几何图编辑数据保留() => Sta.Run(() =>
    {
        const string json = "{\"Dimension\":\"2D\"}";

        var ir = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new GeoImageNode { EditDataJson = json, DisplayWidth = 320, DisplayHeight = 200 });
        ir.Blocks.Add(paragraph);

        var doc = DocumentIrConverter.ToFlowDocument(ir);
        var container = (InlineUIContainer)((Paragraph)doc.Blocks.FirstBlock!).Inlines.FirstInline!;
        var geo = Assert.IsType<MathPaperGenerator.Editor.GeoImageContainer>(container.Child);

        var back = DocumentIrConverter.ToIr(doc);
        var node = Assert.IsType<GeoImageNode>(((ParagraphNode)back.Document.Blocks[0]).Inlines[0]);

        Assert.Equal(json, node.EditDataJson);
        Assert.True(geo.Width > 0);
    });

    /// <summary>
    /// <b>不支持的元素必须被报告，不能静默丢弃。</b>
    ///
    /// <para>IR 不表达表格是**有意的**（本项目没有生产者，只可能来自外部粘贴），
    /// 但"粘贴进来的表格在保存后消失且没有任何提示"是不可接受的 ——
    /// 因此转换结果必须带出告警，由调用方提示用户。</para>
    /// </summary>
    [Fact]
    public void 不支持的元素会被报告() => Sta.Run(() =>
    {
        var table = new Table();
        table.RowGroups.Add(new TableRowGroup());
        table.RowGroups[0].Rows.Add(new TableRow());
        table.RowGroups[0].Rows[0].Cells.Add(new TableCell(new Paragraph(new Run("格子"))));

        var doc = new FlowDocument();
        doc.Blocks.Add(table);

        var ir = DocumentIrConverter.ToIr(doc);

        Assert.False(ir.IsLossless);
        Assert.Contains(ir.Warnings, w => w.Contains("Table"));
        Assert.Empty(ir.Document.Blocks);
    });

    /// <summary>页面设置要往返（它决定打印与 PDF 的纸张尺寸）。</summary>
    [Fact]
    public void 页面设置往返() => Sta.Run(() =>
    {
        var doc = new FlowDocument
        {
            PageWidth = 900,
            PageHeight = 1200,
            PagePadding = new Thickness(10, 20, 30, 40),
        };

        var ir = DocumentIrConverter.ToIr(doc);

        Assert.Equal(900, ir.Document.Page.PageWidth);
        Assert.Equal(20, ir.Document.Page.PaddingTop);

        var back = DocumentIrConverter.ToFlowDocument(ir.Document);

        Assert.Equal(900, back.PageWidth);
        Assert.Equal(1200, back.PageHeight);
        Assert.Equal(10, back.PagePadding.Left);
        Assert.Equal(40, back.PagePadding.Bottom);
    });

    /// <summary>节点计数（诊断接口）要能反映文档内容。</summary>
    [Fact]
    public void 节点计数反映文档内容() => Sta.Run(() =>
    {
        var ir = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "a" });
        paragraph.Inlines.Add(new FormulaNode { Latex = "x" });
        ir.Blocks.Add(paragraph);

        var stats = ir.CountNodes();

        Assert.Equal(1, stats.Paragraphs);
        Assert.Equal(1, stats.Runs);
        Assert.Equal(1, stats.Formulas);
    });
}
