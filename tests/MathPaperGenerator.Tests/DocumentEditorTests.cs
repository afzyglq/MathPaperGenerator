using MathPaperGenerator.Documents;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 内核文档编辑 API 的回归用例。
///
/// <para>这块逻辑全是边界情况（段首退格、拆分到样式容器里、字素簇边界、撤销重做…），
/// 靠"跑起来看看"验证不住 —— 因此逐条钉死 ✓</para>
/// </summary>
public class DocumentEditorTests
{
    private static DocumentModel DocumentWith(params string[] paragraphs)
    {
        var document = new DocumentModel();

        foreach (var text in paragraphs)
        {
            var paragraph = new ParagraphNode();
            paragraph.Inlines.Add(new RunNode { Text = text });
            document.Blocks.Add(paragraph);
        }

        return document;
    }

    private static string PlainText(DocumentModel document, int blockIndex) =>
        DocumentEditor.GetPlainText((ParagraphNode)document.Blocks[blockIndex]);

    // ===== 插入 =====

    [Fact]
    public void 插入文本_落在文本原子内_样式与结构都不受影响()
    {
        var document = DocumentWith("最值");
        var editor = new DocumentEditor(document);

        var position = editor.InsertText(DocumentPosition.InParagraph(0, offset: 2), "的");

        Assert.Equal("最值的", PlainText(document, 0));
        Assert.Equal(3, position.Offset);
    }

