using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using MathPaperGenerator.Projects;
using MathPaperGenerator.Services;

namespace MathPaperGenerator.Services;

/// <summary>
/// 工程文件服务（桌面端）：把文档保存为 <c>.mtg</c> 工程文件，并打开新旧两种格式。
///
/// <para><b>保存一律写 v2</b>（ZIP 内 <c>document.json</c> = 便携文档 IR）。
/// 相较于 v1（WPF 文档 XAML），v2 有两个直接收益：</para>
/// <list type="bullet">
/// <item><description><b>两端可读</b>：正文是纯数据，手机端能直接解析；</description></item>
/// <item><description><b>几何数据内嵌在对应节点里</b>，不再需要按出现顺序配对的旁路索引 ——
/// v1 的 <c>geometry.json</c> + <c>geo/i.json</c> 一旦两端遍历顺序不一致，几何图就会与文档错位
/// （原实现专门写了注释与测试来守护顺序），这类问题在 v2 从根上消失。</description></item>
/// </list>
///
/// <para><b>读取按版本分派</b>：v2 走内核（纯数据）；v1 仍走桌面端自己的 XAML 解析 ——
/// 解析 WPF 文档 XAML 必须有 <c>XamlReader</c>，内核做不了。因此**旧工程需要由桌面端打开一次**，
/// 保存后即变为 v2，手机端才能打开。</para>
/// </summary>
public static class ProjectService
{
    /// <summary>
    /// 工程文件的扩展名（**全项目唯一定义处**）。
    ///
    /// <para>用 <c>.mtg</c> 而不是最初的 <c>.mpg</c>：<c>.mpg</c> 是 MPEG 视频的标准扩展名，
    /// Windows 上常被播放器关联走 —— 双击工程文件会被拿去放视频，
    /// 安装程序注册的关联也会和其它软件反复争夺。<c>.mtg</c> 无此冲突。</para>
    /// </summary>
    public const string ProjectExtension = ProjectFormat.ProjectExtension;

    /// <summary>
    /// 历史扩展名。
    ///
    /// <para><b>必须继续支持打开</b>：改用 <c>.mtg</c> 之前保存的工程全是这个后缀，
    /// 不认它等于让用户的老文件直接打不开 —— 那种"文件还在、程序说不是我的文件"
    /// 的体验比扩展名冲突糟糕得多。只用于**打开**，不再用于保存。</para>
    /// </summary>
    public const string LegacyProjectExtension = ProjectFormat.LegacyProjectExtension;

    /// <summary>打开对话框的过滤器：新旧两种扩展名都列出来，用户才能选中老工程。</summary>
    public static string OpenFilter =>
        $"数学试卷工程文件|*{ProjectExtension};*{LegacyProjectExtension}|所有文件|*.*";

    /// <summary>保存对话框的过滤器：只给新扩展名，避免继续产生 <c>.mpg</c> 工程。</summary>
    public static string SaveFilter =>
        $"数学试卷工程文件|*{ProjectExtension}|所有文件|*.*";

    /// <summary>另存为对话框的默认文件名（含扩展名）。</summary>
    public static string DefaultFileName => "数学试卷" + ProjectExtension;

    /// <summary>
    /// 判断路径是否为本程序可打开的工程文件（含历史 <c>.mpg</c>）。
    ///
    /// <para>命令行打开、拖放到 exe、文件关联三条入口都走这里，
    /// 避免"哪个入口支持老扩展名"出现分歧。</para>
    /// </summary>
    public static bool IsProjectFile(string? path) => ProjectFormat.IsProjectPath(path);

    private const string IndexEntry = ProjectFormat.GeometryIndexEntryV1;

    /// <summary>v1 单条目字符上限（v2 的上限在 <see cref="ProjectSerializer"/> 里）。</summary>
    private const int MaxEntryCharsV1 = 32 * 1024 * 1024;

    /// <summary>几何图片数量上限（超出视为异常文件）。</summary>
    private const int MaxGeoCount = ProjectSerializer.MaxGeoCount;

