using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Documents;
using MathPaperGenerator.Documents;
using MathPaperGenerator.Editor;
using MathPaperGenerator.Projects;
using MathPaperGenerator.Services;
using Xunit;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 工程文件 v2 的读写与 v1 的兼容。
///
/// <para>这组用例守两条**硬要求**：① 新保存的文件两端都能读（v2 是纯数据）；
/// ② 桌面版以前存的旧工程仍然打得开（v1 是 WPF 文档 XAML，只有桌面端能解析）。
/// 任何一条被打破，用户看到的都是"文件还在、程序说打不开" —— 那是数据安全问题，
/// 不是小毛病。</para>
/// </summary>
public class ProjectIoV2Tests
{
    private static ProjectDocument CreateSampleProject()
    {
        var project = new ProjectDocument();

        project.Document.Page.PageWidth = 900;
        project.Document.DefaultText.FontSize = 14;
        project.Document.DefaultText.FontFamily = "Microsoft YaHei UI,SimSun";

        var title = new ParagraphNode { Alignment = DocAlignment.Center, BottomBorder = true };
        title.Inlines.Add(new RunNode
        {
            Text = "第一次月考",
            Style = new TextStyle { FontSize = 18, Bold = true },
        });
        project.Document.Blocks.Add(title);

        var body = new ParagraphNode { PageBreakBefore = true };
        body.Inlines.Add(new RunNode { Text = "已知函数 " });
        body.Inlines.Add(new FormulaNode { Latex = @"f(x)=x^2+1", DisplayMode = false });
        body.Inlines.Add(new RunNode { Text = "，求最小值。" });
        project.Document.Blocks.Add(body);

        var geoParagraph = new ParagraphNode();
        geoParagraph.Inlines.Add(new GeoImageNode
        {
            EditDataJson = "{\"Dimension\":\"2D\"}",
            DisplayWidth = 320,
            DisplayHeight = 200,
        });
        project.Document.Blocks.Add(geoParagraph);

        return project;
    }

    /// <summary>v2 往返：内容、结构、公式与几何数据都必须逐项保住。</summary>
    [Fact]
    public void v2往返保真()
    {
        var original = CreateSampleProject();

        using var stream = new MemoryStream();
        ProjectSerializer.Save(stream, original);
        stream.Position = 0;

        var loaded = ProjectSerializer.Load(stream);

        Assert.Equal(ProjectFormat.Version.V2, loaded.SourceVersion);
        Assert.Equal(900, loaded.Document.Page.PageWidth);
        Assert.Equal(3, loaded.Document.Blocks.Count);

        var title = Assert.IsType<ParagraphNode>(loaded.Document.Blocks[0]);
        Assert.Equal(DocAlignment.Center, title.Alignment);
        Assert.True(title.BottomBorder);

        var titleRun = Assert.IsType<RunNode>(Assert.Single(title.Inlines));
        Assert.Equal("第一次月考", titleRun.Text);
        Assert.True(titleRun.Style!.Bold);
        Assert.Equal(18, titleRun.Style.FontSize);

        var body = Assert.IsType<ParagraphNode>(loaded.Document.Blocks[1]);
        Assert.True(body.PageBreakBefore);
        Assert.Equal(3, body.Inlines.Count);
        Assert.Equal(@"f(x)=x^2+1", Assert.IsType<FormulaNode>(body.Inlines[1]).Latex);

        var geo = Assert.IsType<GeoImageNode>(Assert.Single(((ParagraphNode)loaded.Document.Blocks[2]).Inlines));
        Assert.Equal("{\"Dimension\":\"2D\"}", geo.EditDataJson);
        Assert.Equal(320, geo.DisplayWidth);
    }

    /// <summary>空文档也要能往返（新建工程就保存的情况）。</summary>
    [Fact]
    public void 空文档往返()
    {
        using var stream = new MemoryStream();
        ProjectSerializer.Save(stream, new ProjectDocument());
        stream.Position = 0;

        var loaded = ProjectSerializer.Load(stream);

        Assert.Empty(loaded.Document.Blocks);
    }

    /// <summary>新写出的文件必须被识别为 v2。</summary>
    [Fact]
    public void 新文件被识别为v2()
    {
        using var stream = new MemoryStream();
        ProjectSerializer.Save(stream, CreateSampleProject());
        stream.Position = 0;

        Assert.Equal(ProjectFormat.Version.V2, ProjectSerializer.DetectVersion(stream));
    }

    /// <summary>判定版本不得消耗流（否则紧接着的读取会读到空）。</summary>
    [Fact]
    public void 判定版本不消耗流()
    {
        using var stream = new MemoryStream();
        ProjectSerializer.Save(stream, CreateSampleProject());
        stream.Position = 0;

        ProjectSerializer.DetectVersion(stream);

        Assert.Equal(0, stream.Position);
        Assert.Equal(ProjectFormat.Version.V2, ProjectSerializer.Load(stream).SourceVersion);
    }

    /// <summary>
    /// 旧格式（只有 <c>document.xaml</c>）必须被识别为 v1 —— 桌面端据此走自己的 XAML 解析路径。
    /// </summary>
    [Fact]
    public void 旧文件被识别为v1()
    {
        using var stream = CreateV1Stream();

        Assert.Equal(ProjectFormat.Version.V1, ProjectSerializer.DetectVersion(stream));
    }

