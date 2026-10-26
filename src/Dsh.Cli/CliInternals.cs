namespace Dsh.Cli;

/// <summary>CLI 进程生命周期用到的两处进程接缝；测试替换它们。</summary>
/// <remarks>
/// <para>
/// <b>为什么是可变静态面。</b> 上游 <c>process-shutdown.spec.ts</c> 用 <c>vi.useFakeTimers()</c>
/// 换掉全局的 <c>setTimeout</c>/<c>clearTimeout</c>，用 <c>await Promise.resolve()</c> 等一轮微任务。
/// 本仓没有全局可换的定时器，也没有"微任务"这个可观察单位，所以把这两件事做成接缝。
/// 理由不只是"方便测试"：<b>真等 5 秒</b>的用例既慢又飘，而且它证明不了"4999 ms 时还没退"，
/// 只能证明"5 秒后确实退了"——那不是这条边界的行为。
/// </para>
/// <para>
/// <b>用完必须 <see cref="Reset"/>。</b> 静态面不会自己复原；漏了会让**别的**用例
/// 拿到上一个用例留下的队列，症状是"某些用例孤零零地挂住"。
/// </para>
/// </remarks>
public static class CliInternals
{
    /// <summary>把一次"稍后再跑"排到当前工作之后。</summary>
    /// <remarks>
    /// <b>上游这是 <c>Promise.resolve().then(fn)</c>，C# 没有对应物。</b> 等价的只有"稍后再跑"，
    /// 而具体是线程池还是别的，会影响"体面拆除还没开始就被 Ctrl+C"那条时序。
    /// 生产用线程池；用例换成可以手动开闸的队列，才能断言"这一刻还没进 dispose"。
    /// </remarks>
    public static Action<Action> Schedule { get; set; } = ScheduleOnThreadPool;

    /// <summary>关闭宽限期的定时器接缝。</summary>
    public static IShutdownTimer Timer { get; set; } = new SystemShutdownTimer();

    /// <summary>还原两个接缝到默认值（供测试的清理使用）。</summary>
    public static void Reset()
    {
        Schedule = ScheduleOnThreadPool;
        Timer = new SystemShutdownTimer();
    }

    private static void ScheduleOnThreadPool(Action action) =>
        ThreadPool.QueueUserWorkItem(static state => ((Action)state!).Invoke(), action);
}
