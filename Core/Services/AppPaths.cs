namespace MathPaperGenerator.Services;

/// <summary>
/// 应用数据目录的**平台无关访问点**。
///
/// <para><b>为什么需要它</b>：AI 子系统里有三处"文件放哪里"的硬编码 ——
/// 模型目录缓存（<c>model_catalog.json</c>）、自定义厂商配置（<c>ai_providers.json</c>）、
/// 日志目录。它们原本都直接调用 <c>Environment.GetFolderPath(SpecialFolder.LocalApplicationData)</c>，
/// 而这个 API 的语义在 Android 上并不成立（应用没有传统的"用户目录"概念，
/// 该走 <c>Context.FilesDir</c> / <c>Context.CacheDir</c>）。</para>
///
/// <para><b>为什么不改成构造函数注入</b>：AI 子系统是大量静态类的既有结构，
/// 全面改成依赖注入会让这次拆分从"搬文件"变成"重写架构"，风险和收益都不成比例。
/// 因此保留静态访问点，只把**取值来源**变成可配置的。手机端在启动时调用一次
/// <see cref="Configure"/> 即可，桌面端不调用则维持原有位置（**行为零变化**）。</para>
/// </summary>
public static class AppPaths
{
    private static string? _localApplicationData;

    /// <summary>本程序在用户数据目录下的文件夹名（与历史版本一致，不要改动）。</summary>
    public const string FolderName = "MathPaperGenerator";

    /// <summary>
    /// 用户级数据目录。
    ///
    /// <para>默认值沿用桌面端一直使用的 <c>LocalApplicationData</c>，
    /// 因此桌面端**不配置也完全同前**。手机端必须在启动时用
    /// <see cref="Configure"/> 指向 <c>Context.FilesDir</c> 这类可写目录。</para>
    /// </summary>
    public static string LocalApplicationData => _localApplicationData ??= ResolveDefault();

    /// <summary>本程序的专属数据目录（<see cref="LocalApplicationData"/> 下的 <see cref="FolderName"/>）。</summary>
    public static string AppDataRoot => Path.Combine(LocalApplicationData, FolderName);

    /// <summary>
    /// 由平台层指定用户级数据目录（手机端启动时调用一次）。
    ///
    /// <para>传空值会被忽略：宁可继续用默认位置，也不要让整个应用的数据目录变成空字符串
    /// —— 那会把日志、模型缓存、厂商配置都写到一个非法路径上，且失败发生在运行期深处。</para>
    /// </summary>
    public static void Configure(string? localApplicationData)
    {
        if (string.IsNullOrWhiteSpace(localApplicationData)) return;

        _localApplicationData = localApplicationData;
    }

    /// <summary>
    /// 确保 <see cref="AppDataRoot"/> 存在，返回它。
    ///
    /// <para>集中在这里做，是为了避免各处各写一遍 try/catch 建目录：
    /// 漏掉一处就会在首次运行时因目录不存在而静默失败（日志写不出、缓存存不下）。</para>
    /// </summary>
    public static string EnsureAppDataRoot()
    {
        var root = AppDataRoot;

        try
        {
            Directory.CreateDirectory(root);
        }
        catch
        {
            // 建目录失败不能影响主流程：调用方拿到的仍是一个可用路径字符串，
            // 后续写入失败由各自的 catch 处理（它们本来就必须处理写失败）。
        }

        return root;
    }

    private static string ResolveDefault()
    {
        try
        {
            var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(path)) return path;
        }
        catch
        {
            // 某些平台（含部分受限环境）会抛异常
        }

        // 兜底：当前目录。至少保证拼接出的路径是合法的，便于诊断。
        return Directory.GetCurrentDirectory();
    }
}
