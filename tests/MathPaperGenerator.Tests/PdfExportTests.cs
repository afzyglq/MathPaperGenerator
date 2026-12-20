using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using MathPaperGenerator.Editor;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// PDF 导出的端到端回归测试。
///
/// <para><b>为什么必须有这一条</b>：导出流程被改成了"渲染留在 UI 线程、逐行 zlib 编码搬到后台线程"。
/// 这个改动触及的是最脆弱的一段——它同时涉及 WPF 的线程亲和性、
/// <c>DocumentRenderScope</c> 的"绝不抛异常 + finally 完整还原"契约，以及 300 DPI 的换算。
/// 没有测试的话，一旦续体跑到错误的线程上，表现会是"平时能用、某些机器上必崩"。</para>
///
/// <para><b>断言的是 PDF 结构而非像素</b>：页数、FlateDecode 编码，
/// 以及位图尺寸是否仍对应纸面 300 DPI（A4 595x842 点 → 2479x3508 像素，
/// 2479 / 595 × 72 ≈ 300）。这样换机器、换字体都稳定。</para>
///
/// <para><b>为什么三个场景写在同一个测试里</b>：<see cref="RichTextBoxEx"/> 的构造函数会
/// <c>FindResource</c> 取主题资源，因此测试必须先创建 <see cref="Application"/> 并合并
/// <c>Themes/DarkTheme.xaml</c>。而 <see cref="Application"/> 有线程亲和性，
/// 每个测试又各在自己的 STA 线程上——只有把场景合到一个线程里，主题才能被反复使用。</para>
/// </summary>
public class PdfExportTests
{
    /// <summary>A4 纸面 300 DPI 对应的位图像素尺寸（dpi = 300 × 4 / 3，scale = dpi / 96）。</summary>
    private const int ExpectedWidthA4 = 2479;
    private const int ExpectedHeightA4 = 3508;

    [Fact]
    public void PDF导出_结构有效_页面尺寸正确_且可取消() => Sta.Run(() =>
    {
        EnsureApplicationResources();

        var singlePage = CreateEditor("第一题：求函数 f(x)=x^2 的最小值。");

        // ---- 场景 1：A4 单页 ----
        var path = CreateTempFilePath();
        try
        {
            Sta.PumpDispatcher(() => PdfExporter.ExportToPdfAsync(
                singlePage, path, lightMode: true, pageSize: "A4"));

            Assert.True(File.Exists(path), "导出后没有生成 PDF 文件");

            var content = ReadAsText(path);

            Assert.StartsWith("%PDF-1.4", content);
            Assert.EndsWith("%%EOF\n", content.Replace("\r\n", "\n"));
            Assert.Contains("/Type /Catalog", content);
            Assert.Contains("/Count 1", content);

            // 无损图像编码路径保持不变（这是"导出清晰度"的关键）
            Assert.Contains("/Filter /FlateDecode", content);
            Assert.Contains("/Predictor 15", content);

            // 纸面分辨率仍为 300 DPI
            Assert.Contains($"/Width {ExpectedWidthA4}", content);
            Assert.Contains($"/Height {ExpectedHeightA4}", content);

            // 页面不能是整片空白：仅校验结构会漏掉"图像数据在、但内容没渲染进去"这类回归
            AssertPageHasInk(content, ExpectedWidthA4, ExpectedHeightA4);
        }
        finally
        {
            DeleteIfExists(path);
        }

        // ---- 场景 2：空文档不应产出损坏文件 ----
        var emptyDocPath = CreateTempFilePath();
        try
        {
            var emptyEditor = CreateEditor("");

            Sta.PumpDispatcher(() => PdfExporter.ExportToPdfAsync(
                emptyEditor, emptyDocPath, lightMode: true, pageSize: "A4"));

            // 空文档仍应产出至少一页（pageCount 为 0 时会被兜底为 1）
            Assert.True(File.Exists(emptyDocPath));

            var emptyContent = ReadAsText(emptyDocPath);
            Assert.StartsWith("%PDF-1.4", emptyContent);
            Assert.EndsWith("%%EOF\n", emptyContent.Replace("\r\n", "\n"));
        }
        finally
        {
            DeleteIfExists(emptyDocPath);
        }

        // ---- 场景 3：取消后不写出文件 ----
        var cancelledPath = CreateTempFilePath();
        try
        {
            var editorForCancel = CreateEditor("第一题：求函数 f(x)=x^2 的最小值。");
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var exported = false;

            try
            {
                Sta.PumpDispatcher(() => PdfExporter.ExportToPdfAsync(
                    editorForCancel, cancelledPath, lightMode: true, pageSize: "A4",
                    progress: null, cancellationToken: cts.Token));
                exported = true;
            }
            catch (OperationCanceledException)
            {
                // 预期路径
            }

            Assert.False(exported, "取消后导出不应该正常完成");
            Assert.False(File.Exists(cancelledPath), "取消后不应留下 PDF 文件");
        }
        finally
        {
            DeleteIfExists(cancelledPath);
        }
    });

