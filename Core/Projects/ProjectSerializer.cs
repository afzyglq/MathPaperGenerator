using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MathPaperGenerator.Documents;

namespace MathPaperGenerator.Projects;

/// <summary>
/// 工程文件 **v2** 的读写（基于流）。v1 的读取在桌面端（需要 WPF 的 <c>XamlReader</c>）。
///
/// <para><b>为什么是流而不是路径</b>：Android 的文件选择器（SAF）授权后给的是 URI，不是文件路径。
/// 若接口收 <c>string path</c>，接手机端时就必须改接口、两端一起改 —— 因此内核只认流，
/// 由各端自己决定"流从哪来"（桌面是文件，手机是内容解析器）。</para>
///
/// <para><b>安全护栏全部从桌面端搬来并共用</b>：工程文件可能来自网络（下载、聊天软件转发），
/// 因此解压总量、单条目大小、几何图数量都必须设限，且读取过程中累计校验
/// （只信 ZIP 头声明的大小是不够的）。</para>
/// </summary>
public static class ProjectSerializer
{
    /// <summary>
    /// 单个 ZIP 条目解压后允许的最大字符数（约 128M）。
    ///
    /// <para>比 v1 的 32M 放宽：v2 把插入的图片（base64）与几何数据都放在 <c>document.json</c> 里，
    /// 图片多的试卷容易超过 32M。总量仍有 256MB 上限兜底，因此放宽单条目不会放大风险。</para>
    /// </summary>
    public const int MaxEntryChars = 128 * 1024 * 1024;

    /// <summary>整个工程文件解压后允许的最大总字节数（约 256MB）。</summary>
    public const long MaxProjectUncompressedBytes = 256L * 1024 * 1024;

    /// <summary>几何图片数量上限（超出视为异常文件）。</summary>
    public const int MaxGeoCount = 5000;

    /// <summary>
    /// v2 的 JSON 序列化选项（稳定、紧凑、可诊断）。
    ///
    /// <para><see cref="JsonNumberHandling.AllowNamedFloatingPointLiterals"/> 是一道**安全网**：
    /// IR 里的数值本该都是有限值（"无限制"用 <c>null</c> 表达，不用无穷大），
    /// 但万一某个字段漏了归一化，保存会直接抛异常 —— 而"用户按了保存却保存不了"
    /// 是最糟的失败模式。开启后这类值写成具名字面量，至少不丢数据。</para>
    ///
    /// <para><b>手机端读 v2 时必须使用相同的选项</b>，否则含具名字面量的文件会解析失败。</para>
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    // ===== 写 =====

    /// <summary>把工程写入流（v2）。</summary>
    public static void Save(Stream destination, ProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(project);

        var manifest = project.Manifest;
        manifest.Version = 2;
        manifest.SavedAtUtc = DateTimeOffset.UtcNow;

        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);