    /// <summary>保存工程文件（始终写 v2）。</summary>
    public static void Save(string filePath, RichTextBoxEx editor)
    {
        // 把文档转成便携 IR：几何数据与公式都会随节点一起带走，
        // 因此**不再需要**旧实现那套"临时清空不可序列化内容、序列化后再恢复"的操作。
        var conversion = DocumentIrConverter.ToIr(editor.Document);

        // 转换中若有无法表达的内容（例如从外部粘贴进来的表格），必须留痕而不是静默丢弃
        foreach (var warning in conversion.Warnings) WriteLog($"Save: {warning}");

        var project = new ProjectDocument { Document = conversion.Document };
        project.ImportWarnings.AddRange(conversion.Warnings);

        // 先写同目录临时文件，全部成功后再原子替换目标文件，
        // 避免写入中途失败（断电/磁盘满）把原工程文件截断导致新旧内容全丢。
        var tempPath = filePath + ".tmp";

        try
        {
            using (var stream = File.Create(tempPath))
            {
                ProjectSerializer.Save(stream, project);
            }

            if (File.Exists(filePath))
                File.Replace(tempPath, filePath, null);
            else
                File.Move(tempPath, filePath);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    /// <summary>加载工程文件（按版本分派）。</summary>
    public static void Load(string filePath, RichTextBoxEx editor)
    {
        using var stream = File.OpenRead(filePath);

        switch (ProjectSerializer.DetectVersion(stream))
        {
            case ProjectFormat.Version.V2:
                LoadV2(stream, filePath, editor);
                break;

            case ProjectFormat.Version.V1:
                LoadV1(stream, filePath, editor);
                break;

            default:
                throw new InvalidOperationException(
                    "不是有效的工程文件（缺少文档条目），或文件已损坏。");
        }
    }

    /// <summary>
    /// 加载 v2 工程（便携 IR）。
    ///
    /// <para>公式与几何图的位图都不在文件里 —— 它们由本端重新渲染
    /// （IR 只携带 LaTeX 与几何数据这样的**源**，这正是不把位图存盘的原因：
    /// 存下来就锁死在写出那一端的渲染结果上了）。</para>
    /// </summary>
    private static void LoadV2(Stream stream, string filePath, RichTextBoxEx editor)
    {
        AppLog.Info($"加载工程文件（v2）: {filePath}");

        var project = ProjectSerializer.Load(stream);
        var document = DocumentIrConverter.ToFlowDocument(project.Document, new LatexRenderService(16));

        editor.Document = document;

        var geoCount = 0;
        foreach (var container in DocumentTraversal.EnumerateContainers<GeoImageContainer>(document))
        {
            // 从 JSON 重建的控件需要恢复内部图像并重渲染
            container.EnsureInternalImage();
            container.RequestEdit += OnGeoEditRequest;

            if (container.EditData != null)
            {
                try { ReRenderGeoContainer(container, container.EditData); }
                catch (Exception ex) { AppLog.Debug($"  v2 几何图重渲染失败: {ex.Message}"); }
            }

            geoCount++;
        }

        ReRenderFormulas(document);

        foreach (var warning in project.ImportWarnings) WriteLog($"Load: {warning}");

        AppLog.Info($"加载完成（v2）: {filePath}，{project.Document.CountNodes()}，几何图 {geoCount} 个");
    }

    /// <summary>
    /// 加载 v1 工程（WPF 文档 XAML + 几何数据旁路索引）。
    ///
    /// <para>保留此路径是为了**打开旧文件**；保存时会自动写成 v2，
    /// 因此用户打开一次旧工程并保存后，文件即可在手机端打开。</para>
    /// </summary>
    private static void LoadV1(Stream stream, string filePath, RichTextBoxEx editor)
    {
        // 加载过程的详细诊断（逐容器的渲染结果）先累积到 StringBuilder，最后一次性交给统一日志。
        // 这些明细量大、且只在排查问题时才需要，因此走 Debug（受"帮助 - 日志"开关控制）；
        // 而"开始加载/加载完成"这类低频事件走 Info，始终记录，便于用户回看。
        var log = new StringBuilder();
        log.AppendLine($"开始加载工程文件（v1）: {filePath}");
        AppLog.Info($"加载工程文件（v1，保存后将转为 v2）: {filePath}");

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

        // 0. 安全闸门：限制解压总量，防止 ZIP 炸弹
        long totalUncompressed;
        try
        {
            totalUncompressed = zip.Entries.Sum(e => e.Length);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"工程文件格式异常，无法读取: {ex.Message}", ex);
        }
        if (totalUncompressed > ProjectSerializer.MaxProjectUncompressedBytes)
            throw new InvalidOperationException(
                $"工程文件解压后达 {totalUncompressed / 1024 / 1024} MB，超过 "
                + $"{ProjectSerializer.MaxProjectUncompressedBytes / 1024 / 1024} MB 上限，已拒绝加载");

        // 1. 读取并解析 FlowDocument XAML
        var docXaml = ReadEntry(zip, ProjectFormat.DocumentEntryV1);

        // 安全校验：.mpg 可能来自网络，而 XamlReader 会按 XAML 指令实例化任意 CLR 类型
        // （ObjectDataProvider / x:Static / 外部 clr-namespace 等），必须先做白名单校验。
        XamlGuard.Validate(docXaml, "工程文件中的文档 XAML");

        FlowDocument newDoc;
        try
        {
            using var xamlStream = new MemoryStream(Encoding.UTF8.GetBytes(docXaml));
            var parserContext = new ParserContext { BaseUri = new Uri(AppContext.BaseDirectory) };
            newDoc = (FlowDocument)XamlReader.Load(xamlStream, parserContext);
            log.AppendLine($"XAML 解析成功，长度={docXaml.Length}");
        }
        catch (Exception ex)
        {
            log.AppendLine($"XamlReader.Load 失败:\n{ex}");
            AppLog.Debug(log.ToString());
            AppLog.Error($"工程文件中的文档 XAML 解析失败: {filePath}", ex);
            throw new InvalidOperationException(
                $"无法解析文档XAML: {ex.Message}\n\n详细信息已记录到: {AppLog.LogFilePath}", ex);
        }

        // 2. 替换编辑器的文档
        editor.Document = newDoc;

        // 3. 读取索引
        var indexJson = ReadEntry(zip, IndexEntry);
        int geoCount = 0;
        try
        {
            using var doc = JsonDocument.Parse(indexJson);
            geoCount = doc.RootElement.GetProperty("count").GetInt32();
        }
        catch { }
        if (geoCount < 0 || geoCount > MaxGeoCount)
            throw new InvalidOperationException(
                $"工程文件声明的几何图片数量异常（{geoCount}，上限 {MaxGeoCount}），已拒绝加载");
        log.AppendLine($"索引: geoCount={geoCount}");

        // 4. 读取所有几何编辑数据
        var editDataList = new List<GeometryEditData?>();
        for (int i = 0; i < geoCount; i++)
        {
            var json = ReadEntry(zip, $"geo/{i}.json");
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    var ed = JsonSerializer.Deserialize<GeometryEditData>(json, GeometryEditData.JsonOptions);
                    editDataList.Add(ed);
                    log.AppendLine($"  geo/{i}.json: 反序列化成功，Objects={ed?.Objects.Count}, Functions={ed?.Functions.Count}, UseMathCoords={ed?.UseMathCoords}");
                }
                catch (Exception ex)
                {
                    log.AppendLine($"  geo/{i}.json: 反序列化失败: {ex.Message}");
                    editDataList.Add(null);
                }
            }
            else
            {
                log.AppendLine($"  geo/{i}.json: 空字符串");
                editDataList.Add(null);
            }
        }

