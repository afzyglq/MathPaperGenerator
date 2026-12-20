using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;

namespace MathPaperGenerator.Services;

/// <summary>
/// PDF导出器：直接渲染编辑器控件，按页面分页，嵌入PDF。
/// 支持亮色模式（白底黑字）和暗色模式。
/// 导出时自动隐藏公式框背景、光标等编辑UI，确保纯净输出。
/// </summary>
public static class PdfExporter
{
    /// <summary>同时进行的编码任务上限。单页原始像素约 46MB，并发太多会先耗尽内存而不是变快。</summary>
    private const int MaxConcurrentEncoding = 3;

    /// <summary>导出进度：已完成页数 / 总页数。</summary>
    public readonly record struct ExportProgress(int CompletedPages, int TotalPages);

    /// <summary>
    /// 导出编辑器内容到 PDF 文件。
    /// 直接在原文档上修改样式，避免克隆导致自定义控件丢失。
    ///
    /// <para><b>为什么是异步的</b>：渲染必须在 UI 线程完成（文档是 WPF 对象树，
    /// <c>paginator.GetPage</c> 与 <c>RenderTargetBitmap.Render</c> 都只能在 UI 线程调用）；
    /// 但真正的耗时大头是"逐行 zlib 无损编码"——单页约 3308x4680 像素、原始数据约 46MB、
    /// 逐行约 4680 次压缩，单页 1~3 秒纯 CPU，此前全部压在 UI 线程上，
    /// 十页试卷就是十几秒界面完全无响应。</para>
    ///
    /// <para>位图一旦 <see cref="BitmapSource.Freeze"/> 即不可变，
    /// 其后的像素转换（Bgr24）与压缩都不再与 UI 线程相关，因此搬到后台执行；
    /// 每次 <c>await</c> 都会把 UI 线程还给消息循环，界面在整个导出过程中保持可响应。</para>
    /// </summary>
    /// <param name="progress">进度回调（已完成页数 / 总页数）；可为 null</param>
    /// <param name="cancellationToken">取消令牌；取消后不会写出 PDF，且编辑器状态会被完整还原</param>
    public static async Task ExportToPdfAsync(RichTextBoxEx editor, string filePath, bool lightMode,
        string pageSize = "A4", IProgress<ExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // 页面尺寸（点为单位，1点=1/72英寸）
        double pageWidth, pageHeight;
        if (pageSize == "Letter")
        {
            pageWidth = 612;
            pageHeight = 792;
        }
        else
        {
            pageWidth = 595;  // A4
            pageHeight = 842; // A4
        }

        // 保存编辑器状态
        var doc = editor.Document;
        bool wasReadOnly = editor.IsReadOnly;
        bool wasFocused = editor.IsKeyboardFocused;

        // 保存编辑器布局状态（导出时会强制Arrange，需要恢复）
        var origRenderSize = editor.RenderSize;
        var origDesiredSize = editor.DesiredSize;
        bool hadParent = editor.Parent != null;
        var origParent = editor.Parent as FrameworkElement;

        // 让编辑器失去焦点（隐藏光标）
        Keyboard.ClearFocus();
        editor.IsReadOnly = true;

        List<byte[]>? pageImages = null;
        Size pageImageSize = new Size(0, 0);
        Exception? exportError = null;

        // 文档级临时状态（白底黑字、黑色公式/几何图、隐藏编辑态装饰、页面尺寸）
        // 统一交给 DocumentRenderScope 管理，Dispose 时完整还原。
        // 打印（MainWindow.MenuItem_Print）与亮色导出共用同一实现，避免两处配色不一致。
        // 放在 try 内创建，确保即使进入作用域过程中出错也能在 finally 里完成编辑器状态还原。
        DocumentRenderScope? themeScope = null;

        try
        {
            // 页面尺寸由 themeScope 一并设置
            themeScope = DocumentRenderScope.Apply(doc, lightMode, pageWidth, pageHeight, new Thickness(40));

            editor.UpdateLayout();
            editor.Measure(new Size(pageWidth, double.PositiveInfinity));
            editor.Arrange(new Rect(0, 0, pageWidth, editor.DesiredSize.Height));
            editor.UpdateLayout();

            // 分页 - 使用编辑器自己的文档
            var paginator = ((IDocumentPaginatorSource)doc).DocumentPaginator;
            paginator.PageSize = new Size(pageWidth, pageHeight);
            paginator.ComputePageCount();
            int pageCount = paginator.PageCount;
            if (pageCount == 0) pageCount = 1;

            // 渲染每页为**无损**位图，以 PDF /FlateDecode 嵌入。
            //
            // DPI 换算：RTB 像素尺寸 = 页面 DIP 尺寸 × (dpiMeta/96)，而该页最终会放进
            // pageWidth(pt) 的框里，所以纸面分辨率 = dpiMeta × 72/96 = dpiMeta × 0.75。
            // 要得到纸面 300 DPI，dpiMeta 需取 400（此前固定 300 实际只有 225 DPI）。
            const double TargetPaperDpi = 300;
            double dpi = TargetPaperDpi * 4.0 / 3.0;
            double scale = dpi / 96.0;
            pageImageSize = new Size(
                (int)Math.Round(pageWidth * scale),
                (int)Math.Round(pageHeight * scale));

            // 编码任务按页序收集；编码在后台线程执行，UI 线程只在每页渲染时被占用。
            var encodeTasks = new List<Task<byte[]>>(pageCount);

            for (int i = 0; i < pageCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var page = paginator.GetPage(i);
                if (page == null)
                {
                    // 保持"第 i 项对应第 i 页"的页序关系，后续写 PDF 时不会错位
                    encodeTasks.Add(Task.FromResult(Array.Empty<byte>()));
                    continue;
                }

                var visual = page.Visual;

                var rtb = new RenderTargetBitmap(
                    (int)pageImageSize.Width, (int)pageImageSize.Height,
                    dpi, dpi, PixelFormats.Pbgra32);

                // 位图没有独立背景：显式先铺一层底色再叠加页面内容
                // （RenderTargetBitmap.Render 可多次调用并叠加）：亮色=白底，暗色=文档背景（默认黑底）。
                Brush bgBrush = lightMode ? Brushes.White : (doc.Background ?? Brushes.Black);
                var bgVisual = new DrawingVisual();
                using (var bgDc = bgVisual.RenderOpen())
                {
                    bgDc.DrawRectangle(bgBrush, null, new Rect(0, 0, pageWidth, pageHeight));
                }
                rtb.Render(bgVisual);
                rtb.Render(visual);

                // 冻结后才能安全交给后台线程做像素拷贝与压缩（冻结后即不可变）
                rtb.Freeze();

                // 无损编码：文字与几何线条不再有 JPEG 压缩导致的发虚 / 振铃
                var bitmap = rtb;
                encodeTasks.Add(Task.Run(() => EncodePageLossless(bitmap), cancellationToken));

                progress?.Report(new ExportProgress(i + 1, pageCount));

                // 限制同时进行的编码数量，并在这里把 UI 线程还给消息循环。
                // 若不限并发，长试卷会一次性申请几十份 46MB 缓冲，内存先爆而不是更快。
                while (encodeTasks.Count(t => !t.IsCompleted) >= MaxConcurrentEncoding)
                    await Task.WhenAny(encodeTasks);
            }

            pageImages = (await Task.WhenAll(encodeTasks)).ToList();
        }
        catch (Exception ex)
        {
            exportError = ex;
        }
        finally
        {
            // 恢复所有样式 - 用try-catch保护，避免恢复时抛异常导致闪退
            try
            {
                // 还原文档级状态（配色、公式/几何图位图、页面尺寸、编辑态装饰）
                themeScope?.Dispose();

                editor.IsReadOnly = wasReadOnly;

                // 恢复编辑器布局：触发父容器重新布局，让编辑器回到正常尺寸
                editor.InvalidateMeasure();
                editor.InvalidateArrange();
                if (origParent != null)
                {
                    origParent.InvalidateMeasure();
                    origParent.InvalidateArrange();
                }
                editor.UpdateLayout();

                if (wasFocused) editor.Focus();
            }
            catch
            {
                // 恢复失败不抛出，避免掩盖原始错误
            }
        }

        // 注意：上面的 finally 已经把配色、编辑器状态与页面尺寸全部还原完毕，
        // 因此从这里开始才可以安全地抛出——否则异常会截断还原流程，
        // 文档会永久停留在"白底黑字 / 边框被隐藏"的半成品状态。

        // 如果导出失败，抛出原始异常
        if (exportError != null)
            throw exportError;

        // 取消：不写文件，但上面的还原已经完成
        cancellationToken.ThrowIfCancellationRequested();

        // 生成PDF文件
        if (pageImages != null && pageImages.Count > 0)
        {
            WritePdfFile(filePath, pageImages, pageImageSize, pageWidth, pageHeight);
        }
        else
        {
            throw new InvalidOperationException("没有生成任何页面内容");
        }
    }

