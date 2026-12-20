using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;

namespace MathPaperGenerator.Services;

/// <summary>
/// 文档"打印 / 导出友好"渲染作用域。
///
/// 背景：编辑器使用深色主题，正文为浅灰（#E8E8F0 等）、内联公式与几何图也是浅色位图。
/// 直接把这些内容打印到白纸上几乎看不见文字与图形——这正是"直接打印看不清"的根因，
/// 也是亮色 PDF 导出必须重新着色的原因。
///
/// 本作用域在进入时把文档临时切换为：
///   1. 白底 + 深色文字（块背景、内联文字颜色统一转为黑色）；
///   2. 所有内联公式用黑色重新渲染位图；
///   3. 所有几何图用黑色线条重新渲染；
///   4. 隐藏公式/几何图容器的编辑态半透明底与边框；
///   5. 可选地把纸张尺寸（页宽/页高/栏宽/页内边距）切到目标页面尺寸。
///
/// <see cref="Dispose"/> 会逐项完整还原，保证编辑界面与文档状态不受影响。
/// 打印与 PDF 亮色导出共用本实现，避免两处逻辑不一致。
/// </summary>
internal sealed class DocumentRenderScope : IDisposable
{
    private readonly FlowDocument _doc;

    private readonly Brush? _docBackground;
    private readonly double _origPageWidth;
    private readonly double _origPageHeight;
    private readonly double _origColumnWidth;
    private readonly Thickness _origPagePadding;
    private readonly bool _pageSizeChanged;

    private readonly List<(Block block, Brush background)> _blockBackgrounds = new();
    private readonly List<(Inline inline, Brush foreground)> _inlineForegrounds = new();
    private readonly List<(Border border, Brush background, Thickness thickness, Brush borderBrush)> _borderStyles = new();
    private readonly List<(GeoImageContainer container, ImageSource? source)> _geoImages = new();
    private readonly List<(FormulaInlineControl control, ImageSource? source, bool wasCodeView)> _formulas = new();

    private bool _disposed;

    /// <summary>准备/还原过程中的失败次数，详见 <see cref="NoteFailure"/>。</summary>
    private int _failureCount;

    /// <summary>失败详情（有上限，避免极端情况下无限增长）。</summary>
    private readonly List<string> _failureDetails = new();

    private const int MaxFailureDetails = 5;

    /// <summary>本次作用域内"不影响主流程、但会让导出结果与预期不符"的失败次数。</summary>
    public int FailureCount => _failureCount;

    /// <summary>
    /// 记录一次失败。
    ///
    /// <para>本类的契约是"绝不把异常抛给调用方"（理由见 <see cref="Apply"/> 中的说明），
    /// 所以失败只能被记录而不能被抛出。</para>
    ///
    /// <para>但"什么都不留下"正是过去的问题所在：某个公式没能换成黑色时，
    /// 导出结果里它就是浅灰的、白底上几乎看不见，而用户和开发者都无从判断原因。</para>
    /// </summary>
    private void NoteFailure(string what, Exception ex)
    {
        _failureCount++;

        if (_failureDetails.Count < MaxFailureDetails)
            _failureDetails.Add($"{what}: {ex.Message}");
    }

    /// <summary>
    /// 当前处于活动状态的作用域（正常流程下同时只会有一个）。
    /// 用于兜底：若上一次进入的作用域因异常没有被释放，
    /// 文档会一直停留在"白底黑字 / 隐藏边框 / 改了页面尺寸"的状态，
    /// 表现为"导出后文字看不见了"。下次进入前先强制还原即可自愈。
    /// </summary>
    private static DocumentRenderScope? _active;

    private DocumentRenderScope(FlowDocument doc, double pageWidth, double pageHeight, Thickness? pagePadding)
    {
        _doc = doc;
        _docBackground = doc.Background;
        _origPageWidth = doc.PageWidth;
        _origPageHeight = doc.PageHeight;
        _origColumnWidth = doc.ColumnWidth;
        _origPagePadding = doc.PagePadding;

        if (pageWidth > 0 && pageHeight > 0)
        {
            _pageSizeChanged = true;
            doc.PageWidth = pageWidth;
            doc.PageHeight = pageHeight;
            doc.ColumnWidth = pageWidth;
            doc.PagePadding = pagePadding ?? new Thickness(0);
        }
    }

