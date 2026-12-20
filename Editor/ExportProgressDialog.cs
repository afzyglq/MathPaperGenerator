using System;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace MathPaperGenerator.Editor;

/// <summary>
/// 导出进度对话框：进度条 + "第 n / 共 m 页" + 取消按钮。
///
/// <para>存在的意义：PDF 导出在长试卷上要跑十几秒到几十秒。
/// 此前这段时间界面完全无响应，用户既不知道还要等多久，也没法停下来，
/// 很容易被误认为"程序卡死了"。</para>
///
/// <para>不带设计器文件，样式在代码里搭建，与 <c>PdfExportDialog</c>、<c>AddModelDialog</c>、
/// <c>LabelInputDialog</c> 的既有做法一致。颜色通过
/// <see cref="FrameworkElement.SetResourceReference(DependencyProperty, object)"/>
/// 引用应用级主题资源，因此深色主题下自动匹配，不需要硬编码颜色。</para>
/// </summary>
internal sealed class ExportProgressDialog : Window
{
    private readonly ProgressBar _progressBar;
    private readonly TextBlock _pageLabel;
    private readonly Button _cancelButton;

    private bool _finished;

    /// <summary>取消令牌源，由调用方传给导出方法。</summary>
    public CancellationTokenSource Cancellation { get; } = new();

    public ExportProgressDialog(string caption)
    {
        Title = caption;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;

        SetResourceReference(BackgroundProperty, "BackgroundBrush");

        var panel = new StackPanel { Margin = new Thickness(18) };

        var title = new TextBlock
        {
            Text = caption,
            Margin = new Thickness(0, 0, 0, 10),
            FontSize = 13,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        panel.Children.Add(title);

        _progressBar = new ProgressBar
        {
            Height = 16,
            Minimum = 0,
            Maximum = 1,
            Value = 0,
        };
        panel.Children.Add(_progressBar);

        _pageLabel = new TextBlock
        {
            Text = "正在准备…",
            Margin = new Thickness(0, 8, 0, 14),
            FontSize = 12,
        };
        _pageLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        panel.Children.Add(_pageLabel);

        _cancelButton = new Button
        {
            Content = "取消",
            Width = 88,
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(10, 3, 10, 3),
        };
        _cancelButton.Click += (_, _) => RequestCancel();
        panel.Children.Add(_cancelButton);

        Content = panel;
    }

    /// <summary>
    /// 更新进度。只应从 UI 线程调用——调用方通过 <see cref="Progress{T}"/> 回调即可保证。
    /// </summary>
    public void Report(int completedPages, int totalPages)
    {
        // 取消后不要再刷新界面，让"正在取消…"这行提示留在屏幕上
        if (Cancellation.IsCancellationRequested) return;

        _progressBar.Maximum = Math.Max(totalPages, 1);
        _progressBar.Value = Math.Clamp(completedPages, 0, _progressBar.Maximum);
        _pageLabel.Text = $"正在导出：第 {completedPages} / 共 {totalPages} 页";
    }

    /// <summary>导出已结束（成功、失败或取消），允许关闭。</summary>
    public void MarkFinished() => _finished = true;

    private void RequestCancel()
    {
        if (Cancellation.IsCancellationRequested) return;

        Cancellation.Cancel();
        _cancelButton.IsEnabled = false;
        _pageLabel.Text = "正在取消…";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 直接关窗（点右上角 ×）等同于取消：
        // 否则导出会继续在后台跑，而进度窗口已经消失，用户既看不到进度也停不下来。
        if (!_finished)
            RequestCancel();

        base.OnClosing(e);
    }
}
