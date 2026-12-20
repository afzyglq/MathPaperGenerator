using System.Globalization;
using System.Text.Json;
using MathPaperGenerator.Projects;

namespace MathPaperGenerator.Documents;

/// <summary>
/// 文档中的一个光标位置。
///
/// <para><b>为什么是索引而不是节点引用</b>：撤销/重做会把文档整份还原（节点对象随之换新），
/// 界面若持有旧节点引用就会指向一棵已经不在文档里的树 ✗。索引在还原后依然指向"同一个位置"，
/// 界面只需按索引重新取节点 ✓。</para>
///
/// <para><c>ItemIndex</c> 为 <c>-1</c> 表示顶层段落；<c>&gt;= 0</c> 表示列表项内的段落。
/// <c>InlineIndex</c> 是**展平后**的叶子内联序号（见 <see cref="DocumentEditor"/> 的说明），
/// <c>Offset</c> 是该叶子为文本时的字符偏移（对公式/图形这类对象，只能是 0）。</para>
/// </summary>
public readonly record struct DocumentPosition(int BlockIndex, int ItemIndex, int InlineIndex, int Offset)
{
    /// <summary>顶层段落中的光标。</summary>
    public static DocumentPosition InParagraph(int blockIndex, int inlineIndex = 0, int offset = 0) =>
        new(blockIndex, -1, inlineIndex, offset);

    public override string ToString() => ItemIndex < 0
        ? $"块{BlockIndex}·内联{InlineIndex}+{Offset}"
        : $"块{BlockIndex}·项{ItemIndex}·内联{InlineIndex}+{Offset}";
}

/// <summary>
/// 对文档 IR 的结构化编辑：插入/删除文本、拆分与合并段落、撤销重做。
///
/// <para><b>为什么在内核里</b>：两端都需要"改正文"这件事，而语义必须一致 ——
/// 回车如何分段、段首退格如何与上一段合并、拆分后样式如何保留，
/// 这些规则若各写一份，两端行为必然漂移 ✗。放在内核里两端共用同一套规则，并且**可以单元测试** ✓
/// （桌面端此前把这套逻辑交给了 WPF 的 <c>RichTextBox</c>，无法被测试覆盖 ✗）。</para>
///
/// <para><b>文本模型：把段落展平成"原子序列"</b></para>
    /// <para>段落里可以是纯文本 <see cref="RunNode"/>、样式容器 <see cref="SpanNode"/>（可嵌套）、
/// 以及公式/几何图这类"对象"。编辑器的做法是**只展平用于定位**：
/// 深度优先遍历出叶子内联，每个叶子算一个"原子"；文本原子有字符偏移，对象原子只有一个位置。
/// 这样光标模型与普通文本编辑器一致，而**结构本身不动** ——
/// 在带样式的 Run 里插入文字，样式自然保留 ✓（不会因为编辑而把粗体弄丢 ✓）。</para>
///
/// <para><b>撤销重做采用整份快照</b>：文档是小对象树（一份试卷），
/// 快照实现简单且**不会漏字段**（比逐操作写反向操作可靠得多 ✗ 后者极易在边界情况下出错）。
/// 代价是每次编辑要多序列化一次，对这个体量可以接受 ✓。
/// 快照与恢复**沿用工程存盘的同一套 JSON 选项**：克隆若用了不同的序列化配置，
/// 可能悄悄丢字段 ✗（这正是要复用 <see cref="ProjectSerializer.JsonOptions"/> 的原因）。</para>
///
/// <para><b>当前边界（明确写下，不做隐性假设）</b>：只支持**顶层段落**与**列表项内的第一个段落**；
/// 表格等 IR 中不存在的元素自然不支持。样式批量格式化（选中后加粗等）属于下一块，尚未实现。</para>
/// </summary>
public sealed class DocumentEditor
{
    private readonly List<string> _undoStack = new();
    private readonly List<string> _redoStack = new();
    private readonly int _historyLimit;

