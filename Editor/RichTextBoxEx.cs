using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MathPaperGenerator.Services;

namespace MathPaperGenerator.Editor;

/// <summary>
/// 增强版RichTextBox：
/// - 支持 $...$ 内联LaTeX公式（输入结束符$时自动渲染）
/// - 支持插入透明背景图像
/// - Word风格编辑体验
/// </summary>
public class RichTextBoxEx : RichTextBox
{
    private readonly LatexRenderService _latexRenderer;
    private bool _isProcessing;

    public RichTextBoxEx()
    {
        _latexRenderer = new LatexRenderService(18);
        IsDocumentEnabled = true;
        AcceptsTab = true;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        FontFamily = new FontFamily("Microsoft YaHei UI, SimSun");
        FontSize = 14;
        Foreground = TryFindResource("PaperTextBrush") as Brush ?? Brushes.White;
        Background = TryFindResource("PaperBackgroundBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A));
        BorderThickness = new Thickness(0);
        Padding = new Thickness(40, 30, 40, 30);
        SelectionBrush = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x7A, 0xCC));

        TextChanged += OnTextChanged;

        // 拦截删除/剪切/复制命令：执行前先 Detach 选区内 GeoImageContainer 的事件，
        // 否则 WPF 创建删除撤销单元时 XamlWriter.Save 序列化 lambda 闭包会抛异常。
        // 使用 PreviewExecuted（隧道事件，在命令执行前触发，不阻断命令默认执行），
        // 不能用 CommandBindings.Add（会替代默认命令执行导致删除失效）。
        CommandManager.AddPreviewExecutedHandler(this, OnPreviewCommandExecuted);
        // 命令执行完毕后把临时 Detach / 清空的容器与公式恢复回来（见 RestoreTemporarilyDetached）
        CommandManager.AddExecutedHandler(this, OnCommandExecuted);

