using System;
using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MathPaperGenerator.Editor;

namespace MathPaperGenerator.Services;

/// <summary>
/// 把试卷按 A4 分页导出为 PNG。
///
/// <para><b>为什么需要它</b>：图片导出原先直接取编辑器的 <c>ExtentHeight</c>（整篇内容总高）
/// 渲染成一张位图，长试卷会得到一张几万像素高的「超长图片」——既难打开，也没法打印。
/// 这里改成交给 <see cref="DocumentPaginator"/> 按 A4 切页：排满一页就自动换下一张图，
/// 与 <see cref="PdfExporter"/> 的分页行为一致；脚本里的 <c>---</c> 分页符依然有效
/// （它只是让分页提前发生，而不是分页的唯一来源）。</para>
/// </summary>
public static class PngExporter
{
    /// <summary>A4 宽（DIP，1 DIP = 1/96 英寸）。与 <see cref="PdfExporter"/> 取值一致。</summary>
    private const double PageWidthA4 = 595;

    /// <summary>A4 高（DIP）。</summary>
    private const double PageHeightA4 = 842;

    /// <summary>页内边距，与 PDF 导出保持一致。</summary>
    private static readonly Thickness PagePadding = new(40);

    /// <summary>默认渲染分辨率（3 倍，兼顾清晰度与内存）。</summary>
    private const double DefaultDpi = 288;

    /// <summary>
    /// 按 A4 分页导出为 PNG，返回导出的张数。
    ///
    /// <para>只有一页时文件名保持原样；多页时追加「_第N页」，避免互相覆盖。</para>
    ///
    /// <para>配色沿用编辑器当前主题，临时改动全部由 <see cref="DocumentRenderScope"/> 还原。</para>
    /// </summary>
    /// <param name="editor">要导出的编辑器</param>
    /// <param name="filePath">目标文件；多页时以它的名字作为各页的基名</param>
    /// <param name="dpi">渲染分辨率，默认 288</param>
    public static int ExportPaged(RichTextBoxEx editor, string filePath, double dpi = DefaultDpi)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentException.ThrowIfNullOrEmpty(filePath);

        var doc = editor.Document;

        // lightMode: false —— 沿用当前主题，只临时套上页面尺寸。
        // 这一步同时是「自动分页」的开关：编辑器平时从不设置 PageHeight，
        // 文档处于无限高的连续布局，不给出页高就无从分页。
        using var scope = DocumentRenderScope.Apply(doc, false, PageWidthA4, PageHeightA4, PagePadding);

        editor.UpdateLayout();

        var paginator = ((IDocumentPaginatorSource)doc).DocumentPaginator;
        paginator.PageSize = new Size(PageWidthA4, PageHeightA4);
        paginator.ComputePageCount();
        int pageCount = Math.Max(1, paginator.PageCount);

        double scale = dpi / 96.0;
        int renderWidth = Math.Max(1, (int)Math.Round(PageWidthA4 * scale));
        int renderHeight = Math.Max(1, (int)Math.Round(PageHeightA4 * scale));

        string dir = Path.GetDirectoryName(filePath) ?? ".";
        string baseName = Path.GetFileNameWithoutExtension(filePath);
        string ext = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(ext)) ext = ".png";

        for (int i = 0; i < pageCount; i++)
        {
            var page = paginator.GetPage(i);
            if (page == null) continue;

            var rtb = new RenderTargetBitmap(renderWidth, renderHeight, dpi, dpi, PixelFormats.Pbgra32);

            // 位图没有独立背景：先铺一层文档底色，再叠加页面内容（Render 可多次调用并叠加）
            Brush background = doc.Background ?? Brushes.White;
            var backgroundVisual = new DrawingVisual();
            using (var dc = backgroundVisual.RenderOpen())
                dc.DrawRectangle(background, null, new Rect(0, 0, PageWidthA4, PageHeightA4));
            rtb.Render(backgroundVisual);
            rtb.Render(page.Visual);
            rtb.Freeze();

            string target = pageCount == 1
                ? filePath
                : Path.Combine(dir, $"{baseName}_第{i + 1}页{ext}");

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var stream = File.Create(target);
            encoder.Save(stream);
        }

        return pageCount;
    }
}