    /// <summary>
    /// 把页面位图编码为 PDF /FlateDecode 可直接使用的数据：
    /// 每行 = 1 字节 PNG 过滤器类型（统一用 2 = Up）+ RGB 像素，整体再做 zlib 压缩。
    ///
    /// 相比原来的 JPEG(DCTDecode)，这是**无损**的：文字边缘与几何线条不会出现
    /// JPEG 压缩产生的振铃与发虚，这是提升导出清晰度的关键。
    /// </summary>
    private static byte[] EncodePageLossless(BitmapSource bitmap)
    {
        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        if (width <= 0 || height <= 0) return Array.Empty<byte>();

        // 统一转 24bpp BGR（PDF 侧声明为 DeviceRGB）
        var rgb = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0);
        int stride = width * 3;
        var raw = new byte[stride * height];
        rgb.CopyPixels(raw, stride, 0);

        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[stride + 1];
            var prev = new byte[stride];

            for (int y = 0; y < height; y++)
            {
                int src = y * stride;
                row[0] = 2; // PNG filter: Up
                for (int x = 0; x < stride; x++)
                    row[x + 1] = (byte)(raw[src + x] - prev[x]);

                zlib.Write(row, 0, row.Length);
                Buffer.BlockCopy(raw, src, prev, 0, stride);
            }
        }

        return ms.ToArray();
    }

    /// <summary>
    /// 写入PDF文件（页面以无损 Flate 图像嵌入）
    /// 对象编号：1=Catalog, 2=Pages, 3..2+N=Page, 3+N..2+2N=Image, 3+2N..2+3N=Content
    /// </summary>
    private static void WritePdfFile(string filePath, List<byte[]> pageImages,
        Size imageSize, double pdfPageWidth, double pdfPageHeight)
    {
        using var fs = new FileStream(filePath, FileMode.Create);
        using var writer = new BinaryWriter(fs);

        int pageCount = pageImages.Count;
        int totalObjects = 2 + pageCount * 3;
        var offsets = new long[totalObjects + 1];

        // PDF Header
        WriteString(writer, "%PDF-1.4\n");
        WriteString(writer, "%\u00E2\u00E3\u00CF\u00D3\n"); // Binary marker

        // 1. Catalog
        offsets[1] = fs.Position;
        WriteString(writer, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        // 2. Pages
        int firstPageObj = 3;
        var kidsStr = string.Join(" ", Enumerable.Range(firstPageObj, pageCount).Select(n => $"{n} 0 R"));
        offsets[2] = fs.Position;
        WriteString(writer, $"2 0 obj\n<< /Type /Pages /Kids [{kidsStr}] /Count {pageCount} >>\nendobj\n");

        // 3. Page objects
        int firstImageObj = 3 + pageCount;
        int firstContentObj = 3 + 2 * pageCount;
        for (int i = 0; i < pageCount; i++)
        {
            int pageObj = firstPageObj + i;
            int imageObj = firstImageObj + i;
            int contentObj = firstContentObj + i;

            offsets[pageObj] = fs.Position;
            WriteString(writer, $"{pageObj} 0 obj\n");
            WriteString(writer, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pdfPageWidth:F2} {pdfPageHeight:F2}] ");
            WriteString(writer, $"/Resources << /XObject << /Im0 {imageObj} 0 R >> /ProcSet [/PDF /ImageC] >> ");
            WriteString(writer, $"/Contents {contentObj} 0 R >>\nendobj\n");
        }

        // 4. Image objects (JPEG with DCTDecode)
        int imgW = (int)imageSize.Width;
        int imgH = (int)imageSize.Height;
        for (int i = 0; i < pageCount; i++)
        {
            int imageObj = firstImageObj + i;
            var imgData = pageImages[i];

            offsets[imageObj] = fs.Position;
            WriteString(writer, $"{imageObj} 0 obj\n");
            WriteString(writer, $"<< /Type /XObject /Subtype /Image /Width {imgW} /Height {imgH} ");
            WriteString(writer, "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode ");
            // Predictor 15 = PNG 预测器；数据按行带 1 字节过滤器类型（我们统一用 Up）
            WriteString(writer, $"/DecodeParms << /Predictor 15 /Colors 3 /BitsPerComponent 8 /Columns {imgW} >> ");
            WriteString(writer, $"/Length {imgData.Length} >>\n");
            WriteString(writer, "stream\n");
            writer.Write(imgData);
            WriteString(writer, "\nendstream\nendobj\n");
        }

        // 5. Content stream objects
        for (int i = 0; i < pageCount; i++)
        {
            int contentObj = firstContentObj + i;
            string content = $"q\n{pdfPageWidth:F2} 0 0 {pdfPageHeight:F2} 0 0 cm\n/Im0 Do\nQ\n";
            byte[] contentBytes = System.Text.Encoding.ASCII.GetBytes(content);

            offsets[contentObj] = fs.Position;
            WriteString(writer, $"{contentObj} 0 obj\n");
            WriteString(writer, $"<< /Length {contentBytes.Length} >>\n");
            WriteString(writer, "stream\n");
            writer.Write(contentBytes);
            WriteString(writer, "\nendstream\nendobj\n");
        }

        // Xref table
        long xrefStart = fs.Position;
        WriteString(writer, $"xref\n0 {totalObjects + 1}\n");
        WriteString(writer, "0000000000 65535 f \n");
        for (int i = 1; i <= totalObjects; i++)
        {
            WriteString(writer, $"{offsets[i]:D10} 00000 n \n");
        }

        // Trailer
        WriteString(writer, $"trailer\n<< /Size {totalObjects + 1} /Root 1 0 R >>\n");
        WriteString(writer, $"startxref\n{xrefStart}\n%%EOF\n");
    }

    private static void WriteString(BinaryWriter writer, string s)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(s);
        writer.Write(bytes);
    }
}
