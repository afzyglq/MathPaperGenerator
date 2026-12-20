using MathPaperGenerator.Documents;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// "用纯文本替换段落内容"的回归用例（手机端文本编辑的落地环节 ✓）。
///
/// <para>关键约定：公式/图形在纯文本里是占位符 <c>'\uFFFC'</c> ✓ ——
/// 删掉占位符就等于删掉那个元素 ✓，而未被占用的元素也会一并删除 ✓（与所见即所得一致 ✓）。
/// 这些约定必须有用例钉住，否则"编辑一次文本、公式悄悄没了"这类问题无法追查 ✗</para>
/// </summary>
public class DocumentEditorTextTests
{
    private static ParagraphNode ParagraphWithInlineFormula()
    {
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "已知 " });
        paragraph.Inlines.Add(new FormulaNode { Latex = "x^2" });
        paragraph.Inlines.Add(new RunNode { Text = " 求最小值" });

        return paragraph;
    }

    [Fact]
    public void 纯文本编辑_替换文字内容()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "原始文字" });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);

        Assert.True(editor.ReplaceParagraphText(paragraph, "改过的文字"));
        Assert.Equal("改过的文字", DocumentEditor.GetPlainText(paragraph));
    }

    [Fact]
    public void 保留占位符_元素原样留下_且是同一个对象()
    {
        var document = new DocumentModel();
        var paragraph = ParagraphWithInlineFormula();
        document.Blocks.Add(paragraph);

        var formula = paragraph.Inlines.OfType<FormulaNode>().Single();
        var editor = new DocumentEditor(document);

        // 占位符原样保留，只改两侧文字
        editor.ReplaceParagraphText(paragraph, "求 " + '\uFFFC' + " 的最小值");

        Assert.Equal("求 \uFFFC 的最小值", DocumentEditor.GetPlainText(paragraph));
        Assert.Same(formula, paragraph.Inlines.OfType<FormulaNode>().Single());
    }

    [Fact]
    public void 删掉占位符_对应元素被删除()
    {
        var document = new DocumentModel();
        var paragraph = ParagraphWithInlineFormula();
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);

        // 文本框里把公式"删掉"了 → 提交后公式必须真的消失（否则就是所见与所得不一致 ✗）
        editor.ReplaceParagraphText(paragraph, "已知  求最小值");

        Assert.Empty(paragraph.Inlines.OfType<FormulaNode>());
        Assert.Equal("已知  求最小值", DocumentEditor.GetPlainText(paragraph));
    }

    [Fact]
    public void 多个元素_占位符与元素按顺序配对()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new FormulaNode { Latex = "a" });
        paragraph.Inlines.Add(new RunNode { Text = "与" });
        paragraph.Inlines.Add(new FormulaNode { Latex = "b" });
        document.Blocks.Add(paragraph);

        var first = paragraph.Inlines.OfType<FormulaNode>().First();

        var editor = new DocumentEditor(document);

        // **按顺序配对**：新文本里还剩 1 个占位符 → 配上第 1 个元素 ✓，
        // 未被占用的第 2 个元素被删除 ✓。
        // 这是纯文本编辑的固有限制（平台原生控件亦然 —— 占位符在文本里没有身份 ✗），
        // 因此这里把规则**明确钉住**，而不是假装能记住"用户删的是哪一个" ✗
        editor.ReplaceParagraphText(paragraph, "见 " + '\uFFFC');

        var remaining = paragraph.Inlines.OfType<FormulaNode>().Single();
        Assert.Same(first, remaining);
        Assert.Equal("a", remaining.Latex);
    }

    [Fact]
    public void 新文本采用原有文本的样式()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();

        var original = new TextStyle { FontSize = 18, Bold = true };
        paragraph.Inlines.Add(new RunNode { Text = "标题", Style = original });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.ReplaceParagraphText(paragraph, "改过的标题");

        var run = Assert.IsType<RunNode>(paragraph.Inlines.Single());
        Assert.Equal(18, run.Style?.FontSize);
        Assert.True(run.Style?.Bold);

        // 改文本**不能**直接沿用原来那个 TextStyle 实例：
        // 那样原文与新文会共享同一个样式对象，之后改一处会串到另一处 ✗（所以必须是克隆 ✓）
        Assert.NotSame(original, run.Style);

        // 而且改新文的样式不应影响原对象 ✓
        run.Style!.FontSize = 12;
        Assert.Equal(18, original.FontSize);
    }

    [Fact]
    public void 清空文本_段落仍留一个空Run_可继续编辑()
    {
        var document = new DocumentModel();
        var paragraph = ParagraphWithInlineFormula();
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.ReplaceParagraphText(paragraph, "");

        var run = Assert.IsType<RunNode>(paragraph.Inlines.Single());
        Assert.Equal(string.Empty, run.Text);
        Assert.Equal(1, DocumentEditor.AtomCount(paragraph));

        // 空段落也要能继续插入文字（光标有地方落 ✓）
        var after = editor.InsertText(new DocumentPosition(0, -1, 0, 0), "重新写的");
        Assert.Equal("重新写的", DocumentEditor.GetPlainText(paragraph));
        Assert.Equal(4, after.Offset);
    }

    [Fact]
    public void 编辑文本可以撤销()
    {
        var document = new DocumentModel();
        var paragraph = ParagraphWithInlineFormula();
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.ReplaceParagraphText(paragraph, "完全改掉");

        Assert.Equal("完全改掉", DocumentEditor.GetPlainText(paragraph));

        editor.Undo();

        // ⚠️ 撤销是**整份快照恢复**，节点对象会换新 ✗ —— 原来那个 paragraph 引用已不在文档里，
        // 必须从文档重新取（这正是"光标用索引、不用节点引用"的原因 ✓，见 DocumentPosition 的说明）
        var restored = Assert.IsType<ParagraphNode>(document.Blocks[0]);

        Assert.Equal("已知 \uFFFC 求最小值", DocumentEditor.GetPlainText(restored));
        Assert.Single(restored.Inlines.OfType<FormulaNode>());
    }
}