        WriteEntry(zip, ProjectFormat.ManifestEntry, JsonSerializer.Serialize(manifest, JsonOptions));
        WriteEntry(zip, ProjectFormat.DocumentEntryV2,
            JsonSerializer.Serialize(project.Document, JsonOptions));
    }

    // ===== 读 =====

    /// <summary>
    /// 读取 v2 工程。
    ///
    /// <para>若传入的是 v1 文件，会抛出**明确说明该怎么办**的错误，
    /// 而不是抛一个解析失败 —— 用户看到"这是旧版工程，请先用桌面版打开一次"才能自己解决问题。</para>
    /// </summary>
    public static ProjectDocument Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);

        var version = ProjectFormat.Detect(zip);

        if (version == ProjectFormat.Version.V1)
            throw new InvalidOperationException(
                "这是旧版（v1）工程文件，需要由桌面版打开一次以完成迁移。" +
                "桌面版打开并保存后会转为 v2，届时即可在手机端打开。");

        if (version == ProjectFormat.Version.Unknown)
            throw new InvalidOperationException("不是有效的工程文件（缺少文档条目），或文件已损坏。");

        GuardTotalSize(zip);

        var project = new ProjectDocument { SourceVersion = ProjectFormat.Version.V2 };

        var manifestJson = ReadEntry(zip, ProjectFormat.ManifestEntry);
        if (!string.IsNullOrEmpty(manifestJson))
        {
            try
            {
                project.Manifest = JsonSerializer.Deserialize<ProjectManifest>(manifestJson, JsonOptions)
                    ?? new ProjectManifest();
            }
            catch (JsonException)
            {
                // 清单只是诊断信息，坏了不影响正文读取
                project.ImportWarnings.Add("版本清单损坏，已忽略（不影响正文内容）");
            }
        }

        var documentJson = ReadEntry(zip, ProjectFormat.DocumentEntryV2);
        if (string.IsNullOrEmpty(documentJson))
            throw new InvalidOperationException("工程文件中的文档内容为空，已拒绝加载。");

        DocumentModel? document;
        try
        {
            document = JsonSerializer.Deserialize<DocumentModel>(documentJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"工程文件中的文档内容无法解析: {ex.Message}", ex);
        }

        if (document == null)
            throw new InvalidOperationException("工程文件中的文档内容为空，已拒绝加载。");

        project.Document = document;

        // 数量护栏：畸形文件里可能有上万个几何图，逐个渲染会拖死界面
        var stats = document.CountNodes();
        if (stats.GeoImages > MaxGeoCount)
            throw new InvalidOperationException(
                $"工程文件声明的几何图片数量异常（{stats.GeoImages}，上限 {MaxGeoCount}），已拒绝加载");

        return project;
    }

    /// <summary>
    /// 判定流的工程版本（**不消耗流**：判定后仍可从头读取）。
    ///
    /// <para>要求流可定位（<see cref="Stream.CanSeek"/>）；不可定位的流无法"看一眼再回头读"，
    /// 调用方应先缓冲（如 <c>MemoryStream</c>）。</para>
    /// </summary>
    public static ProjectFormat.Version DetectVersion(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (!source.CanSeek)
            throw new ArgumentException("判定版本需要可定位的流（请先缓冲为 MemoryStream）。", nameof(source));

        var position = source.Position;

        try
        {
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            return ProjectFormat.Detect(zip);
        }
        catch (InvalidDataException)
        {
            return ProjectFormat.Version.Unknown;
        }
        finally
        {
            source.Position = position;
        }
    }

    // ===== 内部：ZIP 读写与护栏 =====

    private static void GuardTotalSize(ZipArchive zip)
    {
        long total;

        try
        {
            total = 0;
            foreach (var entry in zip.Entries) total += entry.Length;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"工程文件格式异常，无法读取: {ex.Message}", ex);
        }

        if (total > MaxProjectUncompressedBytes)
            throw new InvalidOperationException(
                $"工程文件解压后达 {total / 1024 / 1024} MB，超过 "
                + $"{MaxProjectUncompressedBytes / 1024 / 1024} MB 上限，已拒绝加载");
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);

        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>
    /// 读取 ZIP 条目文本。带长度上限：既校验条目头声明的解压大小，
    /// 也在读取过程中累计校验，防止伪造头部的解压炸弹。
    /// </summary>
    private static string ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry == null) return string.Empty;

        if (entry.Length > MaxEntryChars)
            throw new InvalidOperationException(
                $"工程文件条目 {name} 过大（{entry.Length} 字符，上限 {MaxEntryChars}），已拒绝加载");

        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var builder = new StringBuilder();
        var buffer = new char[8192];
        int read;

        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (builder.Length + read > MaxEntryChars)
                throw new InvalidOperationException(
                    $"工程文件条目 {name} 解压后超过 {MaxEntryChars} 字符上限，已拒绝加载（疑似压缩炸弹）");

            builder.Append(buffer, 0, read);
        }

        return builder.ToString();
    }
}