    /// <summary>
    /// 进入打印/导出友好的渲染状态。
    /// </summary>
    /// <param name="doc">目标文档</param>
    /// <param name="lightMode">是否切换为白底黑字（打印与亮色导出应为 true）</param>
    /// <param name="pageWidth">目标页宽（DIP）；&gt;0 且 pageHeight&gt;0 时才调整纸张尺寸</param>
    /// <param name="pageHeight">目标页高（DIP）</param>
    /// <param name="pagePadding">页内边距，默认 0</param>
    public static DocumentRenderScope Apply(FlowDocument doc, bool lightMode,
        double pageWidth = 0, double pageHeight = 0, Thickness? pagePadding = null)
    {
        // 兜底自愈：上次的作用域若因异常未被释放，先把文档还原回编辑状态
        var leaked = Interlocked.Exchange(ref _active, null);
        leaked?.Dispose();

        var scope = new DocumentRenderScope(doc, pageWidth, pageHeight, pagePadding);
        _active = scope;

        // 整个准备过程都不允许把异常抛给调用方：
        // 否则调用方拿不到 scope（using 的 Dispose 不会执行），
        // 文档就会永久停留在"白底黑字 / 边框被隐藏"的半成品状态。
        List<InlineUIContainer> containers;
        try
        {
            containers = DocumentTraversal.EnumerateContainers(doc).ToList();
        }
        catch (Exception ex)
        {
            scope.NoteFailure("遍历文档元素", ex);
            return scope;
        }

        // 1. 隐藏编辑态装饰：公式悬停/代码视图底色、几何图容器的半透明底与蓝色边框
        foreach (var container in containers)
        {
            try
            {
                if (container.Child is Border border)
                {
                    scope._borderStyles.Add((border, border.Background, border.BorderThickness, border.BorderBrush));
                    border.Background = Brushes.Transparent;
                    border.BorderThickness = new Thickness(0);
                    border.BorderBrush = Brushes.Transparent;
                }
            }
            catch (Exception ex)
            {
                scope.NoteFailure("隐藏编辑态装饰", ex);
            }
        }

        if (!lightMode) return scope;

        // 2. 白底 + 文字转黑
        //
        // 注意：这里**只逐个改写存在局部 Foreground 的内联元素**，不改写 doc.Foreground。
        // 因为读 inline.Foreground 会返回"继承值"，遍历即可覆盖全部文字；
        // 而改 doc.Foreground 是全局性的，一旦还原环节出问题，整篇文字都会变黑
        // （深色主题下看起来就像"页面被清空了"），风险远大于收益。
        try { doc.Background = Brushes.White; }
        catch (Exception ex) { scope.NoteFailure("切换文档背景为白色", ex); }

        foreach (var block in doc.Blocks)
        {
            try { ApplyLightThemeToBlock(block, scope); }
            catch (Exception ex) { scope.NoteFailure("转换段落配色", ex); }
        }

        // 3. 几何图：用黑色线条重新渲染
        foreach (var container in containers)
        {
            if (container.Child is not GeoImageContainer gic || gic.EditData == null) continue;
            if (gic.Child is not Image img) continue;

            try
            {
                scope._geoImages.Add((gic, img.Source));
                // 统一走 GeoRenderHelper：它内部使用坐标系副本，
                // 不会像原先的 GeometryCanvas.RenderEditData 那样改写 gic.EditData 里的坐标系。
                // 这里不传缓存键——导出路径每张图只渲染一次，缓存收益有限，
                // 而"键必须与内容严格对应"在本处没有廉价可靠的来源。
                img.Source = GeoRenderHelper.Render(gic.EditData, Brushes.Black, 800, 600);
            }
            catch (Exception ex)
            {
                scope.NoteFailure("几何图黑色重绘", ex);
            }
        }

        // 4. 内联公式：用黑色重新渲染（公式位图默认是浅灰，白底上几乎不可见）
        foreach (var container in containers)
        {
            if (container.Child is not FormulaInlineControl fic) continue;

            try
            {
                var (originalSource, wasCodeView) = fic.PrepareForExport(Brushes.Black);
                scope._formulas.Add((fic, originalSource, wasCodeView));
            }
            catch (Exception ex)
            {
                scope.NoteFailure("公式黑色重绘", ex);
            }
        }

        return scope;
    }

    /// <summary>还原全部临时修改。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // 每一项都单独保护，避免某个元素已被移出文档导致后续还原中断
        foreach (var (border, background, thickness, borderBrush) in _borderStyles)
        {
            try
            {
                border.Background = background;
                border.BorderThickness = thickness;
                border.BorderBrush = borderBrush;
            }
            catch (Exception ex) { NoteFailure("还原编辑态装饰", ex); }
        }
        _borderStyles.Clear();