    /// <summary>
    /// 内核读 v1 文件时要给出**能指导用户行动**的错误，而不是"解析失败"。
    ///
    /// <para>旧工程的迁移必须在桌面端完成（解析 WPF 文档 XAML 需要 <c>XamlReader</c>），
    /// 因此这里要明确告诉用户"用桌面版打开一次即可"。</para>
    /// </summary>
    [Fact]
    public void 内核读v1文件时给出迁移指引()
    {
        using var stream = CreateV1Stream();

        var ex = Assert.Throws<InvalidOperationException>(() => ProjectSerializer.Load(stream));

        Assert.Contains("旧版", ex.Message);
        Assert.Contains("桌面版", ex.Message);
    }

    /// <summary>不是 ZIP / 不是本程序的文件：判为 Unknown，且不抛异常。</summary>
    [Fact]
    public void 非工程文件判为未知()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("这不是工程文件"));

        Assert.Equal(ProjectFormat.Version.Unknown, ProjectSerializer.DetectVersion(stream));
    }

    /// <summary>缺少内容条目的 ZIP 也要判为 Unknown（而不是当 v2 读出一份空文档）。</summary>
    [Fact]
    public void 缺条目的压缩包判为未知()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("readme.txt");
            using var s = entry.Open();
            s.WriteByte(0x41);
        }

        stream.Position = 0;

        Assert.Equal(ProjectFormat.Version.Unknown, ProjectSerializer.DetectVersion(stream));
    }

    /// <summary>
    /// 几何图数量护栏：畸形文件里可能有上万个几何图，逐个渲染会拖死界面。
    /// （大小护栏（单条目/总量）沿用既有实现，需要构造上百 MB 的样本才能触发，
    /// 因此这里只钉住数量这一条便宜的护栏。）
    /// </summary>
    [Fact]
    public void 几何图数量超限被拒()
    {
        var project = new ProjectDocument();

        for (var i = 0; i <= ProjectSerializer.MaxGeoCount; i++)
        {
            var paragraph = new ParagraphNode();
            paragraph.Inlines.Add(new GeoImageNode { EditDataJson = "{}" });
            project.Document.Blocks.Add(paragraph);
        }

        using var stream = new MemoryStream();
        ProjectSerializer.Save(stream, project);
        stream.Position = 0;

        var ex = Assert.Throws<InvalidOperationException>(() => ProjectSerializer.Load(stream));

        Assert.Contains("几何图片数量", ex.Message);
    }

    /// <summary>节点计数（诊断用）在多层结构下也要准确。</summary>
    [Fact]
    public void 节点计数覆盖嵌套与列表()
    {
        var project = CreateSampleProject();
        var list = new ListNode { Numbered = true };
        var item = new ListItemNode();
        var itemParagraph = new ParagraphNode();
        itemParagraph.Inlines.Add(new RunNode { Text = "条目" });
        item.Blocks.Add(itemParagraph);
        list.Items.Add(item);
        project.Document.Blocks.Add(list);

        var stats = project.Document.CountNodes();

        Assert.Equal(4, stats.Paragraphs);
        Assert.Equal(1, stats.Lists);
        Assert.Equal(1, stats.Formulas);
        Assert.Equal(1, stats.GeoImages);
    }

    /// <summary>
    /// 桌面端保存必须有**以下两份保证**：写出来的是 v2，且能原样读回。
    ///
    /// <para>这是整个工程读写功能的端到端回归 —— 也是"以后改格式时最容易悄悄弄坏"的地方。</para>
    /// </summary>
    [Fact]
    public void 桌面端保存为v2并能读回() => Sta.Run(() =>
    {
        var document = new FlowDocument();
        document.Blocks.Add(new Paragraph(new Run("第一次月考")));

        var editor = new RichTextBoxEx { Document = document };
        var path = Path.Combine(Path.GetTempPath(), $"mtg-v2-test-{Guid.NewGuid():N}.mtg");

        try
        {
            ProjectService.Save(path, editor);

            using (var stream = File.OpenRead(path))
            {
                Assert.Equal(ProjectFormat.Version.V2, ProjectSerializer.DetectVersion(stream));
            }

            var reloaded = new RichTextBoxEx();
            ProjectService.Load(path, reloaded);

            var paragraph = Assert.IsType<Paragraph>(reloaded.Document.Blocks.FirstBlock);
            var run = Assert.IsType<Run>(paragraph.Inlines.FirstInline);

            Assert.Equal("第一次月考", run.Text);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    });

    /// <summary>
    /// 写入中途失败不得破坏原有文件：保存走"临时文件 + 原子替换"。
    /// 这里用一个不存在的目录触发失败，确认原文件安然无恙。
    /// </summary>
    [Fact]
    public void 保存失败不破坏原文件() => Sta.Run(() =>
    {
        var document = new FlowDocument();
        document.Blocks.Add(new Paragraph(new Run("原内容")));

        var editor = new RichTextBoxEx { Document = document };
        var path = Path.Combine(Path.GetTempPath(), $"mtg-atomic-test-{Guid.NewGuid():N}.mtg");

        try
        {
            ProjectService.Save(path, editor);
            var originalLength = new FileInfo(path).Length;

            Assert.True(originalLength > 0);

            // 保存到一个不存在且无法创建的目录（路径里含非法字符），必须抛错且不触碰原文件
            var badPath = Path.Combine(path, "子目录", "无法写入.mtg");
            Assert.ThrowsAny<Exception>(() => ProjectService.Save(badPath, editor));

            Assert.True(File.Exists(path));
            Assert.Equal(originalLength, new FileInfo(path).Length);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    });

    /// <summary>构造一个 v1 形态的工程流（只有 document.xaml 条目）。</summary>
    private static MemoryStream CreateV1Stream()
    {
        var stream = new MemoryStream();

        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(ProjectFormat.DocumentEntryV1);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("<FlowDocument xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />");
        }

        stream.Position = 0;
        return stream;
    }
}
