namespace Dsh.Tools.Tests;

/// <summary>
/// Windows Job 能力探测（上游 <c>packages/subprocess/subprocess-local/src/windows-job.ts</c> 的
/// <c>probeWindowsJob</c>；判据 <c>tests/windows-job.spec.ts</c> 的
/// <c>describe('Windows Job capability')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落<strong>能力探测</strong>这一个纯决策函数。</b> 上游 `windows-job.ts` 还有整套
/// 「父侧经私有 IPC 启动 runner、runner 独占 Job 句柄、目标退出映射、终止投递」的机制
/// （<c>launchWindowsJob</c> 一族 ＋ <c>WindowsJobOwner</c> 的七条语义，判据 `describe('Windows parent
/// runner contract')` 的 **20 余条**）。那一整片要真 IPC 通道、真 <c>ChildProcess</c>、真 Win32 Job
/// 绑定，且判据全靠在 <c>FakeChild</c> 上做事件仿真 ⇒ 与本片**不是同一族**，如实留后。
/// </para>
/// <para>
/// <b>⚠️ 注入缝是生产签名自带的。</b> 上游 <c>WindowsJobInternals</c> 的注释是
/// 「Test seams for runner launch and dynamic capability checks」；本片落的这两条判据把五个缝
/// 全部脚本化 ⇒ 零进程、零 Win32 调用、零平台依赖。
/// </para>
/// <para>
/// <b>⚠️ 上游第 1 条判据（<c>uses the production dependency paths by default</c>）不落。</b>
/// 它靠 <c>vi.doMock('node:child_process')</c> 与 <c>vi.doMock('@deepseek-ai/dsh-win32-process')</c>
/// 替换**模块导出**——C# 没有对应面（§488 的 <c>C373</c> 已记录同类限制）。本片改为在**默认值那一端**
/// 钉住形状：默认的 <see cref="RunnerInvocation.ResolveDefault"/> 与
/// <see cref="ProcessBindings.LoadDefault"/> 都抛 <see cref="NotSupportedException"/>，
/// 于是不带任何缝调用 <see cref="WindowsJobProbe.Probe"/> 必须返回 <see langword="false"/>
/// 而不是抛出去（T650）。
/// </para>
/// </remarks>
public sealed class WindowsJobProbeTests
{
    /// <summary>
    /// 一比一：<c>rechecks runner and empty Job support on every eligible spawn</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这条判据的全部价值在"两次都调"上。</b> 同一次运行里 Job 支持可能变——当前进程一旦被
    /// 放进一个带 <c>JOB_OBJECT_LIMIT_BREAKAWAY_OK</c> 的外层 Job 之后就不能再嵌套。
    /// 缓存一次探测结果会让后续 spawn 用一个已经作废的判断，于是第二条命令会去走一条
    /// **当前已经不可用**的快路径。
    /// </para>
    /// <para>
    /// 判据断的是**三个缝各被调用两次**，而不是"两次都返回 true"——后者在缓存的实现里也会成立
    /// （缓存返回同一个 true），所以它证明不了重查。
    /// </para>
    /// </remarks>
    [Fact]
    public void RechecksRunnerAndJobSupportOnEveryProbe()
    {
        var runnerAvailableCalls = 0;
        var loadCalls = 0;
        var probeCalls = 0;

        var internals = new WindowsJobInternals
        {
            RunnerInvocation = new RunnerInvocation(@"C:\node.exe", [@"C:\runner.js"]),
            RunnerAvailable = _ =>
            {
                runnerAvailableCalls++;
                return true;
            },
            LoadProcessBindings = () =>
            {
                loadCalls++;
                return new object();
            },
            ProbeCurrentTokenJobSupport = _ => probeCalls++,
        };

        Assert.True(WindowsJobProbe.Probe(internals));
        Assert.True(WindowsJobProbe.Probe(internals));

        Assert.Equal(2, runnerAvailableCalls);
        Assert.Equal(2, loadCalls);
        Assert.Equal(2, probeCalls);
    }

