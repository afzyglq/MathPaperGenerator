using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 把测试体切到 STA 线程上执行。
///
/// <para><b>为什么需要</b>：WPF 的 <see cref="System.Windows.FrameworkElement"/>
/// （<c>Border</c>、<c>TextBlock</c>、<c>Image</c> 等）在构造时会初始化
/// <c>InputManager</c> / <c>KeyboardNavigation</c>，该过程要求线程为 STA，
/// 否则抛 <see cref="InvalidOperationException"/>（"调用线程必须为 STA，因为许多 UI 组件都需要"）。
/// xUnit v2 默认在 MTA 线程池线程上运行测试，因此凡是要构造 WPF 框架/视觉元素的测试
/// 都必须经过本类。</para>
///
/// <para>注意：<c>FlowDocument</c>、<c>Paragraph</c>、<c>Section</c>、<c>Table</c>、
/// <c>InlineUIContainer</c> 都是 <c>TextElement</c>/<c>ContentElement</c> 体系，
/// 构造它们并不需要 STA；只有给 <c>InlineUIContainer.Child</c> 塞真实控件时才需要。</para>
///
/// <para><b>为什么不做成 StaFactAttribute</b>：<see cref="FactAttribute"/> 的子类无法改变
/// 测试所在线程（xUnit v2 只在 <c>BeforeAfterTestAttribute</c> 层面提供钩子，且那时线程已定）。
/// 真正可行的做法是自定义 <c>TestFramework</c> / <c>XunitTestCase</c>，需要 assembly 级
/// <c>[assembly: TestFramework(...)]</c> 替换整个测试工程的运行框架，会影响既有 150 多个测试；
/// 显式包裹测试体的影响面小得多，也更直白。</para>
/// </summary>
internal static class Sta
{
    /// <summary>单条测试的等待上限，避免死锁时整个测试运行永久挂起。</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>在 STA 线程上执行 <paramref name="action"/> 并等待其结束；异常原样抛回调用方。</summary>
    public static void Run(Action action)
    {
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // 捕获后带回调用线程重抛，保留原始堆栈
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = "STA-Test",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(Timeout))
            throw new TimeoutException($"STA 测试线程在 {Timeout.TotalSeconds:0} 秒内未结束");

        failure?.Throw();
    }

    /// <summary>
    /// 在当前线程上泵 Dispatcher 消息，直到 <paramref name="action"/> 返回的任务完成。
    ///
    /// <para><b>为什么必须这样写</b>：异步方法在 <c>await</c> 之后会回到"捕获到的同步上下文"。
    /// 测试线程默认没有同步上下文，续体会被丢到线程池线程上执行——
    /// 而 WPF 的渲染只能在原线程进行，于是导出会在中途抛跨线程异常。
    /// 这里装上 <see cref="DispatcherSynchronizationContext"/> 并泵消息，
    /// 才能真实复现应用内（UI 线程 + Dispatcher）的执行方式。</para>
    ///
    /// <para>可以重复调用（用 <see cref="DispatcherFrame"/> 而非关闭 Dispatcher）。</para>
    /// </summary>
    public static void PumpDispatcher(Func<System.Threading.Tasks.Task> action)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

        ExceptionDispatchInfo? failure = null;

        // 用 DispatcherFrame + PushFrame 而不是 Dispatcher.Run + InvokeShutdown：
        // 后者会在首次使用后关闭该线程的 Dispatcher，导致同一线程上无法再泵第二次。
        var frame = new DispatcherFrame();

        dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                frame.Continue = false;
            }
        });

        Dispatcher.PushFrame(frame);

        SynchronizationContext.SetSynchronizationContext(previous);

        failure?.Throw();
    }
}