        // 5. 遍历文档中的所有 InlineUIContainer，恢复公式和几何图片
        // 必须与 v1 保存时的遍历顺序一致（v2 已把几何数据内嵌到节点里，不再有这个约束）
        var containers = DocumentTraversal
            .EnumerateContainers<GeoImageContainer>(editor.Document)
            .ToList();
        log.AppendLine($"文档中收集到 {containers.Count} 个 GeoImageContainer");

        // 注入几何编辑数据
        for (int i = 0; i < containers.Count && i < editDataList.Count; i++)
        {
            var c = containers[i];
            c.EditData = editDataList[i];

            // XamlReader.Parse 可能用 XAML 中的空 Image 替换了构造函数的 _image，
            // 需要恢复内部 _image 作为 Child
            c.EnsureInternalImage();

            if (editDataList[i] != null)
            {
                try
                {
                    ReRenderGeoContainer(c, editDataList[i]!);
                    log.AppendLine($"  容器[{i}]: 渲染成功");
                }
                catch (Exception ex)
                {
                    log.AppendLine($"  容器[{i}]: 渲染失败: {ex.Message}");
                }
            }
            else
            {
                log.AppendLine($"  容器[{i}]: EditData 为 null，跳过渲染");
            }

            // 重连编辑事件
            c.RequestEdit += OnGeoEditRequest;
        }

