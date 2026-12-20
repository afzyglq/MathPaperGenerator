using System.Text.Json;
using MathPaperGenerator.Documents;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 「文档脚本 → 便携文档 IR」解析器的回归用例。
///
/// <para>这是手机端 AI 出题的**落地环节** ✓：模型输出脚本 → 提取 → 解析成 IR → 预览/插入。
/// 一旦解析出错，用户看到的是"AI 生成的内容不对/少了东西" ✗ —— 所以逐条钉住 ✓</para>
/// </summary>
public class DocScriptIrParserTests
{
    private static ParagraphNode Paragraph(DocumentModel document, int index) =>
        Assert.IsType<ParagraphNode>(document.Blocks[index]);

    [Fact]
    public void 空脚本_产出空文档且无告警()
    {
        var result = DocScriptIrParser.Parse("");

        Assert.Empty(result.Document.Blocks);
        Assert.False(result.HasWarnings);
    }

    [Fact]
    public void 注释被跳过()
    {
        var result = DocScriptIrParser.Parse("// 这是注释\n@1 第一题");

        Assert.Single(result.Document.Blocks);
        Assert.Equal("1. 第一题", DocumentEditor.GetPlainText(Paragraph(result.Document, 0)));
    }

    [Fact]
    public void 一级标题居中加粗_二级标题左对齐()
    {
        var result = DocScriptIrParser.Parse("# 第一次月考\n## 一、选择题");

        var h1 = Paragraph(result.Document, 0);
        var h2 = Paragraph(result.Document, 1);

        Assert.Equal(DocAlignment.Center, h1.Alignment);

        var h1Run = Assert.IsType<RunNode>(h1.Inlines[0]);
        Assert.Equal("第一次月考", h1Run.Text);
        Assert.True(h1Run.Style?.Bold);
        Assert.Equal(18, h1Run.Style?.FontSize);

        var h2Run = Assert.IsType<RunNode>(h2.Inlines[0]);
        Assert.Equal(15, h2Run.Style?.FontSize);
    }

    [Fact]
    public void 题号加粗_题干保留()
    {
        var result = DocScriptIrParser.Parse("@1 已知函数 f(x)");

        var paragraph = Paragraph(result.Document, 0);
        var number = Assert.IsType<RunNode>(paragraph.Inlines[0]);

        Assert.Equal("1. ", number.Text);
        Assert.True(number.Style?.Bold);
        Assert.Equal("1. 已知函数 f(x)", DocumentEditor.GetPlainText(paragraph));
    }

    [Fact]
    public void 选项行_左缩进()
    {
        var result = DocScriptIrParser.Parse("A. 选项一\nD. 选项四");

        Assert.Equal(40, Paragraph(result.Document, 0).MarginLeft);
        Assert.Equal(40, Paragraph(result.Document, 1).MarginLeft);
    }

    [Fact]
    public void 提示行_斜体灰()
    {
        var result = DocScriptIrParser.Parse("> 注意：本大题共两小题");

        var run = Assert.IsType<RunNode>(Paragraph(result.Document, 0).Inlines[0]);

        Assert.True(run.Style?.Italic);
        Assert.NotNull(run.Style?.Foreground);
    }

    [Fact]
    public void 分页符_设置到段落标记上()
    {
        var result = DocScriptIrParser.Parse("第一段\n---\n第二段");

        Assert.Equal(3, result.Document.Blocks.Count);
        Assert.True(Paragraph(result.Document, 1).PageBreakBefore);
    }

    [Fact]
    public void 行内公式_成为行内节点()
    {
        var result = DocScriptIrParser.Parse(@"已知 $f(x)=x^2$ 求最值");

        var paragraph = Paragraph(result.Document, 0);
        var formula = paragraph.Inlines.OfType<FormulaNode>().Single();

        Assert.Equal("f(x)=x^2", formula.Latex);
        Assert.False(formula.DisplayMode);
        Assert.Single(result.Document.Blocks);
    }

