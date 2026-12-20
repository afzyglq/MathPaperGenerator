using System;
using System.IO;

namespace MathPaperGenerator.Services;

/// <summary>
/// 应用统一日志出口。
///
/// <para><b>为什么需要它</b>：此前日志散落在 <c>%TEMP%</c> 下的 6 个不同文件里
/// （崩溃 <c>MathPaperGenerator_crash.log</c>、粘贴 <c>_paste.log</c>、
/// 工程加载 <c>_project_load.log</c>、工程保存 <c>_project_save.log</c>、
/// AI <c>_ai.log</c>），既没有统一开关、也没有体积控制，普通用户根本找不到。
/// 现在统一到 <c>%LOCALAPPDATA%\MathPaperGenerator\logs\app.log</c>，
/// 与 <c>ai_settings.json</c> 使用同一个 <see cref="Environment.SpecialFolder.LocalApplicationData"/> 根目录。</para>
///
/// <para><b>安全约定</b>：只记录摘要与异常，<b>绝不记录 API Key</b>
/// （沿用原 <c>AiDebugLog</c> 的约定）。</para>
///
/// <para><b>可靠性约定</b>：本类任何方法都不允许抛出——日志是辅助设施，
/// 不能因为磁盘满、目录无权限而反过来影响主流程。静态构造同样全部包在 try/catch 中，
/// 否则会退化成 <see cref="TypeInitializationException"/>。</para>
/// </summary>
internal static class AppLog
{
    private const string FolderName = "MathPaperGenerator";
    private const string LogFileName = "app.log";
    private const string HistoryFileName = "app.1.log";
    private const string SettingsFileName = "app_settings.txt";
    private const string DebugKey = "debugLogEnabled";

    /// <summary>单个日志文件的大小上限，超过后轮转为历史文件。</summary>
    private const long MaxLogBytes = 2 * 1024 * 1024;

    private static readonly object Gate = new();
    private static bool _enabled;

    static AppLog()
    {
        try
        {
            _enabled = ReadEnabled();
        }
        catch
        {
            _enabled = false;
        }
    }

    /// <summary>
    /// 调试日志开关（对应"帮助 - 日志 - 记录调试日志"菜单）。
    /// 赋值会立即持久化到 <c>%LOCALAPPDATA%\MathPaperGenerator\app_settings.txt</c>。
    /// </summary>
    public static bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;

            _enabled = value;

            try
            {
                WriteEnabled(value);
            }
            catch
            {
                // 存不下来不影响本次运行
            }
        }
    }

    /// <summary>日志目录，供"打开日志文件夹"菜单使用。</summary>
    public static string LogDirectory => Path.Combine(BaseDirectory, "logs");

    /// <summary>当前日志文件的完整路径，用于在错误提示里指引用户去看日志。</summary>
    public static string LogFilePath => LogPath;

    private static string BaseDirectory => Path.Combine(
        AppPaths.LocalApplicationData, FolderName);

    private static string LogPath => Path.Combine(LogDirectory, LogFileName);

    private static string HistoryPath => Path.Combine(LogDirectory, HistoryFileName);

    private static string SettingsPath => Path.Combine(BaseDirectory, SettingsFileName);

    /// <summary>仅当开启调试日志时记录，用于高频诊断信息（如粘贴时逐段插入的文本）。</summary>
    public static void Debug(string message)
    {
        if (!_enabled) return;

        Write("DEBUG", message, null);
    }

    /// <summary>记录一般性事件。这类事件低频且对排查有价值，因此始终记录。</summary>
    public static void Info(string message) => Write("INFO", message, null);

    /// <summary>记录"操作没成功但没崩溃"的情况——这正是过去被静默吞掉、用户只看到结果缺失的那类问题。</summary>
    public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);

    /// <summary>记录异常。</summary>
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    /// <summary>清空当前与历史日志。</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            TryDelete(LogPath);
            TryDelete(HistoryPath);
        }
    }

    private static void Write(string level, string message, Exception? ex)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                RotateIfNeeded();

                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}";
                if (ex != null)
                    line += Environment.NewLine + ex;

                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
            catch
            {
                // 日志失败不影响主流程
            }
        }
    }

    private static void RotateIfNeeded()
    {
        var info = new FileInfo(LogPath);
        if (!info.Exists || info.Length < MaxLogBytes) return;

        // 只保留一代历史：日志是给人排查问题用的，不需要长期归档，
        // 但要避免"开着调试日志跑一整天"把磁盘写满。
        TryDelete(HistoryPath);
        File.Move(LogPath, HistoryPath);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 文件被占用等情况忽略
        }
    }

    private static bool ReadEnabled()
    {
        if (!File.Exists(SettingsPath)) return false;

        foreach (var line in File.ReadAllLines(SettingsPath))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0) continue;

            if (!line[..separator].Trim().Equals(DebugKey, StringComparison.OrdinalIgnoreCase))
                continue;

            return bool.TryParse(line[(separator + 1)..].Trim(), out var value) && value;
        }

        return false;
    }

    private static void WriteEnabled(bool enabled)
    {
        Directory.CreateDirectory(BaseDirectory);

        // 原子写入：先写临时文件再替换，避免写到一半中断留下半截坏文件
        // （与 AiSettingsService 的保存写法一致）。
        // 这里刻意不用 JSON——整个文件只有一个布尔值，手写 key=value 依赖更少，
        // 出问题时也能直接用记事本看懂。
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, $"{DebugKey}={(enabled ? "true" : "false")}{Environment.NewLine}");

        if (File.Exists(SettingsPath))
            File.Replace(temp, SettingsPath, null);
        else
            File.Move(temp, SettingsPath);
    }
}