    [Fact]
    public void 插入文本_在带样式的Run里_样式被保留()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "标题", Style = new TextStyle { Bold = true } });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.InsertText(DocumentPosition.InParagraph(0, offset: 2), "文字");

        var run = Assert.IsType<RunNode>(paragraph.Inlines[0]);
        Assert.Equal("标题文字", run.Text);
        Assert.True(run.Style?.Bold);
        Assert.Single(paragraph.Inlines);   // 仍然只有一个 Run，没有被拆散
    }

    [Fact]
    public void 插入文本_在样式容器内_不破坏容器结构()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        var span = new SpanNode { Style = new TextStyle { Italic = true } };
        span.Inlines.Add(new RunNode { Text = "斜体" });
        paragraph.Inlines.Add(span);
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.InsertText(DocumentPosition.InParagraph(0, offset: 2), "字");

        var outerSpan = Assert.IsType<SpanNode>(paragraph.Inlines[0]);
        Assert.Equal("斜体字", Assert.IsType<RunNode>(outerSpan.Inlines[0]).Text);
        Assert.True(outerSpan.Style.Italic);
    }

    [Fact]
    public void 插入文本_在对象原子前_新建一段文本且顺序正确()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "已知" });
        paragraph.Inlines.Add(new FormulaNode { Latex = "x=1" });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);

        // 光标落在公式（原子 1）之前
        var position = editor.InsertText(DocumentPosition.InParagraph(0, inlineIndex: 1, offset: 0), "函数");

        Assert.Equal("已知函数\uFFFC", DocumentEditor.GetPlainText(paragraph));
        Assert.Equal(2, position.Offset);
        Assert.IsType<FormulaNode>(paragraph.Inlines[2]);   // 公式仍在文本之后
    }

    // ===== 退格 / 删除 =====

    [Fact]
    public void 退格_段内_删除前一个字符并回退光标()
    {
        var document = DocumentWith("最值");
        var editor = new DocumentEditor(document);

        var position = editor.DeleteBackward(DocumentPosition.InParagraph(0, offset: 2));

        Assert.Equal("最", PlainText(document, 0));
        Assert.Equal(1, position.Offset);
    }

    [Fact]
    public void 退格_处于Run开头_删除上一个Run的最后一个字符()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "数学" });
        paragraph.Inlines.Add(new RunNode { Text = "试卷", Style = new TextStyle { Bold = true } });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        var position = editor.DeleteBackward(DocumentPosition.InParagraph(0, inlineIndex: 1, offset: 0));

        Assert.Equal("数试卷", DocumentEditor.GetPlainText(paragraph));
        Assert.Equal(0, position.InlineIndex);
        Assert.Equal(1, position.Offset);
    }

    [Fact]
    public void 退格_处于段落开头_不做任何修改_由调用方决定是否合并()
    {
        var document = DocumentWith("第一段", "第二段");
        var editor = new DocumentEditor(document);

        var position = editor.DeleteBackward(DocumentPosition.InParagraph(1, offset: 0));

        Assert.Equal("第一段", PlainText(document, 0));
        Assert.Equal("第二段", PlainText(document, 1));
        Assert.Equal(1, position.BlockIndex);
    }

    [Fact]
    public void 退格_对象原子_整体删除()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "前" });
        paragraph.Inlines.Add(new FormulaNode { Latex = "x" });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.DeleteBackward(DocumentPosition.InParagraph(0, inlineIndex: 1, offset: 0));

        Assert.Single(paragraph.Inlines);
        Assert.Equal("前", DocumentEditor.GetPlainText(paragraph));
    }

    [Fact]
    public void 退格_按字素簇删除_不会把表情切成半个()
    {
        var document = DocumentWith("好👍");
        var editor = new DocumentEditor(document);

        // "👍" 是代理对（两个 char），按 char 删会留下半个代理字符 ✗
        editor.DeleteBackward(DocumentPosition.InParagraph(0, offset: "好👍".Length));

        Assert.Equal("好", PlainText(document, 0));
    }

    [Fact]
    public void 退格_组合字符_整体删除()
    {
        // e + U+0301（组合重音）是一个字素簇
        const string text = "a\u0301b";

        var document = DocumentWith(text);
        var editor = new DocumentEditor(document);

        editor.DeleteBackward(DocumentPosition.InParagraph(0, offset: 2));

        Assert.Equal("b", PlainText(document, 0));
    }

    [Fact]
    public void 删除_向后_删除后一个字符()
    {
        var document = DocumentWith("最值");
        var editor = new DocumentEditor(document);

        var position = editor.DeleteForward(DocumentPosition.InParagraph(0, offset: 0));

        Assert.Equal("值", PlainText(document, 0));
        Assert.Equal(0, position.Offset);
    }

    // ===== 拆分 / 合并 =====

    [Fact]
    public void 拆分段落_光标后的内容进入新段落_顺序正确()
    {
        var document = DocumentWith("第一段第二段");

        var editor = new DocumentEditor(document);
        var position = editor.SplitParagraph(DocumentPosition.InParagraph(0, offset: 3));

        Assert.Equal(2, document.Blocks.Count);
        Assert.Equal("第一段", PlainText(document, 0));
        Assert.Equal("第二段", PlainText(document, 1));
        Assert.Equal(1, position.BlockIndex);
        Assert.Equal(0, position.Offset);
    }

    [Fact]
    public void 拆分段落_不继承分页标记与底边框()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode { PageBreakBefore = true, BottomBorder = true };
        paragraph.Inlines.Add(new RunNode { Text = "甲乙" });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.SplitParagraph(DocumentPosition.InParagraph(0, offset: 1));

        var created = (ParagraphNode)document.Blocks[1];

        // 否则在横线下方回车会不断复制横线、在分页处回车会不断插分页 ✗
        Assert.False(created.PageBreakBefore);
        Assert.False(created.BottomBorder);
    }

    [Fact]
    public void 拆分段落_在样式容器内_两半各保留样式且互不影响()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        var span = new SpanNode { Style = new TextStyle { Bold = true } };
        span.Inlines.Add(new RunNode { Text = "加粗文字" });
        paragraph.Inlines.Add(span);
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);
        editor.SplitParagraph(DocumentPosition.InParagraph(0, offset: 2));

        var headSpan = Assert.IsType<SpanNode>(((ParagraphNode)document.Blocks[0]).Inlines[0]);
        var tailSpan = Assert.IsType<SpanNode>(((ParagraphNode)document.Blocks[1]).Inlines[0]);

        Assert.Equal("加粗", Assert.IsType<RunNode>(headSpan.Inlines[0]).Text);
        Assert.Equal("文字", Assert.IsType<RunNode>(tailSpan.Inlines[0]).Text);
        Assert.True(headSpan.Style.Bold);
        Assert.True(tailSpan.Style.Bold);

        // 样式必须是**克隆**：共享同一个 TextStyle 实例时，改一边会串到另一边 ✗
        Assert.NotSame(headSpan.Style, tailSpan.Style);
    }

    [Fact]
    public void 合并段落_把当前段并入上一段_光标落在接缝处()
    {
        var document = DocumentWith("第一段", "第二段");
        var editor = new DocumentEditor(document);

        var position = editor.MergeWithPrevious(DocumentPosition.InParagraph(1, offset: 0));

        Assert.Single(document.Blocks);
        Assert.Equal("第一段第二段", PlainText(document, 0));
        Assert.Equal(0, position.BlockIndex);
        Assert.Equal(3, position.Offset);
    }

    [Fact]
    public void 合并段落_已是第一段_不做任何修改()
    {
        var document = DocumentWith("唯一的一段");
        var editor = new DocumentEditor(document);

        var position = editor.MergeWithPrevious(DocumentPosition.InParagraph(0, offset: 0));

        Assert.Single(document.Blocks);
        Assert.Equal("唯一的一段", PlainText(document, 0));
        Assert.Equal(0, position.BlockIndex);
    }

    [Fact]
    public void 在指定块之后插入空段落()
    {
        var document = DocumentWith("第一段");
        var editor = new DocumentEditor(document);

        var position = editor.InsertEmptyParagraphAfter(0);

        Assert.Equal(2, document.Blocks.Count);
        Assert.Equal(1, position.BlockIndex);
        Assert.Equal(string.Empty, PlainText(document, 1));
    }

    // ===== 撤销 / 重做 =====

    [Fact]
    public void 撤销与重做_依次还原与恢复()
    {
        var document = DocumentWith("原");
        var editor = new DocumentEditor(document);

        editor.InsertText(DocumentPosition.InParagraph(0, offset: 1), "文");
        editor.InsertText(DocumentPosition.InParagraph(0, offset: 2), "字");

        Assert.Equal("原文字", PlainText(document, 0));
        Assert.True(editor.CanUndo);

        editor.Undo();
        Assert.Equal("原文", PlainText(document, 0));

        editor.Undo();
        Assert.Equal("原", PlainText(document, 0));
        Assert.False(editor.CanUndo);

        editor.Redo();
        Assert.Equal("原文", PlainText(document, 0));

        editor.Redo();
        Assert.Equal("原文字", PlainText(document, 0));
        Assert.False(editor.CanRedo);
    }

    [Fact]
    public void 撤销后再次编辑_重做链失效()
    {
        var document = DocumentWith("原");
        var editor = new DocumentEditor(document);

        editor.InsertText(DocumentPosition.InParagraph(0, offset: 1), "甲");
        editor.Undo();
        editor.InsertText(DocumentPosition.InParagraph(0, offset: 1), "乙");

        Assert.False(editor.CanRedo);
        Assert.Equal("原乙", PlainText(document, 0));
    }

    [Fact]
    public void 撤销_保持文档对象身份不变()
    {
        var document = DocumentWith("原");
        var editor = new DocumentEditor(document);

        editor.InsertText(DocumentPosition.InParagraph(0, offset: 1), "文");
        editor.Undo();

        // 界面持有的是同一个 DocumentModel 实例 —— 撤销不能把它换成新对象 ✗
        Assert.Same(document, editor.Document);
        Assert.Equal("原", PlainText(document, 0));
    }

    [Fact]
    public void 撤销_能还原结构变化_而不只是文本()
    {
        var document = DocumentWith("甲乙");
        var editor = new DocumentEditor(document);

        editor.SplitParagraph(DocumentPosition.InParagraph(0, offset: 1));
        Assert.Equal(2, document.Blocks.Count);

        editor.Undo();

        Assert.Single(document.Blocks);
        Assert.Equal("甲乙", PlainText(document, 0));
    }

    // ===== 取文本 =====

    [Fact]
    public void 取区间文本_跨Run与对象()
    {
        var document = new DocumentModel();
        var paragraph = new ParagraphNode();
        paragraph.Inlines.Add(new RunNode { Text = "已知" });
        paragraph.Inlines.Add(new FormulaNode { Latex = "x" });
        paragraph.Inlines.Add(new RunNode { Text = "求最值" });
        document.Blocks.Add(paragraph);

        var editor = new DocumentEditor(document);

        var text = editor.GetText(DocumentPosition.InParagraph(0, 0, 0), DocumentPosition.InParagraph(0, 2, 2));

        Assert.Equal("已知\uFFFC求最", text);
    }

    // ===== 端到端：像用户那样连续编辑 =====

    [Fact]
    public void 连续编辑_打字_回车_再打字_段首退格_合并()
    {
        var document = DocumentWith(string.Empty);
        var editor = new DocumentEditor(document);

        // 打字
        var caret = editor.InsertText(DocumentPosition.InParagraph(0), "解：");
        Assert.Equal("解：", PlainText(document, 0));

        // 回车 → 新段落
        caret = editor.SplitParagraph(caret);
        Assert.Equal(2, document.Blocks.Count);

        // 在新段落继续打字
        caret = editor.InsertText(caret, "由题意得");
        Assert.Equal("由题意得", PlainText(document, 1));

        // 段首退格 → 合并回上一段
        caret = editor.MergeWithPrevious(new DocumentPosition(caret.BlockIndex, -1, 0, 0));
        Assert.Single(document.Blocks);
        Assert.Equal("解：由题意得", PlainText(document, 0));
        Assert.Equal(2, caret.Offset);

        // 撤销一次 → 回到合并前的两段结构
        editor.Undo();
        Assert.Equal(2, document.Blocks.Count);
    }
}