    /// <summary>
    /// 内容排满一页必须自动分页，而不是只认脚本里的 <c>---</c> 分页符。
    ///
    /// <para><b>为什么单独测这条</b>：上面那条测试断言的是 <c>/Count 1</c>，
    /// 一旦分页整体失效（整篇被当成一页超长内容），结构断言依然全绿 ——
    /// 而这正是「导出超长图片 / 细长 PDF」那类问题的形态。</para>
    /// </summary>
    [Fact]
    public void PDF导出_内容排满时自动分页_不依赖分页符() => Sta.Run(() =>
    {
        EnsureApplicationResources();

        // 造出远超一页的内容：60 个段落，全程不放任何 --- 分页符
        var document = new FlowDocument
        {
            PageWidth = 595,
            FontFamily = new FontFamily("宋体"),
            FontSize = 14,
        };
        for (int i = 1; i <= 60; i++)
            document.Blocks.Add(new Paragraph(new Run($"第 {i} 题：已知函数 f(x)=x^2+{i}x+1，求它的最小值。")));

        var editor = new RichTextBoxEx { Document = document };
        var path = CreateTempFilePath();
        try
        {
            Sta.PumpDispatcher(() => PdfExporter.ExportToPdfAsync(
                editor, path, lightMode: true, pageSize: "A4"));

            var content = ReadAsText(path);
            int pageCount = ReadPageCount(content);

            Assert.True(pageCount > 1,
                $"60 个段落应该排成多页，实际只有 {pageCount} 页 —— 自动分页没有生效");
        }
        finally
        {
            DeleteIfExists(path);
        }
    });

    /// <summary>
    /// 走真实路径再验一遍：脚本 → 解析器 → 编辑器 → 导出。
    ///
    /// <para>上面那条测试用手工构造的段落，和用户实际用的数据来源不同：
    /// 真实文档由 <see cref="DocScriptParser"/> 生成，结构（公式控件、几何图容器、
    /// 表格）都可能影响分页器的切分行为，所以必须单独覆盖一次。</para>
    /// </summary>
    [Fact]
    public void PDF导出_解析器生成的试卷也能自动分页() => Sta.Run(() =>
    {
        EnsureApplicationResources();

        var script = new System.Text.StringBuilder();
        for (int i = 1; i <= 30; i++)
        {
            script.Append("@").Append(i)
                  .Append(" 已知函数 $f(x)=x^{2}+").Append(i).Append("x+1$，求它的最小值。\n");
            script.Append("A. ").Append(i).Append('\n');
            script.Append("B. ").Append(i + 1).Append('\n');
            script.Append("C. ").Append(i + 2).Append('\n');
            script.Append("D. ").Append(i + 3).Append("\n\n");
        }

        var editor = CreateEditor("");
        var (doc, _) = new DocScriptParser().Parse(script.ToString(), editor);
        editor.Document = doc;

        var path = CreateTempFilePath();
        try
        {
            Sta.PumpDispatcher(() => PdfExporter.ExportToPdfAsync(
                editor, path, lightMode: true, pageSize: "A4"));

            var content = ReadAsText(path);
            int pageCount = ReadPageCount(content);

            Assert.True(pageCount > 1,
                $"解析器生成的 30 道题应该排成多页，实际只有 {pageCount} 页 —— 自动分页没有生效");
        }
        finally
        {
            DeleteIfExists(path);
        }
    });

