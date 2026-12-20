using System.IO;
using System.Windows;
using System.Windows.Threading;
using MathPaperGenerator.Services;

namespace MathPaperGenerator;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandled;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandled;

        // 命令行参数：双击工程文件（或把文件拖到 exe 上）时，e.Args 包含文件路径。
        // 判定走 ProjectService.IsProjectFile：它同时认新扩展名 .mtg 与历史 .mpg，
        // 因此老工程双击仍然打得开。
        string? pendingFile = null;
        if (e.Args.Length > 0)
        {
            var arg = e.Args[0];
            if (File.Exists(arg) && ProjectService.IsProjectFile(arg))
            {
                pendingFile = arg;
            }
        }

        // 显式创建主窗口（App.xaml 已移除 StartupUri）。
        // 原实现依赖 StartupUri + Loaded/Activated 事件推算时机，
        // 在 StartupUri 场景下 OnStartup 时 MainWindow 尚为 null，
        // 只能靠 Activated 兜底注册 Loaded，一旦时序不符就会出现"文件打不开"。
        var window = new MainWindow();
        MainWindow = window;

        if (pendingFile != null)
        {
            var fileToOpen = pendingFile;
            // 等窗口加载完成（编辑器与文档已初始化）后再打开工程文件
            window.Loaded += (_, _) => window.LoadProjectFile(fileToOpen);
        }

        window.Show();
    }

    private void OnDispatcherUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogException(e.Exception, "DispatcherUnhandled");
        MessageBox.Show($"未处理异常:\n\n{e.Exception}", "崩溃诊断",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnDomainUnhandled(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogException(ex, "AppDomainUnhandled");
    }

    private static void LogException(Exception ex, string source)
    {
        // 统一日志出口（%LOCALAPPDATA%\MathPaperGenerator\logs\app.log）。
        // AppLog 自身保证"写盘失败绝不抛出"，因此这里不再需要 try/catch。
        AppLog.Error($"未处理异常（{source}）", ex);
    }
}
