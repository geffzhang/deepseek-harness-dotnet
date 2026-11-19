namespace Dsh.Tools;

/// <summary>
/// Windows 原生容纳（Job 对象）能力的探测（上游
/// <c>subprocess-local/src/windows-job.ts</c> 的 <c>probeWindowsJob</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落这一个纯决策函数。</b> 上游 `windows-job.ts` 还有整套「父侧经私有 IPC 启动 runner、
/// runner 独占 Job 句柄、目标退出映射、终止投递」的机制（<c>launchWindowsJob</c> 一族，含
/// <c>WindowsJobOwner</c> 的七条语义）。那一整片要真 IPC 通道、真 <c>ChildProcess</c>、
/// 真 Win32 Job 绑定，且判据全靠在 <c>FakeChild</c> 上做事件仿真 ⇒ 与本片**不是同一族**，如实留后。
/// </para>
/// <para>
/// <b>⚠️ 这个函数是"每次 spawn 都重查"，不是"启动时查一次"。</b> 上游注释与判据
/// （<c>rechecks runner and empty Job support on every eligible spawn</c>）都钉这一条：
/// 同一次运行里 Job 支持可能变（比如当前进程被放进了一个带 <c>JOB_OBJECT_LIMIT_BREAKAWAY_OK</c> 的
/// 外层 Job 之后就不能再嵌套），缓存一次的结果会让后续 spawn 用一个已经作废的判断。
/// </para>
/// </remarks>
public static class WindowsJobProbe
{
    /// <summary>
    /// 重查 runner 入口、Win32 绑定与当前进程的 Job 支持。
    /// </summary>
    /// <param name="internals">可注入的 runner 与 Win32 能力缝。</param>
    /// <returns>Windows 原生容纳路径当前是否可用。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="internals"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⬛ 三步都要走完才算可用，任何一步抛都算不可用。</b> 顺序是契约：
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// <b>解析 runner 调用</b>——给定了 <see cref="WindowsJobInternals.RunnerInvocation"/> 就用它，
    /// 否则调 <see cref="WindowsJobInternals.ResolveRunnerInvocation"/>（缺省用宿主的）
    /// 去问「这台机器上那个私有 runner 是哪个可执行文件」。
    /// </description></item>
    /// <item><description>
    /// <b>探那个入口真的在不在</b>（<see cref="WindowsJobInternals.RunnerAvailable"/>）。
    /// 解析出来不等于跑得起来：开发者机上装了包但构建产物没落地是常态。
    /// </description></item>
    /// <item><description>
    /// <b>加载 Win32 绑定并探当前 token 的 Job 支持</b>。这一层最容易变——见类型说明里
    /// 「每次 spawn 都重查」那条。
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>⚠️ 抛就返回 <see langword="false"/>，不向上冒。</b> 这是**能力探测**不是**执行**：
    /// 调用方问的是"能不能走快路径"，答"不能"就该走慢路径（普通 spawn），
    /// 把探测的异常冒出去会让一次可用的普通 spawn 因为一个可选优化失败而整体失败。
    /// </para>
    /// </remarks>
    public static bool Probe(WindowsJobInternals? internals = null)
    {
        var seams = internals ?? new WindowsJobInternals();
        try
        {
            var invocation = seams.RunnerInvocation
                ?? (seams.ResolveRunnerInvocation ?? RunnerInvocation.ResolveDefault)();

            if (!(seams.RunnerAvailable ?? RunnerInvocation.IsAvailable)(invocation))
            {
                return false;
            }

            var bindings = (seams.LoadProcessBindings ?? ProcessBindings.LoadDefault)();
            (seams.ProbeCurrentTokenJobSupport ?? ProcessBindings.ProbeCurrentTokenJobSupportDefault)(bindings);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// 一次 runner 调用：可执行文件 ＋ 参数（上游 <c>RunnerInvocation</c>，即 <c>[string, ...string[]]</c>）。
/// </summary>
/// <param name="Program">可执行文件。</param>
/// <param name="Arguments">参数。</param>
public sealed record RunnerInvocation(string Program, IReadOnlyList<string> Arguments)
{
    /// <summary>
    /// 宿主默认解析：本仓还没有真正的 runner 入口，恒抛。
    /// </summary>
    /// <returns>永不返回。</returns>
    /// <exception cref="NotSupportedException">总是抛出。</exception>
    /// <remarks>
    /// <b>⚠️ 这是刻意留的"没有默认实现"。</b> 上游的默认值要 `process.execPath` ＋
    /// `import.meta.resolve('tsx/esm')`（Node 运行时）或打包后的入口，本仓都没有对等物
    /// （§485 已把这几样记作留后）。让这里**抛**而不是编一个假路径，是因为：
    /// 假路径会让 <see cref="WindowsJobProbe.Probe"/> 走到第 2 步"探不到"⇒ 返回 false——
    /// 结果**恰好正确**（本仓确实没有 runner），但原因错了；而抛出去时那条
    /// `catch` 的注释能让人一眼看出"是这儿没有实现"。
    /// </remarks>
    public static RunnerInvocation ResolveDefault() =>
        throw new NotSupportedException(
            "subprocess-local: the private Windows Job runner entry has no .NET host equivalent yet");

    /// <summary>
    /// 探一个入口是否可用（上游 <c>runnerInvocationAvailable</c>）。
    /// </summary>
    /// <param name="invocation">解析出来的调用。</param>
    /// <returns>恒 <see langword="false"/>：本仓没有可探的入口。</returns>
    /// <remarks>
    /// <b>⚠️ 恒 false 而不是恒 true。</b> 上游这一半要真 <c>accessSync(X_OK)</c>／<c>accessSync(R_OK)</c>
    /// （§485 已把那个族记作留后）。这里恒 false 让能力探测稳定地说"不可用"——
    /// 也就是稳定地走普通 spawn。说 true 会让上层去调用一个不存在的 runner。
    /// </remarks>
    public static bool IsAvailable(RunnerInvocation invocation) => false;
}

/// <summary>Win32 进程绑定的加载与 Job 支持探测。</summary>
/// <remarks>
/// <b>⚠️ 两个默认实现都抛。</b> 上游要 koffi 绑 kernel32 的 <c>CreateJobObject</c> 一族
/// 与 <c>IsProcessInJob</c>／<c>QueryInformationJobObject</c>（见差异 <c>C371</c> 记的那六条
/// P/Invoke）。本仓没有那半边 ⇒ 抛，让 <see cref="WindowsJobProbe.Probe"/> 的 catch 兜住、
/// 返回"不可用"。
/// </remarks>
public static class ProcessBindings
{
    /// <summary>加载 Win32 进程绑定。</summary>
    /// <returns>永不返回。</returns>
    /// <exception cref="NotSupportedException">总是抛出。</exception>
    public static object LoadDefault() =>
        throw new NotSupportedException(
            "subprocess-local: Win32 Job bindings are not ported (see C371)");

    /// <summary>探当前 token 的 Job 支持。</summary>
    /// <param name="bindings">绑定对象。</param>
    /// <exception cref="NotSupportedException">总是抛出。</exception>
    public static void ProbeCurrentTokenJobSupportDefault(object? bindings) =>
        throw new NotSupportedException(
            "subprocess-local: Win32 Job support probing is not ported (see C371)");
}

/// <summary>
/// 能力探测的可注入缝（上游 <c>WindowsJobInternals</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 注入缝是生产签名自带的。</b> 上游这个接口的注释是「Test seams for runner launch and
/// dynamic capability checks」，判据 `rechecks runner and empty Job support on every eligible spawn`
/// 与 `falls back when either runner or current Job capability is unavailable` 把五个缝全部脚本化。
/// 于是本片的两条判据零进程、零 Win32 调用、零平台依赖。
/// </remarks>
public sealed class WindowsJobInternals
{
    /// <summary>runner 的调用（给了就不再调 <see cref="ResolveRunnerInvocation"/>）。</summary>
    public RunnerInvocation? RunnerInvocation { get; init; }

    /// <summary>解析 runner 调用的替代实现。</summary>
    public Func<RunnerInvocation>? ResolveRunnerInvocation { get; init; }

    /// <summary>判一个 runner 调用是否可用的替代实现。</summary>
    public Func<RunnerInvocation, bool>? RunnerAvailable { get; init; }

    /// <summary>加载 Win32 绑定的替代实现。</summary>
    public Func<object>? LoadProcessBindings { get; init; }

    /// <summary>探当前 token 的 Job 支持的替代实现。</summary>
    public Action<object?>? ProbeCurrentTokenJobSupport { get; init; }
}
