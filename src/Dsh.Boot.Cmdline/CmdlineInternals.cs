namespace Dsh.Boot.Cmdline;

/// <summary>应用命令行与 stdio 寿命绑定用到的进程接缝；测试替换它。</summary>
/// <remarks>
/// <para>
/// <b>这是上游同名 <c>internals</c> 的等价物，也是一个刻意保留的可变静态面。</b>
/// 上游导出 <c>internals = { stdin, stdout, stderr }</c> 让 spec 换掉三个进程流；
/// 本仓同样需要——但理由更硬：把流当参数传下去意味着每个调用点都得决定"用哪个流"，
/// 而应用代码里那个答案永远是"进程的那个"。
/// </para>
/// <para>
/// <b>不设默认 stdin，是这一层最不显然的决定。</b> 上游默认 <c>process.stdin</c>。
/// .NET 没有等价的"EOF 事件"：观察 <c>Console.OpenStandardInput()</c> 的结束<b>必须读它</b>，
/// 而这一层的契约恰恰是"不读、不恢复 stdin，输入属于协议传输"。
/// 所以默认留空、由宿主（`apps/cli`，B4 剩余）装一个；没装就报一句能读懂的话。
/// 假装有一个能用的默认值，会让"EOF 永远不来"变成发布版才出现的故障。
/// </para>
/// </remarks>
public static class CmdlineInternals
{
    /// <summary>进程 stdin 接缝；由宿主安装，默认空。</summary>
    /// <remarks>测试替换它，用完在 <c>afterEach</c> 里清空——它不会自己复原。</remarks>
    public static IAppStdin? Stdin { get; set; }

    /// <summary>应用命令行的标准输出（帮助与版本）。</summary>
    public static TextWriter Out { get; set; } = Console.Out;

    /// <summary>应用命令行的标准错误（用法错误）。</summary>
    public static TextWriter Error { get; set; } = Console.Error;

    /// <summary>把一次"延迟检查"排到当前工作之后。</summary>
    /// <remarks>
    /// <b>上游这是 <c>queueMicrotask</c>，C# 没有对应物。</b> 等价的只有"稍后再跑"，
    /// 而具体是线程池还是别的，会影响"刚绑上就被拆掉"那条竞态的时序。
    /// 所以把它做成接缝：生产用线程池，用例换成自己控制的队列——
    /// 否则那条竞态用例只能靠 sleep 去赌。
    /// </remarks>
    public static Action<Action> Schedule { get; set; } = ScheduleOnThreadPool;

    /// <summary>还原三个接缝到默认值（供测试的清理使用）。</summary>
    public static void Reset()
    {
        Stdin = null;
        Out = Console.Out;
        Error = Console.Error;
        Schedule = ScheduleOnThreadPool;
    }

    private static void ScheduleOnThreadPool(Action action) =>
        ThreadPool.QueueUserWorkItem(static state => ((Action)state!).Invoke(), action);
}