    /// <summary>
    /// 图片导出必须按 A4 分页，而不是把整篇渲染成一张超长图。
    ///
    /// <para>原实现取编辑器的 <c>ExtentHeight</c>（整篇总高）直接出图，
    /// 长试卷会得到一张几万像素高的单张 PNG（用户反馈的"超长图片"）。
    /// 这里断言多页内容会产出多张、且每张都是标准 A4 尺寸。</para>
    /// </summary>
    [Fact]
    public void 图片导出_内容排满时自动分页_且每张都是A4尺寸() => Sta.Run(() =>
    {
        EnsureApplicationResources();

        var document = new FlowDocument
        {
            PageWidth = 595,
            FontFamily = new FontFamily("宋体"),
            FontSize = 14,
        };
        for (int i = 1; i <= 60; i++)
            document.Blocks.Add(new Paragraph(new Run($"第 {i} 题：已知函数 f(x)=x^2+{i}x+1，求它的最小值。")));

        var editor = new RichTextBoxEx { Document = document };

        string dir = Path.Combine(Path.GetTempPath(), $"mpg_png_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, "试卷.png");

        try
        {
            int pages = PngExporter.ExportPaged(editor, target);

            Assert.True(pages > 1, $"60 个段落应该导出多张图片，实际只有 {pages} 张");

            // 288 DPI / 96 = 3 倍缩放，A4 595x842 → 1785x2526
            const int expectedWidth = 1785;
            const int expectedHeight = 2526;

            for (int i = 1; i <= pages; i++)
            {
                string path = Path.Combine(dir, $"试卷_第{i}页.png");
                Assert.True(File.Exists(path), $"缺少第 {i} 页：{path}");

                var frame = DecodePng(path);
                Assert.Equal(expectedWidth, frame.PixelWidth);
                Assert.Equal(expectedHeight, frame.PixelHeight);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* 清理失败不影响断言 */ }
        }
    });

    /// <summary>读出 PNG 并返回首帧，用于校验像素尺寸。</summary>
    private static System.Windows.Media.Imaging.BitmapFrame DecodePng(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = new System.Windows.Media.Imaging.PngBitmapDecoder(
            stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        return decoder.Frames[0];
    }

    /// <summary>从 PDF 里读出 <c>/Count N</c>（页树里的页面数）。</summary>
    private static int ReadPageCount(string pdfContent)
    {
        var match = System.Text.RegularExpressions.Regex.Match(pdfContent, @"/Count (\d+)");
        return match.Success ? int.Parse(match.Groups[1].Value) : -1;
    }

    /// <summary>
    /// 创建 <see cref="Application"/> 并合并应用主题——<see cref="RichTextBoxEx"/> 的构造函数
    /// 会通过 <c>FindResource</c> 取 <c>PaperTextBrush</c> 等资源，没有应用级字典就会抛
    /// <see cref="ResourceReferenceKeyNotFoundException"/>。
    /// </summary>
    private static void EnsureApplicationResources()
    {
        if (Application.Current != null) return;

        var application = new Application();
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/MathPaperGenerator;component/Themes/DarkTheme.xaml", UriKind.Relative),
        });
    }