        // 6. 重新渲染所有公式（Image.Source 在保存时被清除，需重新渲染）
        ReRenderFormulas(editor.Document);
        log.AppendLine("公式重新渲染完成");

        log.AppendLine("加载完成");
        AppLog.Debug(log.ToString());
        AppLog.Info($"加载完成（v1）: {filePath}，几何图 {containers.Count} 个");
    }

    /// <summary>几何图的"请求编辑"事件处理（原先是两处重复的 lambda，提取为具名方法）。</summary>
    private static void OnGeoEditRequest(GeoImageContainer container)
    {
        if (Application.Current.MainWindow is MainWindow mainWindow)
            mainWindow.HandleGeoEditRequest(container);
    }

    /// <summary>重新渲染文档中所有 FormulaInlineControl 的公式</summary>
    private static void ReRenderFormulas(FlowDocument doc)
    {
        var renderer = new LatexRenderService(16);

        foreach (var fic in DocumentTraversal.EnumerateContainers<FormulaInlineControl>(doc))
        {
            try { fic.ReRender(renderer); } catch { }
        }
    }

    /// <summary>用 EditData 重新渲染几何图片</summary>
    private static void ReRenderGeoContainer(GeoImageContainer c, GeometryEditData ed)
    {
        // 统一走 GeoRenderHelper：由它负责复用离屏画布、重置渲染状态与使用坐标系副本
        // （此前这里手写的坐标系副本与 GeoImageContainer 里那份逐字段完全相同）。
        // 尺寸与前景色沿用原有取值，保证与改动前一致。
        c.Drawing = GeoRenderHelper.Render(ed, null, 700, 500);
    }

    /// <summary>
    /// 读取 ZIP 条目文本（v1 专用；v2 的读取在 <see cref="ProjectSerializer"/> 内）。
    /// 带长度上限：既校验条目头声明的解压大小，也在读取过程中累计校验，
    /// 防止伪造头部的解压炸弹。
    /// </summary>
    private static string ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry == null) return "";

        if (entry.Length > MaxEntryCharsV1)
            throw new InvalidOperationException(
                $"工程文件条目 {name} 过大（{entry.Length} 字符，上限 {MaxEntryCharsV1}），已拒绝加载");

        using var s = entry.Open();
        using var sr = new StreamReader(s, Encoding.UTF8);

        var sb = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = sr.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (sb.Length + read > MaxEntryCharsV1)
                throw new InvalidOperationException(
                    $"工程文件条目 {name} 解压后超过 {MaxEntryCharsV1} 字符上限，已拒绝加载（疑似压缩炸弹）");
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }

    /// <summary>写入保存过程的诊断日志（仅在开启调试日志时落盘）。</summary>
    private static void WriteLog(string message) => AppLog.Debug(message);
}