    [Fact]
    public void 显示公式_独占居中段落()
    {
        var result = DocScriptIrParser.Parse(@"$$\int_0^1 x\,dx$$");

        Assert.Single(result.Document.Blocks);

        var paragraph = Paragraph(result.Document, 0);
        var formula = Assert.IsType<FormulaNode>(paragraph.Inlines[0]);

        Assert.Equal(DocAlignment.Center, paragraph.Alignment);
        Assert.True(formula.DisplayMode);
    }

    [Fact]
    public void 未成对的美元符号_告警且文字不丢()
    {
        var result = DocScriptIrParser.Parse("价格是 5$ 一个");

        Assert.True(result.HasWarnings);
        Assert.Contains("5$ 一个", DocumentEditor.GetPlainText(Paragraph(result.Document, 0)));
    }

    [Fact]
    public void 几何块_产出可反序列化的几何图节点_并带告警通道()
    {
        var result = DocScriptIrParser.Parse(
            """
            #geo[center]{
            P A(0,0); P B(3,0); P C(0,4)
            S A-B; S B-C; S C-A
            }
            """);

        var paragraph = Paragraph(result.Document, 0);
        var geo = paragraph.Inlines.OfType<GeoImageNode>().Single();

        Assert.Equal(DocAlignment.Center, paragraph.Alignment);

        // 显示尺寸必须来自内核规则（不是写死的数字 ✓）
        Assert.True(geo.DisplayWidth > 0);
        Assert.True(geo.DisplayHeight > 0);
        Assert.True(geo.DisplayWidth <= GeometryDisplaySize.MaxWidth);

        // 关键：产出的 JSON 必须能被几何编辑器/渲染器读回（否则插进文档也画不出来 ✗）
        var data = JsonSerializer.Deserialize<GeometryEditData>(geo.EditDataJson, GeometryEditData.JsonOptions);

        Assert.NotNull(data);
        Assert.Equal(GeometryDimension.TwoD, data!.Dimension);

        // 3 个点 + 3 条线段 = 6 个对象（**点也是对象**，一开始漏算了这一半 ✓）
        Assert.Equal(6, data.Objects.Count);

        Assert.True(data.UseMathCoords);
    }

    [Fact]
    public void 三维几何块_明确告警而不是静默丢弃()
    {
        var result = DocScriptIrParser.Parse("#geo3d{ P A(0,0,0) }");

        // 不静默：必须有一条**看得见**的告警 ✓（"少了一题却毫无提示"是最糟的情形）
        Assert.True(result.HasWarnings);
        Assert.Contains("3D", result.Warnings[0]);
        Assert.Empty(result.Document.Blocks);
    }

    [Fact]
    public void 未知的题号行_告警并按普通段落保留()
    {
        var result = DocScriptIrParser.Parse("@ 没有数字");

        Assert.True(result.HasWarnings);
        Assert.Single(result.Document.Blocks);
    }

    [Fact]
    public void 综合脚本_结构与节点统计正确()
    {
        var script = """
            # 第一次月考 · 数学
            @1 已知函数 $f(x)=x^2-2x+3$，求最小值。
            #geo{
            P A(0,0)
            F y=x^2-2x+3
            }
            A. 2
            B. 3
            ---
            ## 二、解答题
            > 写出完整过程
            """;

        var result = DocScriptIrParser.Parse(script);
        var stats = result.Document.CountNodes();

        // 8 段 = 标题 + 题干 + 几何图 + 两个选项 + 分页 + 二级标题 + 提示
        // （**分页符本身也占一个段落**，一开始漏算了它 ✓）
        Assert.Equal(8, stats.Paragraphs);
        Assert.Equal(1, stats.GeoImages);
        Assert.Equal(1, stats.Formulas);
        Assert.False(result.HasWarnings);

        // 分页标记必须落在"二、解答题"所在段落（脚本里它在 --- 之后第一段 ✓）
        var withPageBreak = result.Document.Blocks.OfType<ParagraphNode>().Count(p => p.PageBreakBefore);
        Assert.Equal(1, withPageBreak);
    }
}