    /// <summary>
    /// 一比一：<c>falls back when either runner or current Job capability is unavailable</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三条失败路径各钉一次，而且都不许抛。</b>
    /// </para>
    /// <list type="number">
    /// <item><b>解析 runner 就抛</b>（<c>resolveRunnerInvocation</c> 失败）⇒ <see langword="false"/>。</item>
    /// <item><b>解析出来了但探不到</b>（<c>runnerAvailable</c> 给 false）⇒ <see langword="false"/>。</item>
    /// <item><b>绑定加载抛</b>（Win32 那一层不存在）⇒ <see langword="false"/>。</item>
    /// </list>
    /// <para>
    /// 这里是**能力探测**不是**执行**：答"不能"就该走普通 spawn。把探测异常冒出去会让一次
    /// 本来能用的普通 spawn 因为一个可选优化失败而整体失败。
    /// </para>
    /// </remarks>
    [Fact]
    public void FallsBackWhenEitherRunnerOrJobCapabilityIsUnavailable()
    {
        // ① 解析 runner 就抛。
        Assert.False(WindowsJobProbe.Probe(new WindowsJobInternals
        {
            ResolveRunnerInvocation = () => throw new InvalidOperationException("runner resolution failed"),
        }));

        // ② 解析出来了但探不到。
        Assert.False(WindowsJobProbe.Probe(new WindowsJobInternals
        {
            RunnerInvocation = new RunnerInvocation("/missing", []),
            RunnerAvailable = _ => false,
        }));

        // ③ 绑定加载抛。
        Assert.False(WindowsJobProbe.Probe(new WindowsJobInternals
        {
            RunnerInvocation = new RunnerInvocation(@"C:\node.exe", []),
            RunnerAvailable = _ => true,
            LoadProcessBindings = () => throw new InvalidOperationException("bindings missing"),
        }));
    }

    /// <summary>
    /// 补判据：不给任何缝时，<b>默认实现抛 <see cref="NotSupportedException"/> 但探测仍返回
    /// <see langword="false"/></b>，不把异常冒给调用方。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条替代上游第 1 条判据（`uses the production dependency paths by default`）。</b>
    /// 上游用 <c>vi.doMock</c> 替换模块导出，C# 无对应面。于是把可观察面挪到
    /// **「默认路径走不通时行为是什么」**上：必须返回 false 而不是抛。
    /// <para>
    /// <b>⚠️ §502 更新：Win32 Job 绑定已真落。</b> <c>ProcessBindings.LoadDefault</c> 与
    /// <c>ProbeCurrentTokenJobSupportDefault</c> 现在走真的 kernel32（§502 的
    /// <see cref="WindowsJobObject"/>），**不再抛**。所以本条只剩两件事要判：
    /// ① <b>默认路径整体仍报不可用</b>——因为 <c>RunnerInvocation.ResolveDefault</c> 仍抛
    /// （私有 runner 入口的 .NET 等价物属 <c>C374</c> 编排层，未落）；
    /// ② <b>那个抛被 catch 兜住、不冒给调用方</b>。
    /// </para>
    /// <para>
    /// <b>为什么不把「绑定已经真落」也钉在这里。</b> 那由 <c>WindowsJobObjectTests</c> 单独钉
    /// （含一条真跑）。本条的职责只有「Probe 永不抛」这一条对外契约。
    /// </para>
    /// </remarks>
    [Fact]
    public void AProbeWithoutSeamsReportsUnavailableInsteadOfThrowing()
    {
        // 不传任何缝 ⇒ 默认解析仍抛（runner 入口未落）⇒ 必须被 catch 兜住。
        Assert.False(WindowsJobProbe.Probe());
        Assert.False(WindowsJobProbe.Probe(null));

        // runner 入口解析仍然「没有对等物」：抛是诚实表达，不是静默返回假值。
        Assert.Throws<NotSupportedException>(() => RunnerInvocation.ResolveDefault());

        // 探可用性恒 false：本仓没有可探的入口，说 true 会让上层去调一个不存在的 runner。
        Assert.False(RunnerInvocation.IsAvailable(new RunnerInvocation("/anything", [])));
    }

    /// <summary>
    /// 补判据：<b>显式给的 <see cref="WindowsJobInternals.RunnerInvocation"/> 胜过解析函数。</b>
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 上游是 <c>internals.runnerInvocation ?? (internals.resolveRunnerInvocation ?? 宿主默认)()</c>。</b>
    /// 这个 <c>??</c> 链的后果：两个都给了的时候，**解析函数根本不该被调用**。反过来的话，
    /// 一个只想"用它自己算好的那个入口"的调用方会付出一次多余解析（那在真机上意味着又一次
    /// `import.meta.resolve`，而在某些沙箱里那一步会抛），于是显式值被解析失败连带毁掉。
    /// </remarks>
    [Fact]
    public void AnExplicitInvocationWinsAndSkipsResolution()
    {
        var resolved = 0;
        var internals = new WindowsJobInternals
        {
            RunnerInvocation = new RunnerInvocation(@"C:\explicit.exe", ["a"]),
            ResolveRunnerInvocation = () =>
            {
                resolved++;
                throw new InvalidOperationException("must not be called");
            },
            RunnerAvailable = _ => true,
            LoadProcessBindings = () => new object(),
            ProbeCurrentTokenJobSupport = _ => { },
        };

        Assert.True(WindowsJobProbe.Probe(internals));
        Assert.Equal(0, resolved);
    }
}