    /// <summary>构造一个可直接导出的编辑器（不需要窗口）。</summary>
    private static RichTextBoxEx CreateEditor(string text)
    {
        var document = new FlowDocument(new Paragraph(new Run(text)))
        {
            PageWidth = 595,
            FontFamily = new FontFamily("宋体"),
            FontSize = 14,
        };

        return new RichTextBoxEx { Document = document };
    }

    private static string CreateTempFilePath() =>
        Path.Combine(Path.GetTempPath(), $"mpg_pdf_export_{Guid.NewGuid():N}.pdf");

    /// <summary>
    /// 验证导出的页面上确实"有墨"（存在非白像素）。
    ///
    /// <para>只断言 PDF 结构是不够的：如果编码环节写出的是一整片白，
    /// 结构与尺寸断言依然会全部通过，而这正是"后台编码改动"最容易出的问题。</para>
    ///
    /// <para>取页面图像的方式：图像以 <c>/FlateDecode</c> 嵌入，按行带 1 字节 PNG Up 过滤器
    /// （见 <c>PdfExporter.EncodePageLossless</c>），因此先 inflate，再逐行做 Up 逆滤波。
    /// 只扫描页面上部（正文起始处，页内边距约 167px）以避免遍历两千多万像素。</para>
    /// </summary>
    private static void AssertPageHasInk(string pdfContent, int width, int height)
    {
        int imageObjectIndex = pdfContent.IndexOf("/Subtype /Image", StringComparison.Ordinal);
        Assert.True(imageObjectIndex > 0, "PDF 中找不到图像对象");

        const string streamMarker = "stream\n";
        int streamStart = pdfContent.IndexOf(streamMarker, imageObjectIndex, StringComparison.Ordinal);
        Assert.True(streamStart > 0, "找不到图像数据流的起点");
        streamStart += streamMarker.Length;

        int streamEnd = pdfContent.IndexOf("\nendstream", streamStart, StringComparison.Ordinal);
        Assert.True(streamEnd > streamStart, "找不到图像数据流的终点");

        // Latin-1 与字节一一对应，可以直接还原出被压缩的原始字节
        var compressed = System.Text.Encoding.Latin1.GetBytes(pdfContent[streamStart..streamEnd]);

        using var input = new MemoryStream(compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);

        var filtered = raw.ToArray();

        int stride = width * 3;
        Assert.Equal((stride + 1) * height, filtered.Length);

        // Up 逆滤波：raw[x] = filtered[x] + prevRow[x]
        var row = new byte[stride];
        var previousRow = new byte[stride];

        // 记录全页最深的像素：既作为"有没有墨"的判据，失败时也能直接看出内容落在了哪里
        int darkest = 255;
        int darkestX = -1;
        int darkestY = -1;

        for (int y = 0; y < height; y++)
        {
            int rowStart = y * (stride + 1);
            Assert.Equal(2, filtered[rowStart]); // 过滤器类型统一为 2 = Up

            for (int x = 0; x < stride; x++)
                row[x] = (byte)(filtered[rowStart + 1 + x] + previousRow[x]);

            for (int x = 0; x + 2 < stride; x += 3)
            {
                int luminance = (row[x] + row[x + 1] + row[x + 2]) / 3;
                if (luminance < darkest)
                {
                    darkest = luminance;
                    darkestX = x / 3;
                    darkestY = y;
                }
            }

            Buffer.BlockCopy(row, 0, previousRow, 0, stride);
        }

        Assert.True(darkest < 128,
            $"整页最深的像素亮度为 {darkest}（坐标 {darkestX},{darkestY}，页面 {width}x{height}），" +
            "未找到明显的文字笔迹——说明内容没有被渲染进导出结果");
    }

    /// <summary>PDF 是二进制格式，用 Latin-1 读取可做结构检查（每字节映射为一个字符，不丢数据）。</summary>
    private static string ReadAsText(string path) =>
        System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理失败不影响断言结果
        }
    }
}