        foreach (var (container, source) in _geoImages)
        {
            try
            {
                // 重新渲染时可能把 Child 换成内部 _image，这里确保仍作用于正确的 Image
                container.EnsureInternalImage();
                if (container.Child is Image img) img.Source = source;
            }
            catch (Exception ex) { NoteFailure("还原几何图位图", ex); }
        }
        _geoImages.Clear();

        foreach (var (control, source, wasCodeView) in _formulas)
        {
            try { control.RestoreAfterExport(source, wasCodeView); }
            catch (Exception ex) { NoteFailure("还原公式位图", ex); }
        }
        _formulas.Clear();

        foreach (var (block, background) in _blockBackgrounds)
        {
            try { block.Background = background; }
            catch (Exception ex) { NoteFailure("还原段落背景", ex); }
        }
        _blockBackgrounds.Clear();

        foreach (var (inline, foreground) in _inlineForegrounds)
        {
            try { inline.Foreground = foreground; }
            catch (Exception ex) { NoteFailure("还原文字颜色", ex); }
        }
        _inlineForegrounds.Clear();

        // 文档级还原：每项独立保护，避免前一项失败导致后续（尤其是页面尺寸）没能还原
        try { _doc.Background = _docBackground; }
        catch (Exception ex) { NoteFailure("还原文档背景", ex); }

        if (_pageSizeChanged)
        {
            try
            {
                _doc.PageWidth = _origPageWidth;
                _doc.PageHeight = _origPageHeight;
                _doc.ColumnWidth = _origColumnWidth;
                _doc.PagePadding = _origPagePadding;
            }
            catch (Exception ex)
            {
                // 页面尺寸没还原会让编辑区看起来"变窄了"，属于必须留痕的问题
                NoteFailure("还原页面尺寸", ex);
            }
        }

        if (ReferenceEquals(_active, this))
            _active = null;

        // 汇总留痕：失败次数大于 0 意味着导出/打印结果与预期不符
        // （例如某个公式仍是浅灰，白底上几乎看不见），必须留下可排查的痕迹。
        if (_failureCount > 0)
        {
            AppLog.Warn(
                $"打印/导出配色转换有 {_failureCount} 处失败，部分公式或几何图可能未按导出配色重绘。详情: " +
                string.Join(" | ", _failureDetails));
        }
    }

    // ===== 亮色主题递归着色 =====

    private static void ApplyLightThemeToBlock(Block block, DocumentRenderScope scope)
    {
        // 块背景（如深色高亮块）统一改为白底
        if (block.Background != null)
        {
            scope._blockBackgrounds.Add((block, block.Background));
            block.Background = Brushes.White;
        }

        switch (block)
        {
            case Paragraph para:
                foreach (var inline in para.Inlines)
                    ApplyLightThemeToInline(inline, scope);
                break;

            case List list:
                foreach (var item in list.ListItems)
                    foreach (var child in item.Blocks)
                        ApplyLightThemeToBlock(child, scope);
                break;

            case Section section:
                foreach (var child in section.Blocks)
                    ApplyLightThemeToBlock(child, scope);
                break;

            case Table table:
                foreach (var rowGroup in table.RowGroups)
                    foreach (var row in rowGroup.Rows)
                        foreach (var cell in row.Cells)
                            foreach (var child in cell.Blocks)
                                ApplyLightThemeToBlock(child, scope);
                break;
        }
    }

    private static void ApplyLightThemeToInline(Inline inline, DocumentRenderScope scope)
    {
        // 只把"浅色"文字改为黑色；本来就深色的文字保持原样
        if (inline.Foreground is SolidColorBrush sb &&
            !IsDarkColor(sb.Color) &&
            sb.Color != Colors.Transparent)
        {
            scope._inlineForegrounds.Add((inline, inline.Foreground));
            inline.Foreground = Brushes.Black;
        }

        if (inline is Span span)
        {
            foreach (var child in span.Inlines)
                ApplyLightThemeToInline(child, scope);
        }
    }

    /// <summary>按人眼亮度加权判断是否为深色（阈值 0.5）。</summary>
    private static bool IsDarkColor(Color c)
    {
        double brightness = (c.R * 0.299 + c.G * 0.587 + c.B * 0.114) / 255.0;
        return brightness < 0.5;
    }

}