    public DocumentEditor(DocumentModel document, int historyLimit = 100)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        _historyLimit = Math.Max(1, historyLimit);
    }

    /// <summary>被编辑的文档（对象身份不变，撤销/重做也只在它内部替换内容）。</summary>
    public DocumentModel Document { get; }

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    public void Undo()
    {
        if (!CanUndo) return;

        var current = Snapshot();
        var target = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(current);

        Restore(target);
    }

    public void Redo()
    {
        if (!CanRedo) return;

        var current = Snapshot();
        var target = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(current);

        Restore(target);
    }

    /// <summary>丢弃历史（例如刚打开一份新文档时）。</summary>
    public void ClearHistory()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }

    /// <summary>取某个段落（位置非法时返回 <c>null</c>）。</summary>
    public ParagraphNode? ResolveParagraph(DocumentPosition position) =>
        FindParagraph(position.BlockIndex, position.ItemIndex);

    /// <summary>段落展平后的原子总数（界面用来判断"是不是空段"等）。</summary>
    public static int AtomCount(ParagraphNode paragraph) => CountAtoms(paragraph.Inlines);

    /// <summary>把段落拼成纯文本（把对象当作一个占位字符 <c>'\uFFFC'</c>，与 WPF 的约定一致）。</summary>
    public static string GetPlainText(ParagraphNode paragraph)
    {
        var builder = new System.Text.StringBuilder();
        AppendPlainText(paragraph.Inlines, builder);
        return builder.ToString();
    }

    /// <summary>取两端位置之间的纯文本（用于选中文本、测试断言）。</summary>
    public string GetText(DocumentPosition from, DocumentPosition to)
    {
        if (from.BlockIndex != to.BlockIndex || from.ItemIndex != to.ItemIndex) return string.Empty;

        var paragraph = ResolveParagraph(from);
        if (paragraph == null) return string.Empty;

        var atoms = new List<InlineNode>();
        CollectAtoms(paragraph.Inlines, atoms);

        var builder = new System.Text.StringBuilder();

        for (var i = Math.Max(0, from.InlineIndex); i < atoms.Count && i <= to.InlineIndex; i++)
        {
            var text = atoms[i] is RunNode run ? run.Text : "\uFFFC";
            var start = i == from.InlineIndex ? Math.Clamp(from.Offset, 0, text.Length) : 0;
            var end = i == to.InlineIndex ? Math.Clamp(to.Offset, 0, text.Length) : text.Length;

            if (end > start) builder.Append(text[start..end]);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 在光标处插入文本，返回插入后的光标位置。
    ///
    /// <para>落在文本原子内 → 直接插入该 Run 的文字（**样式随之保留** ✓）；
    /// 落在对象原子前 → 新建一个 Run 插在它前面 ✓（这正是"光标在公式前打字"的行为）。</para>
    /// </summary>
    public DocumentPosition InsertText(DocumentPosition position, string text)
    {
        if (string.IsNullOrEmpty(text)) return position;

        var paragraph = ResolveParagraph(position);
        if (paragraph == null) return position;

        BeginEdit();

        var atoms = new List<InlineNode>();
        CollectAtoms(paragraph.Inlines, atoms);

        if (position.InlineIndex < 0 || position.InlineIndex >= atoms.Count)
        {
            // 空段落（或越界）：直接追加一个新 Run
            var run = new RunNode { Text = text };
            paragraph.Inlines.Add(run);
    
            return new DocumentPosition(position.BlockIndex, position.ItemIndex, 0, text.Length);
        }

        var atom = atoms[position.InlineIndex];

        if (atom is RunNode target)
        {
            var offset = Math.Clamp(position.Offset, 0, target.Text.Length);
            target.Text = target.Text[..offset] + text + target.Text[offset..];
    
            return position with { Offset = offset + text.Length };
        }

        // 对象原子：新文本插到它前面（新 Run 占据该原子位，对象顺延一格）。
        // 样式继承段落级样式，不打字就丢样式的情况不会发生 ✓
        var inserted = new RunNode { Text = text, Style = CloneStyle(paragraph.Style) };
        ReplaceAtom(paragraph, position.InlineIndex, inserted, insertBefore: true);

        return position with { Offset = text.Length };
    }

    /// <summary>
    /// 退格：删除光标前一个**完整字符**（按字素簇，中文/emoji 不会被切成半个 ✗），返回新光标。
    ///
    /// <para>处于段落开头时返回**同一个位置**（由调用方决定是否合并到上一段，见 <see cref="MergeWithPrevious"/>）——
    /// 编辑器不在这里偷偷跨段，是为了让"退格"与"合并段落"两个语义各自可测 ✓。</para>
    /// </summary>
    public DocumentPosition DeleteBackward(DocumentPosition position)
    {
        var paragraph = ResolveParagraph(position);
        if (paragraph == null) return position;

        var atoms = new List<InlineNode>();
        CollectAtoms(paragraph.Inlines, atoms);
        if (atoms.Count == 0) return position;

        // 对象原子：整个删掉
        if (position.InlineIndex >= 0 && position.InlineIndex < atoms.Count
            && atoms[position.InlineIndex] is not RunNode)
        {
            BeginEdit();
            RemoveAtom(paragraph, position.InlineIndex);
    
            return position;
        }

        if (position.InlineIndex >= 0 && position.InlineIndex < atoms.Count
            && atoms[position.InlineIndex] is RunNode current)
        {
            var offset = Math.Clamp(position.Offset, 0, current.Text.Length);

            if (offset > 0)
            {
                var start = PreviousTextElementStart(current.Text, offset);
                BeginEdit();
                current.Text = current.Text.Remove(start, offset - start);
        
                return position with { Offset = start };
            }

            // 段落（或第一个原子）开头：若前面还有文本原子，删掉它的最后一个字素
            if (position.InlineIndex > 0 && atoms[position.InlineIndex - 1] is RunNode previous)
            {
                var previousEnd = previous.Text.Length;
                var start = PreviousTextElementStart(previous.Text, previousEnd);
                BeginEdit();
                previous.Text = previous.Text.Remove(start, previousEnd - start);
        
                return position with { InlineIndex = position.InlineIndex - 1, Offset = start };
            }
        }

        return position;
    }

    /// <summary>删除光标后一个字符（Delete 键）。对象原子整体删除，返回同一个光标。</summary>
    public DocumentPosition DeleteForward(DocumentPosition position)
    {
        var paragraph = ResolveParagraph(position);
        if (paragraph == null) return position;

        var atoms = new List<InlineNode>();
        CollectAtoms(paragraph.Inlines, atoms);
        if (position.InlineIndex < 0 || position.InlineIndex >= atoms.Count) return position;

        var atom = atoms[position.InlineIndex];

        if (atom is not RunNode run)
        {
            BeginEdit();
            RemoveAtom(paragraph, position.InlineIndex);
    
            return position;
        }

        var offset = Math.Clamp(position.Offset, 0, run.Text.Length);

        if (offset < run.Text.Length)
        {
            var end = NextTextElementEnd(run.Text, offset);
            BeginEdit();
            run.Text = run.Text.Remove(offset, end - offset);
    
            return position;
        }

        // 文本末尾：删掉后面第一个文本原子的首字素；若是对象则整体删除
        if (position.InlineIndex + 1 < atoms.Count)
        {
            if (atoms[position.InlineIndex + 1] is RunNode next && next.Text.Length > 0)
            {
                var end = NextTextElementEnd(next.Text, 0);
                BeginEdit();
                next.Text = next.Text.Remove(0, end);
        
                return position;
            }

            BeginEdit();
            RemoveAtom(paragraph, position.InlineIndex + 1);
    
        }

        return position;
    }

    /// <summary>
    /// 在光标处拆分段落（回车），返回**新段落**的开头位置。
    ///
    /// <para>样式保留规则（与桌面富文本编辑器一致）：拆出的两半各自保留原样式 ✓
    /// （落在 <see cref="SpanNode"/> 内时，两半各得一个同款样式的 Span ✓）。
    /// 但**分页标记与段落底边框不继承** ✗ —— 否则在横线下方回车会不断复制横线、
    /// 在分页符处回车会不断插入分页 ✗。</para>
    /// </summary>
    public DocumentPosition SplitParagraph(DocumentPosition position)
    {
        var paragraph = ResolveParagraph(position);
        if (paragraph == null) return position;

        // 列表项内暂不支持回车分段：本模型里列表项只有"第一个段落"是可寻址位置，
        // 拆出的新段落光标指不到 ✗ —— 与其做出一个"光标会跳到别处"的行为，
        // 不如明确不拆分（手机端首版不含列表编辑）。
        if (position.ItemIndex >= 0) return position;

        BeginEdit();

        var (head, tail) = SplitAtoms(paragraph.Inlines, position.InlineIndex, position.Offset);

        paragraph.Inlines = head;

        var created = new ParagraphNode
        {
            Inlines = tail,
            Alignment = paragraph.Alignment,
            MarginLeft = paragraph.MarginLeft,
            MarginTop = paragraph.MarginTop,
            MarginRight = paragraph.MarginRight,
            MarginBottom = paragraph.MarginBottom,
            Style = CloneStyle(paragraph.Style),
            // 刻意不继承 PageBreakBefore / BottomBorder（见方法说明）
        };

        var newBlockIndex = InsertAfter(position.BlockIndex, created);

        return new DocumentPosition(newBlockIndex, -1, 0, 0);
    }

    /// <summary>
    /// 把当前段落并入上一段（段首退格），返回合并处光标。
    /// <para>上一段不存在（已是第一段）时返回原位置、不做任何修改。</para>
    /// </summary>
    public DocumentPosition MergeWithPrevious(DocumentPosition position)
    {
        if (position.ItemIndex >= 0)
        {
            // 列表项内暂不做跨项合并（边界语义复杂，且手机端首版不含列表编辑）
            return position;
        }

        var paragraph = ResolveParagraph(position);
        if (paragraph == null || position.BlockIndex <= 0) return position;

        var previous = ResolveParagraph(position with { BlockIndex = position.BlockIndex - 1 });
        if (previous == null) return position;

        BeginEdit();

        // 合并点：上一段的原子总数 + 最后一个**文本**原子的文字长度
        // （若最后一个是公式/图形，偏移为 0 —— 光标停在对象之前，不会插进对象里 ✗）
        var previousAtoms = new List<InlineNode>();
        CollectAtoms(previous.Inlines, previousAtoms);

        var joinAtom = previousAtoms.Count;
        var joinOffset = previousAtoms.Count > 0 && previousAtoms[^1] is RunNode last ? last.Text.Length : 0;

        foreach (var inline in paragraph.Inlines) previous.Inlines.Add(inline);

        Document.Blocks.RemoveAt(position.BlockIndex);



        return new DocumentPosition(position.BlockIndex - 1, -1, joinAtom, joinOffset);
    }

    /// <summary>
    /// 删除一个块（段落/列表）。返回是否真的删掉。
    ///
    /// <para>这是"纸张处无法删除内容"的直接对应能力 ✓ ——
    /// 但**不允许把文档删空**：留一个空段落，否则用户会面对一个没有任何入口的空白界面 ✗</para>
    /// </summary>
    public bool DeleteBlock(int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= Document.Blocks.Count) return false;

        BeginEdit();

        Document.Blocks.RemoveAt(blockIndex);

        if (Document.Blocks.Count == 0) Document.Blocks.Add(new ParagraphNode());

        return true;
    }

    /// <summary>
    /// 把块整体上移/下移（<paramref name="delta"/> 为 -1 / +1），返回移动后的索引。
    /// <para>用于"移动元素"：几何图、公式这些**独占一段**的元素，
    /// 在文档里的位置就是它所在块的位置 ✓（所以移动块 = 移动元素 ✓）</para>
    /// </summary>
    public int MoveBlock(int blockIndex, int delta)
    {
        if (blockIndex < 0 || blockIndex >= Document.Blocks.Count) return blockIndex;

        var target = blockIndex + delta;
        if (target < 0 || target >= Document.Blocks.Count) return blockIndex;

        BeginEdit();

        var block = Document.Blocks[blockIndex];
        Document.Blocks.RemoveAt(blockIndex);
        Document.Blocks.Insert(target, block);

        return target;
    }

    /// <summary>
    /// 在指定块之后插入一个**承载行内对象**（公式/几何图/图片）的段落，返回新段落的位置。
    ///
    /// <para>用于"在中间插入元素"✓ —— 此前手机端只能追加到文末 ✗。
    /// 对齐方式默认居中（与桌面端插入公式/几何图的做法一致 ✓）</para>
    /// </summary>
    public DocumentPosition InsertObjectAfter(int blockIndex, InlineNode content, DocAlignment alignment = DocAlignment.Center)
    {
        BeginEdit();

        var paragraph = new ParagraphNode
        {
            Alignment = alignment,
            MarginTop = 4,
            MarginBottom = 4,
        };

        paragraph.Inlines.Add(content);

        var index = Math.Clamp(blockIndex + 1, 0, Document.Blocks.Count);
        Document.Blocks.Insert(index, paragraph);

        return new DocumentPosition(index, -1, 0, 0);
    }

    /// <summary>
    /// 用一段**纯文本**替换段落内容（文本编辑的落地环节 ✓）。
    ///
    /// <para><b>公式与图形怎么处理</b>：它们在纯文本里表现为占位符 <c>'\uFFFC'</c>
    /// （与 WPF 的约定一致 ✓，见 <see cref="GetPlainText"/>）。提交时按顺序一一对应：
    /// 占位符被删掉 = 对应元素被删除 ✓；未被占用的元素**也一并删除** ✓ ——
    /// 这是**有意**的：用户在文本框里看不到的东西，不该在提交后神秘地留在文档里 ✗
    /// （同时也让"删掉一个公式"多了一条自然的途径 ✓）</para>
    ///
    /// <para><b>样式取舍（明确写下，不做隐性假设）</b>：新文本统一采用"段落里第一个带样式的文本 Run"的样式 ✓。
    /// 逐字符保留样式需要一套富文本编辑模型（远超一个 <c>TextBox</c> 的能力 ✗），
    /// 因此**逐 Run 的样式差异会在这次编辑后被统一** —— 段落级样式不受影响 ✓</para>
    /// </summary>
    public bool ReplaceParagraphText(ParagraphNode paragraph, string text)
    {
        if (paragraph == null) return false;

        var atoms = new List<InlineNode>();
        CollectAtoms(paragraph.Inlines, atoms);

        var objects = atoms.Where(a => a is not RunNode).ToList();
        var style = atoms.OfType<RunNode>().Select(r => r.Style).FirstOrDefault(s => s != null) ?? paragraph.Style;

        var inlines = new List<InlineNode>();
        var builder = new System.Text.StringBuilder();
        var objectIndex = 0;

        void FlushText()
        {
            if (builder.Length == 0) return;

            inlines.Add(new RunNode { Text = builder.ToString(), Style = CloneStyle(style) });
            builder.Clear();
        }

        foreach (var ch in text ?? string.Empty)
        {
            if (ch != '\uFFFC')
            {
                builder.Append(ch);
                continue;
            }

            // 占位符：按顺序取下一个元素（多出来的占位符忽略 —— 用户不可能手动打出这个字符 ✓）
            if (objectIndex >= objects.Count) continue;

            FlushText();
            inlines.Add(objects[objectIndex++]);
        }

        FlushText();

        // 空段落也要留一个空 Run：否则它没有任何原子，光标无法落在里面 ✗
        if (inlines.Count == 0) inlines.Add(new RunNode { Text = string.Empty });

        BeginEdit();
        paragraph.Inlines = inlines;

        return true;
    }

    /// <summary>
    /// 按节点删除行内元素（公式/几何图/图片）。
    ///
    /// <para>与 <see cref="DeleteInline(DocumentPosition)"/> 的分工：那个按"光标位置"删（编辑器用 ✓），
    /// 这个按**节点引用**删（界面直接点到了某个对象时用 ✓）—— 后者不需要知道它在哪一段的第几个，
    /// 因此在列表项内部等"位置不可寻址"的地方同样可用 ✓</para>
    /// </summary>
    public bool RemoveInline(ParagraphNode paragraph, InlineNode node)
    {
        if (paragraph == null || node == null) return false;

        // 先**只查找、不改动**：找不到就什么都不做 ——
        // 反过来写（先压快照再找）会让"找不到"也留下一次可撤销的空步骤，污染撤销栈 ✗
        if (!Contains(paragraph.Inlines, node)) return false;

        BeginEdit();
        Remove(paragraph.Inlines, node);

        return true;
    }

    private static bool Contains(IReadOnlyList<InlineNode> inlines, InlineNode node)
    {
        foreach (var inline in inlines)
        {
            if (ReferenceEquals(inline, node)) return true;
            if (inline is SpanNode span && Contains(span.Inlines, node)) return true;
        }

        return false;
    }

    private static bool Remove(List<InlineNode> inlines, InlineNode node)
    {
        for (var i = 0; i < inlines.Count; i++)
        {
            if (ReferenceEquals(inlines[i], node))
            {
                inlines.RemoveAt(i);
                return true;
            }

            if (inlines[i] is SpanNode span && Remove(span.Inlines, node))
            {
                // 空样式容器顺手清掉：留着只会让结构越来越深 ✗
                if (span.Inlines.Count == 0) inlines.RemoveAt(i);

                return true;
            }
        }

        return false;
    }

    /// <summary>删除段落里第 <paramref name="inlineIndex"/> 个原子（公式/图形等对象）。</summary>
    public bool DeleteInline(DocumentPosition position)
    {
        var paragraph = ResolveParagraph(position);
        if (paragraph == null) return false;

        var atoms = new List<InlineNode>();
        CollectAtoms(paragraph.Inlines, atoms);

        if (position.InlineIndex < 0 || position.InlineIndex >= atoms.Count) return false;

        BeginEdit();

        RemoveAtom(paragraph, position.InlineIndex);

        return true;
    }

    /// <summary>在指定块之后插入一个空段落，返回新段落中的光标（"点空白处新增一段"）。</summary>
    public DocumentPosition InsertEmptyParagraphAfter(int blockIndex, bool inheritStyle = true)
    {
        BeginEdit();

        var created = new ParagraphNode();

        if (inheritStyle && blockIndex >= 0 && blockIndex < Document.Blocks.Count
            && Document.Blocks[blockIndex] is ParagraphNode source)
        {
            created.Alignment = source.Alignment;
            created.Style = CloneStyle(source.Style);
        }

        Document.Blocks.Insert(Math.Clamp(blockIndex + 1, 0, Document.Blocks.Count), created);



        return new DocumentPosition(blockIndex + 1, -1, 0, 0);
    }

    // ===== 内部实现 =====

    private void BeginEdit()
    {
        _undoStack.Add(Snapshot());
        if (_undoStack.Count > _historyLimit) _undoStack.RemoveAt(0);

        // 一旦有新编辑，重做链即失效（与所有编辑器一致）
        _redoStack.Clear();
    }

    private string Snapshot() => JsonSerializer.Serialize(Document, ProjectSerializer.JsonOptions);

    private void Restore(string json)
    {
        var restored = JsonSerializer.Deserialize<DocumentModel>(json, ProjectSerializer.JsonOptions) ?? new DocumentModel();

        // 就地替换内容：保持 Document 的对象身份，界面上持有它的地方无需重新接线 ✓
        Document.Blocks = restored.Blocks;
        Document.Page = restored.Page;
        Document.DefaultText = restored.DefaultText;
    }

    private ParagraphNode? FindParagraph(int blockIndex, int itemIndex)
    {
        if (blockIndex < 0 || blockIndex >= Document.Blocks.Count) return null;

        var block = Document.Blocks[blockIndex];

        if (itemIndex < 0) return block as ParagraphNode;

        if (block is ListNode list && itemIndex < list.Items.Count)
        {
            var blocks = list.Items[itemIndex].Blocks;
            return blocks.Count > 0 ? blocks[0] as ParagraphNode : null;
        }

        return null;
    }

    /// <summary>
    /// 在指定块之后插入新块，返回其索引。
    /// <para>当前仅支持顶层块：列表项内的插入会让光标无法寻址（见 <see cref="SplitParagraph"/> 的说明），
    /// 因此不提供这条路径 —— 留一个永远走不到的分支比不提供更糟 ✗。</para>
    /// </summary>
    private int InsertAfter(int blockIndex, BlockNode created)
    {
        var index = Math.Clamp(blockIndex + 1, 0, Document.Blocks.Count);
        Document.Blocks.Insert(index, created);
        return index;
    }

    private static void AppendPlainText(IReadOnlyList<InlineNode> inlines, System.Text.StringBuilder builder)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case RunNode run:
                    builder.Append(run.Text);
                    break;

                case SpanNode span:
                    AppendPlainText(span.Inlines, builder);
                    break;

                default:
                    builder.Append('\uFFFC');
                    break;
            }
        }
    }

    private static int CountAtoms(IReadOnlyList<InlineNode> inlines)
    {
        var count = 0;

        foreach (var inline in inlines)
            count += inline is SpanNode span ? CountAtoms(span.Inlines) : 1;

        return count;
    }

    private static void CollectAtoms(IReadOnlyList<InlineNode> inlines, List<InlineNode> output)
    {
        foreach (var inline in inlines)
        {
            if (inline is SpanNode span) CollectAtoms(span.Inlines, output);
            else output.Add(inline);
        }
    }

    /// <summary>把 inlines 按"第 atomIndex 个原子、其中第 offset 个字符"拆成两半（样式各自保留）。</summary>
    private static (List<InlineNode> Head, List<InlineNode> Tail) SplitAtoms(
        IReadOnlyList<InlineNode> inlines, int atomIndex, int offset)
    {
        var head = new List<InlineNode>();
        var tail = new List<InlineNode>();
        var index = 0;

        foreach (var inline in inlines)
        {
            var count = inline is SpanNode span ? CountAtoms(span.Inlines) : 1;

            if (index + count <= atomIndex)
            {
                head.Add(inline);
            }
            else if (index > atomIndex)
            {
                tail.Add(inline);
            }
            else if (inline is SpanNode target)
            {
                var (innerHead, innerTail) = SplitAtoms(target.Inlines, atomIndex - index, offset);

                // 两半各得一个同款样式的 Span（样式必须**克隆**：共享同一个 TextStyle 实例时，
                // 之后改一边的样式会串到另一边 ✗）
                if (innerHead.Count > 0) head.Add(new SpanNode { Inlines = innerHead, Style = CloneStyle(target.Style) ?? new TextStyle() });
                if (innerTail.Count > 0) tail.Add(new SpanNode { Inlines = innerTail, Style = CloneStyle(target.Style) ?? new TextStyle() });
            }
            else if (inline is RunNode run)
            {
                var cut = Math.Clamp(offset, 0, run.Text.Length);

                if (cut > 0) head.Add(new RunNode { Text = run.Text[..cut], Style = CloneStyle(run.Style) });
                if (cut < run.Text.Length) tail.Add(new RunNode { Text = run.Text[cut..], Style = CloneStyle(run.Style) });
            }
            else
            {
                // 对象原子：拆分点位于它之前，整块归尾部
                tail.Add(inline);
            }

            index += count;
        }

        return (head, tail);
    }

    /// <summary>
    /// 把段落里第 <paramref name="atomIndex"/> 个原子替换为 <paramref name="replacement"/>。
    /// <paramref name="insertBefore"/> 为 <c>true</c> 时插在它前面（保留原原子），否则替换掉它。
    ///
    /// <para>递归进 <see cref="SpanNode"/> 内部查找，顺序与 <see cref="CollectAtoms"/> 保持一致 ——
    /// 两处顺序一旦不一致，就会出现"光标位置与实际改动位置错开一个"的诡异问题 ✗。</para>
    /// </summary>
    private static void ReplaceAtom(ParagraphNode paragraph, int atomIndex, InlineNode replacement, bool insertBefore)
    {
        void Walk(List<InlineNode> inlines, ref int index, ref bool done)
        {
            for (var i = 0; i < inlines.Count && !done; i++)
            {
                if (inlines[i] is SpanNode span)
                {
                    Walk(span.Inlines, ref index, ref done);
                    continue;
                }

                if (index == atomIndex)
                {
                    if (insertBefore) inlines.Insert(i, replacement);
                    else inlines[i] = replacement;

                    done = true;
                    return;
                }

                index++;
            }
        }

        var counter = 0;
        var replaced = false;
        Walk(paragraph.Inlines, ref counter, ref replaced);
    }

    private static void RemoveAtom(ParagraphNode paragraph, int atomIndex)
    {
        void Walk(List<InlineNode> inlines, ref int index, ref bool done)
        {
            for (var i = 0; i < inlines.Count && !done; i++)
            {
                if (inlines[i] is SpanNode span)
                {
                    Walk(span.Inlines, ref index, ref done);

                    // 空 Span 顺手清掉：留着会让下次遍历多出一层无意义的嵌套
                    if (span.Inlines.Count == 0) inlines.RemoveAt(i--);
                    continue;
                }

                if (index == atomIndex)
                {
                    inlines.RemoveAt(i);
                    done = true;
                    return;
                }

                index++;
            }
        }

        var counter = 0;
        var removed = false;
        Walk(paragraph.Inlines, ref counter, ref removed);
    }

    private static TextStyle? CloneStyle(TextStyle? style) => style == null
        ? null
        : new TextStyle
        {
            FontFamily = style.FontFamily,
            FontSize = style.FontSize,
            Bold = style.Bold,
            Italic = style.Italic,
            Underline = style.Underline,
            Foreground = style.Foreground,
        };

    /// <summary>光标前一个完整字符（字素簇）的起点。</summary>
    private static int PreviousTextElementStart(string text, int offset)
    {
        var result = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);

        while (enumerator.MoveNext())
        {
            var start = enumerator.ElementIndex;
            if (start >= offset) break;
            result = start;
        }

        return result;
    }

    /// <summary>光标后一个完整字符（字素簇）的终点。</summary>
    private static int NextTextElementEnd(string text, int offset)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);

        while (enumerator.MoveNext())
        {
            var start = enumerator.ElementIndex;
            if (start < offset) continue;

            return start + enumerator.GetTextElement().Length;
        }

        return offset;
    }
}