        // Word 风格右键菜单
        CreateEditorContextMenu();
    }

    /// <summary>
    /// 命令执行前预览处理：对删除/剪切/复制命令先 Detach 选区内 GeoImageContainer 事件。
    /// PreviewExecuted 是隧道事件，不设置 e.Handled，命令会继续走默认执行流程。
    /// 撤销/重做后也需要恢复事件和重新渲染。
    /// </summary>
    private void OnPreviewCommandExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        var cmd = e.Command;
        bool isCut = cmd == ApplicationCommands.Cut;
        bool isCopy = cmd == ApplicationCommands.Copy;
        bool isDelete = cmd == EditingCommands.Delete || cmd == EditingCommands.Backspace;
        bool isPaste = cmd == ApplicationCommands.Paste;
        bool isUndo = cmd == ApplicationCommands.Undo;
        bool isRedo = cmd == ApplicationCommands.Redo;

        // 撤销/重做后需要恢复所有 GeoImageContainer 事件、ContextMenu、Drawing 和公式渲染
        if (isUndo || isRedo)
        {
            _reattachAfterNextChange = true;
            return;
        }

        // 粘贴：检测剪贴板是否含标记文本（#geodata{...} 或 $...$）
        if (isPaste)
        {
            try
            {
                // 用 Clipboard.GetDataObject 获取所有格式，优先 Text/UnicodeText
                var data = Clipboard.GetDataObject();
                string? clipText = null;
                if (data != null)
                {
                    if (data.GetDataPresent(DataFormats.UnicodeText))
                        clipText = data.GetData(DataFormats.UnicodeText) as string;
                    else if (data.GetDataPresent(DataFormats.Text))
                        clipText = data.GetData(DataFormats.Text) as string;
                }

                if (!string.IsNullOrEmpty(clipText) && ContainsMarkup(clipText))
                {
                    // 先设置 e.Handled，防止 PasteMarkedText 异常导致 WPF 默认 Paste 执行
                    e.Handled = true;
                    try
                    {
                        PasteMarkedText(clipText);
                    }
                    catch (Exception ex)
                    {
                        // 解析失败时回退为纯文本插入，避免内容被静默丢弃
                        try { Selection.Text = clipText; } catch { }
                        MessageBox.Show($"粘贴内容解析失败，已按纯文本插入：{ex.Message}", "提示",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    return;
                }
            }
            catch { }
            _reattachAfterNextChange = true;
            return;
        }

        if (!isCut && !isCopy && !isDelete) return;

        // Backspace/Delete 无选区时：光标紧邻 GeoImageContainer 会导致删除时
        // WPF 撤销单元序列化容器而抛异常，需提前 Detach 相邻容器。
        if (isDelete && Selection.IsEmpty)
        {
            var dir = cmd == EditingCommands.Backspace
                ? LogicalDirection.Backward
                : LogicalDirection.Forward;
            var adjacent = CaretPosition.GetAdjacentElement(dir);
            if (adjacent is InlineUIContainer uic && uic.Child is GeoImageContainer gic)
            {
                gic.Detach();
                _temporarilyDetached.Add(gic);
                _reattachAfterNextChange = true;
            }
            return;
        }

        // 仅处理有选区的场景
        if (Selection.IsEmpty) return;

        // 检查选区是否包含 GeoImageContainer 或 FormulaRun
        bool hasSpecial = SelectionContainsGeoOrFormula(Selection.Start, Selection.End);

        if (isCopy && hasSpecial)
        {
            // 选区包含图片/公式：用标记文本复制，阻止 WPF 默认 XAML 序列化
            var markedText = SelectionToMarkedText(Selection.Start, Selection.End);
            try
            {
                Clipboard.SetData(DataFormats.Text, markedText);
            }
            catch { }
            e.Handled = true;
        }
        else if (isCut && hasSpecial)
        {
            // 选区包含图片/公式：用标记文本剪切
            var markedText = SelectionToMarkedText(Selection.Start, Selection.End);
            try
            {
                Clipboard.SetData(DataFormats.Text, markedText);
            }
            catch { }

            // 用 BeginChange/EndChange 合并 Detach + 删除为一个撤销单元
            BeginChange();
            try
            {
                // Detach 选区内的 GeoImageContainer（清除事件、ContextMenu、Image.Source）
                _temporarilyDetached.AddRange(DetachGeoContainersInRange(Selection.Start, Selection.End));
                // 清除选区内 FormulaInlineControl 的 Image.Source（避免撤销单元序列化失败）
                _temporarilyClearedFormulas.AddRange(ClearFormulaImagesInRange(Selection.Start, Selection.End));
                // 删除选区内容
                Selection.Text = "";
            }
            finally
            {
                EndChange();
            }
            _reattachAfterNextChange = true;
            e.Handled = true;
        }
        else if (isDelete)
        {
            _temporarilyDetached.AddRange(DetachGeoContainersInRange(Selection.Start, Selection.End));
            _temporarilyClearedFormulas.AddRange(ClearFormulaImagesInRange(Selection.Start, Selection.End));
            _reattachAfterNextChange = true;
        }
        else if (isCopy || isCut)
        {
            // 选区不含图片/公式：先 Detach 可能存在的容器（安全措施），让 WPF 默认执行。
            // 注意：遍历使用闭区间，可能波及"紧贴选区边界"的元素，
            // 因此这里必须把它们登记下来，等命令执行完毕后恢复（否则图片会停在空白状态）。
            _temporarilyDetached.AddRange(DetachGeoContainersInRange(Selection.Start, Selection.End));
            _temporarilyClearedFormulas.AddRange(ClearFormulaImagesInRange(Selection.Start, Selection.End));
            if (isCut) _reattachAfterNextChange = true;
        }
    }

    private bool _reattachAfterNextChange;

    /// <summary>本命令内被临时 Detach 的几何容器（命令执行完毕后需恢复）。</summary>
    private readonly List<GeoImageContainer> _temporarilyDetached = new();

    /// <summary>本命令内被临时清空 Image.Source 的公式控件（命令执行完毕后需重新渲染）。</summary>
    private readonly List<FormulaInlineControl> _temporarilyClearedFormulas = new();

    /// <summary>
    /// 命令执行完毕后的恢复钩子。
    /// 复制/剪切/删除前必须 Detach 容器、清空公式图片，否则 WPF 序列化 lambda 闭包会抛异常；
    /// 但若之后不恢复，命中选区边界（闭区间遍历所致）的图片会永久停在空白状态，
    /// 因此这里把临时清除的状态统一补回。
    /// </summary>
    private void OnCommandExecuted(object sender, ExecutedRoutedEventArgs e) => RestoreTemporarilyDetached();

    private void RestoreTemporarilyDetached()
    {
        if (_temporarilyDetached.Count == 0 && _temporarilyClearedFormulas.Count == 0) return;

        try
        {
            foreach (var c in _temporarilyDetached)
            {
                try
                {
                    c.RestoreForCopy();     // 恢复 Detach 时保存的 Image.Source 与 ContextMenu
                    c.EnsureContextMenu();
                    if (!c.HasEditHandler) ReattachGeoEvent(c);
                }
                catch { }
            }
            _temporarilyDetached.Clear();

            foreach (var fic in _temporarilyClearedFormulas)
            {
                try { fic.ReRender(_latexRenderer); } catch { }
            }
            _temporarilyClearedFormulas.Clear();
        }
        catch { }
    }

    /// <summary>
    /// 判断剪贴板文本是否含本程序定义的标记：几何 JSON（#geodata{...}）或成对的 $...$ 公式。
    /// 早期实现仅凭"含 $ 字符"就接管粘贴，会把"价格 $100"之类的普通文本误当作公式处理，
    /// 因此这里要求出现非空的成对定界符。
    /// </summary>
    private static bool ContainsMarkup(string text)
    {
        if (text.Contains(GeoMark, StringComparison.Ordinal)) return true;

        int idx = 0;
        while (idx < text.Length)
        {
            int open = text.IndexOf('$', idx);
            if (open < 0) return false;

            // $$...$$ 显示公式
            if (open + 1 < text.Length && text[open + 1] == '$')
            {
                int close = text.IndexOf("$$", open + 2, StringComparison.Ordinal);
                if (close < 0) { idx = open + 2; continue; }
                if (!string.IsNullOrWhiteSpace(text[(open + 2)..close])) return true;
                idx = close + 2;
                continue;
            }

            // $...$ 内联公式
            int end = text.IndexOf('$', open + 1);
            if (end < 0) return false;
            if (end == open + 1) { idx = end + 1; continue; }
            if (!string.IsNullOrWhiteSpace(text[(open + 1)..end])) return true;
            idx = end + 1;
        }
        return false;
    }

    /// <summary>
    /// 检查选区内是否包含 GeoImageContainer 或 FormulaInlineControl。
    /// </summary>
    private bool SelectionContainsGeoOrFormula(TextPointer selStart, TextPointer selEnd)
    {
        try
        {
            var pos = selStart;
            while (pos != null && pos.CompareTo(selEnd) < 0)
            {
                var el = pos.GetAdjacentElement(LogicalDirection.Forward);
                if (el is InlineUIContainer uic
                    && (uic.Child is GeoImageContainer || uic.Child is FormulaInlineControl))
                    return true;
                pos = pos.GetNextContextPosition(LogicalDirection.Forward);
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// 对选区内所有 GeoImageContainer 调用 Detach，返回被 Detach 的容器列表（供 Copy 后恢复）。
    /// </summary>
    private List<GeoImageContainer> DetachGeoContainersInRange(TextPointer start, TextPointer end)
    {
        var containers = new List<GeoImageContainer>();
        try
        {
            var pos = start;
            while (pos != null && pos.CompareTo(end) <= 0)
            {
                var el = pos.GetAdjacentElement(LogicalDirection.Forward);
                if (el is InlineUIContainer uic && uic.Child is GeoImageContainer gic)
                {
                    gic.Detach();
                    containers.Add(gic);
                }
                pos = pos.GetNextContextPosition(LogicalDirection.Forward);
            }
        }
        catch { }
        return containers;
    }

    /// <summary>
    /// 清除选区内所有 FormulaInlineControl 的 Image.Source。
    /// RenderTargetBitmap 不可由 XamlWriter 序列化，剪切/删除前清除避免撤销单元损坏。
    /// </summary>
    private List<FormulaInlineControl> ClearFormulaImagesInRange(TextPointer start, TextPointer end)
    {
        var cleared = new List<FormulaInlineControl>();
        try
        {
            var pos = start;
            while (pos != null && pos.CompareTo(end) <= 0)
            {
                var el = pos.GetAdjacentElement(LogicalDirection.Forward);
                if (el is InlineUIContainer uic && uic.Child is FormulaInlineControl fic)
                {
                    if (fic.Child is Image img && img.Source != null)
                    {
                        img.Source = null;
                        cleared.Add(fic);
                    }
                }
                pos = pos.GetNextContextPosition(LogicalDirection.Forward);
            }
        }
        catch { }
        return cleared;
    }

    /// <summary>重新连接单个 GeoImageContainer 的双击编辑事件</summary>
    private void ReattachGeoEvent(GeoImageContainer c)
    {
        c.RequestEdit += (container) =>
        {
            if (Application.Current.MainWindow is MainWindow mw)
                mw.HandleGeoEditRequest(container);
        };
    }

    /// <summary>文档变更后扫描并重连所有未订阅事件的 GeoImageContainer（粘贴/撤销/重做场景）</summary>
    private void ReattachAllGeoEvents()
    {
        try
        {
            // 统一走 DocumentTraversal：此前这里用的是本地副本，缺 Table 分支、且只看 Paragraph 的直接
            // 子项不递归 Span。后果是位于表格内或被格式（Span）包裹的几何图，粘贴/撤销后事件不会被重连，
            // 表现为双击无法进入编辑。
            var all = DocumentTraversal
                .EnumerateContainers<GeoImageContainer>(Document)
                .ToList();

            foreach (var c in all)
            {
                // 恢复 Drawing（粘贴/撤销后 Image.Source 可能为空）
                c.RestoreAfterPaste();

                // 恢复 ContextMenu（粘贴/撤销后可能为 null）
                c.EnsureContextMenu();

                // 检查是否已订阅（Detach 后未订阅的需重连）
                if (!c.HasEditHandler)
                    ReattachGeoEvent(c);
            }

            // 重新渲染所有公式（粘贴/撤销后 Image.Source 可能为空）
            ReRenderFormulasAfterPaste();
        }
        catch { }
    }

    /// <summary>粘贴/撤销后重新渲染所有公式（Image.Source 可能丢失或损坏）</summary>
    private void ReRenderFormulasAfterPaste()
    {
        try
        {
            // 无脑重新渲染所有公式（撤销后 Image.Source 可能存在但已损坏）
            foreach (var fic in DocumentTraversal.EnumerateContainers<FormulaInlineControl>(Document))
            {
                try { fic.ReRender(_latexRenderer); }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// 监听文本变化，检测 $...$ 配对时自动渲染公式
    /// </summary>
    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isProcessing) return;

        // 粘贴/剪切后重连未订阅事件的 GeoImageContainer
        if (_reattachAfterNextChange)
        {
            _reattachAfterNextChange = false;
            ReattachAllGeoEvents();
        }

        // 只在新输入了 $ 时检查
        var changes = e.Changes;
        bool hasInsert = false;
        foreach (var ch in changes)
        {
            if (ch.AddedLength > 0) { hasInsert = true; break; }
        }
        if (!hasInsert) return;

        TryRenderFormulaOnDollar();
    }

    // ===== Word 风格右键菜单 =====

    /// <summary>
    /// 创建编辑器右键菜单（类似 Word）：
    /// 撤销/重做、剪切/复制/粘贴、字号、字体、加粗/斜体/下划线、对齐
    /// </summary>
    private void CreateEditorContextMenu()
    {
        var menu = new ContextMenu();

        // 撤销 / 重做
        var miUndo = new MenuItem { Header = "撤销(_U)", Command = ApplicationCommands.Undo };
        var miRedo = new MenuItem { Header = "重做(_R)", Command = ApplicationCommands.Redo };
        menu.Items.Add(miUndo);
        menu.Items.Add(miRedo);
        menu.Items.Add(new Separator());

        // 剪切 / 复制 / 粘贴
        var miCut = new MenuItem { Header = "剪切(_T)", Command = ApplicationCommands.Cut };
        var miCopy = new MenuItem { Header = "复制(_C)", Command = ApplicationCommands.Copy };
        var miPaste = new MenuItem { Header = "粘贴(_P)", Command = ApplicationCommands.Paste };
        menu.Items.Add(miCut);
        menu.Items.Add(miCopy);
        menu.Items.Add(miPaste);
        menu.Items.Add(new Separator());

        // 字号子菜单
        var miFontSize = new MenuItem { Header = "字号(_S)" };
        foreach (var size in new[] { "10", "12", "14", "16", "18", "20", "24", "28", "32", "36" })
        {
            var item = new MenuItem { Header = size };
            var sz = double.Parse(size);
            item.Click += (s, e) => SetFontSize(sz);
            miFontSize.Items.Add(item);
        }
        menu.Items.Add(miFontSize);

        // 字体子菜单
        var miFontFamily = new MenuItem { Header = "字体(_F)" };
        foreach (var fam in new[] { "宋体", "黑体", "楷体", "仿宋", "Microsoft YaHei UI", "Times New Roman", "Cambria Math" })
        {
            var item = new MenuItem { Header = fam };
            var f = fam;
            item.Click += (s, e) => SetFontFamily(f);
            miFontFamily.Items.Add(item);
        }
        menu.Items.Add(miFontFamily);
        menu.Items.Add(new Separator());

        // 加粗 / 斜体 / 下划线
        var miBold = new MenuItem { Header = "加粗(_B)", Command = EditingCommands.ToggleBold };
        var miItalic = new MenuItem { Header = "斜体(_I)", Command = EditingCommands.ToggleItalic };
        var miUnderline = new MenuItem { Header = "下划线(_U)", Command = EditingCommands.ToggleUnderline };
        menu.Items.Add(miBold);
        menu.Items.Add(miItalic);
        menu.Items.Add(miUnderline);
        menu.Items.Add(new Separator());

        // 对齐
        var miAlign = new MenuItem { Header = "段落对齐(_A)" };
        var miAlignLeft = new MenuItem { Header = "左对齐" };
        miAlignLeft.Click += (s, e) => AlignLeft();
        var miAlignCenter = new MenuItem { Header = "居中" };
        miAlignCenter.Click += (s, e) => AlignCenter();
        var miAlignRight = new MenuItem { Header = "右对齐" };
        miAlignRight.Click += (s, e) => AlignRight();
        var miAlignJustify = new MenuItem { Header = "两端对齐" };
        miAlignJustify.Click += (s, e) => AlignJustify();
        miAlign.Items.Add(miAlignLeft);
        miAlign.Items.Add(miAlignCenter);
        miAlign.Items.Add(miAlignRight);
        miAlign.Items.Add(miAlignJustify);
        menu.Items.Add(miAlign);

        ContextMenu = menu;
    }

    /// <summary>
    /// 检查光标前是否有未配对的$，如果有则渲染公式
    /// 支持 $...$ (内联) 和 $$...$$ (显示) 两种语法
    /// </summary>
    private void TryRenderFormulaOnDollar()
    {
        if (_isProcessing) return;

        var caret = CaretPosition;
        if (caret == null) return;

        var paragraph = caret.Paragraph;
        if (paragraph == null) return;

        // 从段落开头到光标位置获取文本
        var start = paragraph.ContentStart;
        var end = CaretPosition;
        var textRange = new TextRange(start, end);
        string text = textRange.Text;

        if (string.IsNullOrEmpty(text)) return;

        // 光标前最后一个字符必须是 $
        if (text[^1] != '$') return;

        int openOffset;
        int closeOffset = text.Length; // 包含最后的$
        string latex;
        bool isDisplay;

        // 判断当前是否为 $$ 结尾（显示模式结束）
        bool endsWithDoubleDollar = text.Length >= 2 && text[^2] == '$';

        if (endsWithDoubleDollar)
        {
            // 可能是 $$...$$ 的结束。向前查找配对的起始 $$
            // 但要排除起始$$本身就是结尾$$一部分的情况（刚输入$$还没内容）
            string before = text.Substring(0, text.Length - 2);
            int idx = before.LastIndexOf("$$", StringComparison.Ordinal);
            if (idx < 0)
            {
                // 没有 $$ 起始，但当前是 $$，检查是否是内联$误判
                // 这种情况：光标前是 $$，但没有 $$ 开始，退回不处理
                return;
            }
            isDisplay = true;
            openOffset = idx;
            latex = before.Substring(idx + 2);
        }
        else
        {
            // 单个 $ 结尾：可能是内联 $...$ 的结束，也可能是 $$...$$ 结束的第一个$
            // 关键：需要检查前面是否有未闭合的 $$ 起始
            string before = text.Substring(0, text.Length - 1);

            // 检查是否处于 $$...$$ 中（尚未输入第二个结束$）
            // 统计 before 中 $$ 的数量，若为奇数则说明有未闭合的 $$
            int ddCount = CountOccurrences(before, "$$");
            if (ddCount % 2 == 1)
            {
                // 有未闭合的 $$，当前 $ 是结束$$的第一个，等待第二个$再渲染
                return;
            }

            // 普通 $...$ 内联公式
            int idx = before.LastIndexOf('$');
            if (idx < 0) return;
            // 确保找到的 $ 不是 $$ 的一部分
            if (idx > 0 && before[idx - 1] == '$') return;
            isDisplay = false;
            openOffset = idx;
            latex = before.Substring(idx + 1);
        }

        if (string.IsNullOrWhiteSpace(latex)) return;

        _isProcessing = true;
        try
        {
            var (openPtr, closePtr) = FindTextPositions(paragraph, openOffset, closeOffset);
            if (openPtr != null && closePtr != null)
            {
                // 删除 $...$ 或 $$...$$ 文本（包括$符号）
                var range = new TextRange(openPtr, closePtr);
                range.Text = "";

                // 在openPtr位置插入FormulaRun
                var formula = new FormulaRun(latex, _latexRenderer, openPtr, isDisplay);
                // 在公式后插入空格
                var afterFormula = formula.ContentEnd;
                var space = new Run(" ", afterFormula);
                CaretPosition = space.ContentEnd;
            }
        }
        catch
        {
            // 忽略错误，保持原始文本
        }
        finally
        {
            _isProcessing = false;
        }
    }

    private static int CountOccurrences(string s, string sub)
    {
        int count = 0;
        int idx = 0;
        while ((idx = s.IndexOf(sub, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += sub.Length;
        }
        return count;
    }

    /// <summary>
    /// 在段落中查找文本偏移量对应的TextPointer
    /// 关键修复：使用GetPositionAtOffset精确定位到文本run内的字符位置
    /// </summary>
    private (TextPointer?, TextPointer?) FindTextPositions(Paragraph paragraph, int openOffset, int closeOffset)
    {
        TextPointer? openPtr = null;
        TextPointer? closePtr = null;

        var ptr = paragraph.ContentStart;
        int charIndex = 0;

        while (ptr != null && ptr.CompareTo(paragraph.ContentEnd) <= 0 && (openPtr == null || closePtr == null))
        {
            if (ptr.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                string text = ptr.GetTextInRun(LogicalDirection.Forward);
                int runLen = text.Length;
                int runStart = charIndex;
                int runEnd = charIndex + runLen;

                // 使用GetPositionAtOffset精确定位到run内的字符
                if (openPtr == null && openOffset >= runStart && openOffset < runEnd)
                {
                    openPtr = ptr.GetPositionAtOffset(openOffset - runStart, LogicalDirection.Forward);
                }
                if (closePtr == null && closeOffset >= runStart && closeOffset <= runEnd)
                {
                    closePtr = ptr.GetPositionAtOffset(closeOffset - runStart, LogicalDirection.Forward);
                }

                charIndex = runEnd;
            }
            ptr = ptr.GetNextContextPosition(LogicalDirection.Forward);
        }

        closePtr ??= paragraph.ContentEnd;
        return (openPtr, closePtr);
    }

    /// <summary>
    /// 在当前光标位置插入LaTeX公式
    /// </summary>
    public void InsertFormula(string latex)
    {
        var pos = CaretPosition;
        var formula = new FormulaRun(latex, _latexRenderer, pos);
        var afterFormula = formula.ContentEnd;
        var space = new Run(" ", afterFormula);
        CaretPosition = space.ContentEnd;
        Focus();
    }

    /// <summary>
    /// 在当前光标位置插入图像（透明背景融合模式）
    /// </summary>
    public void InsertImage(string filePath)
    {
        try
        {
            // 用文件流加载：UriSource 会把路径中的 '#'、'%' 等字符当作 URI 语法解析，
            // 含这类字符的图片路径会加载失败，改为直接读文件流更稳妥。
            BitmapImage bitmap;
            using (var fs = File.OpenRead(filePath))
            {
                bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad; // OnLoad 会在 EndInit 时读完整流
                bitmap.StreamSource = fs;
                bitmap.EndInit();
            }
            bitmap.Freeze();

            var image = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                Width = Math.Min(bitmap.Width, 400),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2),
            };

            var container = new InlineUIContainer(image, CaretPosition);
            var space = new Run(" ", container.ContentEnd);
            CaretPosition = space.ContentEnd;
            Focus();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"插入图像失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 在当前光标位置插入Drawing图像（用于几何编辑器输出）
    /// 使用可缩放、可双击编辑的GeoImageContainer
    /// 注意：编辑器打开对话框后会失去焦点，CaretPosition可能失效，
    /// 所以在打开对话框前应保存插入位置，这里使用传入的insertPosition
    /// </summary>
    public void InsertDrawing(DrawingImage drawingImage, double width = 400, GeometryEditData? editData = null)
    {
        var container = new GeoImageContainer();
        // 必须在构造后设置Drawing，避免构造函数中的空DrawingImage覆盖
        container.Drawing = drawingImage;
        container.EditData = editData;

        // 连接双击编辑事件 - 通过Application.Current查找MainWindow
        container.RequestEdit += (c) =>
        {
            if (Application.Current.MainWindow is MainWindow mw)
            {
                mw.HandleGeoEditRequest(c);
            }
        };

        // 获取有效插入位置 - 如果CaretPosition失效则追加到文档末尾
        TextPointer insertPos = CaretPosition;
        if (insertPos == null || !insertPos.IsInSameDocument(Document.ContentStart))
        {
            insertPos = Document.ContentEnd;
        }

        // 创建居中的段落来承载图片，确保位置正确
        var para = new Paragraph
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0),
        };

        // 在当前段落之后插入新段落
        var currentPara = insertPos.Paragraph;
        if (currentPara != null)
        {
            // 在当前段落后插入新段落
            var newPara = currentPara.ContentEnd.InsertParagraphBreak();
            // newPara现在指向新段落的开始
            // 将新段落设置为居中
            newPara.Paragraph.TextAlignment = TextAlignment.Center;
            newPara.Paragraph.Margin = new Thickness(0);
            // 在新段落中插入图片
            var inline = new InlineUIContainer(container, newPara);
            var space = new Run(" ", inline.ContentEnd);
            CaretPosition = space.ContentEnd;
        }
        else
        {
            // 没有当前段落，直接添加到文档
            para.Inlines.Add(new InlineUIContainer(container));
            para.Inlines.Add(new Run(" "));
            Document.Blocks.Add(para);
            CaretPosition = para.ContentEnd;
        }

        Focus();
    }

    /// <summary>
    /// 双击编辑几何图形时，找到文档中的GeoImageContainer并替换其内容
    /// </summary>
    public GeoImageContainer? FindGeoContainerAtCaret()
    {
        var pos = CaretPosition;
        // 向前后查找最近的InlineUIContainer
        var forward = pos.GetAdjacentElement(LogicalDirection.Forward);
        var backward = pos.GetAdjacentElement(LogicalDirection.Backward);

        if (forward is InlineUIContainer fuc && fuc.Child is GeoImageContainer fc)
            return fc;
        if (backward is InlineUIContainer buc && buc.Child is GeoImageContainer bc)
            return bc;

        return null;
    }

    // ===== 格式化命令 =====

    public void ToggleBold() => EditingCommands.ToggleBold.Execute(null, this);
    public void ToggleItalic() => EditingCommands.ToggleItalic.Execute(null, this);
    public void ToggleUnderline() => EditingCommands.ToggleUnderline.Execute(null, this);

    public void SetFontSize(double size)
    {
        Selection.ApplyPropertyValue(FontSizeProperty, size);
    }

    public void SetFontFamily(string family)
    {
        Selection.ApplyPropertyValue(FontFamilyProperty, new FontFamily(family));
    }

    public void AlignLeft()
    {
        Selection.ApplyPropertyValue(Paragraph.TextAlignmentProperty, TextAlignment.Left);
    }

    public void AlignCenter()
    {
        Selection.ApplyPropertyValue(Paragraph.TextAlignmentProperty, TextAlignment.Center);
    }

    public void AlignRight()
    {
        Selection.ApplyPropertyValue(Paragraph.TextAlignmentProperty, TextAlignment.Right);
    }

    public void AlignJustify()
    {
        Selection.ApplyPropertyValue(Paragraph.TextAlignmentProperty, TextAlignment.Justify);
    }

    /// <summary>
    /// 保存文档为XAML
    /// </summary>
    public void SaveDocument(string filePath)
    {
        var range = new TextRange(Document.ContentStart, Document.ContentEnd);
        using var stream = File.Create(filePath);
        range.Save(stream, DataFormats.Xaml);
    }

    /// <summary>
    /// 加载文档（XAML 格式）。
    /// 加载前做安全校验：XAML 反序列化可按指令实例化任意类型，
    /// 必须拒绝外部命名空间/程序集、ObjectDataProvider、x:Static 等危险构造。
    /// </summary>
    public void LoadDocument(string filePath)
    {
        // ReadAllText 会按 BOM 自动识别编码（无 BOM 时按 UTF-8），再统一转成 UTF-8 流交给 XamlReader
        var xaml = File.ReadAllText(filePath);
        XamlGuard.Validate(xaml, "文档 XAML");

        var range = new TextRange(Document.ContentStart, Document.ContentEnd);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xaml));
        range.Load(stream, DataFormats.Xaml);
    }

    // ===== 分页提示 =====
    // 在设置了BreakPageBefore的段落顶部绘制虚线，让用户看到分页位置
    private static readonly Pen _pageBreakPen = CreatePageBreakPen();
    private static readonly Brush _pageBreakTextBrush = new SolidColorBrush(Color.FromArgb(0x80, 0x99, 0x99, 0x99));

    private static Pen CreatePageBreakPen()
    {
        var p = new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0xCC, 0xCC, 0xCC)), 1)
        {
            DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
        };
        p.Freeze();
        return p;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        // 绘制分页提示线
        try
        {
            DrawPageBreakIndicators(drawingContext);
        }
        catch { }
    }

    /// <summary>
    /// 在每个BreakPageBefore段落顶部绘制虚线分页提示
    /// </summary>
    private void DrawPageBreakIndicators(DrawingContext dc)
    {
        if (Document == null) return;
        double viewWidth = ViewportWidth > 0 ? ViewportWidth : ActualWidth;

        foreach (var block in Document.Blocks)
        {
            if (block is Paragraph para && para.BreakPageBefore)
            {
                // 获取段落起始位置在屏幕上的坐标
                var start = para.ContentStart;
                var rect = start.GetCharacterRect(LogicalDirection.Forward);
                if (rect.IsEmpty) continue;

                double y = rect.Top;
                // 只绘制可视区域内的分页线
                if (y < 0 || y > ViewportHeight + 50) continue;

                // 绘制虚线
                dc.DrawLine(_pageBreakPen, new Point(0, y), new Point(viewWidth, y));

                // 绘制"分页"标签
                var label = new FormattedText(
                    "——— 分页 ———",
                    System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    11,
                    _pageBreakTextBrush,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(label, new Point(viewWidth / 2 - label.Width / 2, y + 2));
            }
        }
    }

    // ===== 标记文本复制粘贴（绕过 WPF XAML 序列化，用纯文本+标记重建图片/公式） =====

    /// <summary>
    /// 是否启用粘贴调试日志。
    /// 现在统一转发到 <see cref="AppLog.Enabled"/>（由"帮助 - 日志"菜单控制），
    /// 保留本属性是为了不改动既有调用点。
    /// 注意：开启后会把完整的粘贴文本写入日志，属于用户内容落盘，仅在排障时打开。
    /// </summary>
    public static bool PasteDebugLogEnabled
    {
        get => AppLog.Enabled;
        set => AppLog.Enabled = value;
    }

    /// <summary>几何图片标记前缀（内部放 JSON）</summary>
    private const string GeoMark = "#geodata{";

    /// <summary>
    /// 将选区转为带标记的纯文本。
    /// 几何图片 → #geodata{JSON}
    /// 公式 → $latex$ 或 $$latex$$
    /// 普通文字 → 原样
    /// 段落分隔 → \n
    /// </summary>
    private string SelectionToMarkedText(TextPointer selStart, TextPointer selEnd)
    {
        var sb = new StringBuilder();
        var pos = selStart;
        bool firstPara = true;

        while (pos != null && pos.CompareTo(selEnd) < 0)
        {
            var para = pos.Paragraph;
            if (para == null) break;

            if (!firstPara) sb.Append('\n');
            firstPara = false;

            // 遍历段落中的 Inlines
            foreach (var inline in para.Inlines)
            {
                var inlineStart = inline.ContentStart;
                var inlineEnd = inline.ContentEnd;

                // 跳过选区之外的 Inline
                if (inlineEnd.CompareTo(selStart) <= 0) continue;
                if (inlineStart.CompareTo(selEnd) >= 0) break;

                if (inline is InlineUIContainer uic)
                {
                    if (uic.Child is GeoImageContainer gic
                        && !string.IsNullOrEmpty(gic.SerializedEditData))
                    {
                        sb.Append("#geodata{");
                        sb.Append(gic.SerializedEditData);
                        sb.Append('}');
                    }
                    else if (uic.Child is FormulaInlineControl fic)
                    {
                        var delim = fic.IsDisplayMode ? "$$" : "$";
                        sb.Append(delim);
                        sb.Append(fic.Latex);
                        sb.Append(delim);
                    }
                }
                else if (inline is Run run)
                {
                    // 直接读取 Run.Text 避免 TextRange.Text 规范化空白（丢失前导空格）
                    var runText = run.Text;
                    if (string.IsNullOrEmpty(runText)) continue;

                    // 截取选区与 Run 的交集位置
                    var s = inlineStart.CompareTo(selStart) > 0 ? inlineStart : selStart;
                    var e = inlineEnd.CompareTo(selEnd) < 0 ? inlineEnd : selEnd;

                    if (s.CompareTo(e) >= 0) continue;

                    // 用 GetTextInRun 读取原始文本（不经过 Run.Text 属性，避免任何规范化）
                    // GetTextInRun 返回从指定位置到 Run 末尾的文本
                    var textFromS = s.GetTextInRun(LogicalDirection.Forward);
                    var textFromE = e.GetTextInRun(LogicalDirection.Forward);

                    // textFromS 比 textFromE 多出的前缀就是 [s, e) 区间的文本
                    if (textFromS.Length > textFromE.Length)
                    {
                        int len = textFromS.Length - textFromE.Length;
                        sb.Append(textFromS, 0, len);
                    }
                }
                else
                {
                    // 其他类型 Inline（如 Span）：用 TextRange 兜底
                    var s = inlineStart.CompareTo(selStart) > 0 ? inlineStart : selStart;
                    var e = inlineEnd.CompareTo(selEnd) < 0 ? inlineEnd : selEnd;
                    sb.Append(new TextRange(s, e).Text);
                }
            }

            // 移动到下一段
            var paraEnd = para.ContentEnd;
            if (paraEnd.CompareTo(selEnd) >= 0) break;
            pos = paraEnd.GetNextInsertionPosition(LogicalDirection.Forward);
        }

        return sb.ToString();
    }

    /// <summary>
    /// 解析标记文本并在光标位置插入。
    /// 检测 #geodata{...}（几何图片）、$...$（内联公式）、$$...$$（显示公式）。
    /// 不含标记的文本作为普通 Run 插入。支持跨行标记。
    /// 用全局扫描方式处理整个文本，\n 触发段落分隔。
    /// </summary>
    private void PasteMarkedText(string text)
    {
        Focus();

        // 诊断日志：记录原始粘贴文本（仅在开启调试日志时落盘；内容含用户正文）
        AppLog.Debug($"PasteMarkedText: len={text.Length}\n{text}\n----");

        // 用 BeginChange/EndChange 合并所有插入为一个撤销单元
        BeginChange();
        try
        {
            // 如果有选区，先删除
            if (!Selection.IsEmpty)
                Selection.Text = "";

            var pos = CaretPosition;
            // 规范化换行
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");

            int i = 0;
            var textBuf = new StringBuilder();

            while (i < text.Length)
            {
                // 换行：先刷新文本缓冲，再创建新段落
                if (text[i] == '\n')
                {
                    pos = FlushTextBuffer(pos, textBuf);
                    try
                    {
                        var newParaEnd = pos.InsertParagraphBreak();
                        pos = newParaEnd;
                    }
                    catch { }
                    i++;
                    continue;
                }

                // 检测 #geodata{
                if (text.IndexOf("#geodata{", i, StringComparison.Ordinal) == i)
                {
                    int jsonStart = i + 9;
                    int depth = 1;
                    int j = jsonStart;
                    while (j < text.Length && depth > 0)
                    {
                        if (text[j] == '{') depth++;
                        else if (text[j] == '}') depth--;
                        if (depth > 0) j++;
                    }
                    if (depth == 0)
                    {
                        pos = FlushTextBuffer(pos, textBuf);
                        var json = text.Substring(jsonStart, j - jsonStart);
                        try
                        {
                            var container = GeoImageContainer.CreateFromJson(json);
                            if (container != null)
                            {
                                container.RequestEdit += (c) =>
                                {
                                    if (Application.Current.MainWindow is MainWindow mw)
                                        mw.HandleGeoEditRequest(c);
                                };
                                var uic = new InlineUIContainer(container, pos);
                                pos = uic.ContentEnd;
                            }
                        }
                        catch (Exception ex)
                        {
                            // 过去这里是静默丢弃：用户只看到"粘贴后几何图不见了"，没有任何线索。
                            AppLog.Warn($"粘贴几何图失败，该图形已丢弃（数据长度 {json.Length}）", ex);
                            MainWindow.NotifyStatus($"粘贴失败：几何图数据无法解析（{ex.Message}）");
                        }
                        i = j + 1;
                        continue;
                    }
                }

                // 检测 $$...$$（显示公式）
                if (i + 1 < text.Length && text[i] == '$' && text[i + 1] == '$')
                {
                    int endIdx = text.IndexOf("$$", i + 2, StringComparison.Ordinal);
                    if (endIdx > 0)
                    {
                        pos = FlushTextBuffer(pos, textBuf);
                        var latex = text.Substring(i + 2, endIdx - i - 2);
                        if (!string.IsNullOrEmpty(latex))
                        {
                            try
                            {
                                var formula = new FormulaRun(latex, _latexRenderer, pos, true);
                                pos = formula.ContentEnd;
                            }
                            catch (Exception ex)
                            {
                                AppLog.Warn($"粘贴显示公式失败，已丢弃该公式（LaTeX 长度 {latex.Length}）", ex);
                                MainWindow.NotifyStatus($"粘贴失败：公式无法渲染（{ex.Message}）");
                            }
                        }
                        i = endIdx + 2;
                        continue;
                    }
                }

                // 检测 $...$（内联公式）
                if (text[i] == '$')
                {
                    int endIdx = text.IndexOf("$", i + 1, StringComparison.Ordinal);
                    if (endIdx > i + 1 && (endIdx + 1 >= text.Length || text[endIdx + 1] != '$'))
                    {
                        pos = FlushTextBuffer(pos, textBuf);
                        var latex = text.Substring(i + 1, endIdx - i - 1);
                        if (!string.IsNullOrEmpty(latex))
                        {
                            try
                            {
                                var formula = new FormulaRun(latex, _latexRenderer, pos, false);
                                pos = formula.ContentEnd;
                            }
                            catch (Exception ex)
                            {
                                AppLog.Warn($"粘贴内联公式失败，已丢弃该公式（LaTeX 长度 {latex.Length}）", ex);
                                MainWindow.NotifyStatus($"粘贴失败：公式无法渲染（{ex.Message}）");
                            }
                        }
                        i = endIdx + 1;
                        continue;
                    }
                }

                // 普通字符：加入缓冲，等遇到标记或换行时统一插入
                textBuf.Append(text[i]);
                i++;
            }

            // 刷新剩余文本
            pos = FlushTextBuffer(pos, textBuf);

            CaretPosition = pos;
        }
        finally
        {
            EndChange();
        }
    }

    /// <summary>
    /// 将文本缓冲区作为 Run 插入到 pos，返回插入后的位置。空缓冲不插入。
    /// </summary>
    private TextPointer FlushTextBuffer(TextPointer pos, StringBuilder buf)
    {
        if (buf.Length == 0) return pos;
        var textPart = buf.ToString();
        buf.Clear();
        // 诊断日志：记录插入的文本（仅在开启调试日志时落盘）
        AppLog.Debug($"FlushTextBuffer: len={textPart.Length}, text=「{textPart}」");
        var run = new Run(textPart, pos);
        return run.ContentEnd;
    }
}
