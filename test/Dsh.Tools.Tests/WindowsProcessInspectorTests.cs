namespace Dsh.Tools.Tests;

/// <summary>
/// Windows 进程表检查器（上游 <c>packages/subprocess/subprocess-local/src/windows-inspector.ts</c>；
/// 判据 <c>tests/windows-inspector.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落 11 条 host-independent 判据（上游 13 条里的 11 条）。</b>
/// 上游另 2 条挂在 <c>describe.skip</c> 后面（<c>process.platform === 'win32'</c> 才跑），
/// 它们要**真 Toolhelp32 绑定**——本片不落那半边（如实留后，见
/// <see cref="WindowsProcessInspectorDefaults"/>），所以那 2 条**不声明后果**。
/// </para>
/// <para>
/// <b>⚠️ 注入缝是生产签名自带的。</b> 上游的 <c>WindowsProcessInspectorInternals</c> 写在
/// 生产构造签名里（<c>constructor(private readonly internals = defaultWindowsProcessInternals())</c>），
/// 本片照搬（<see cref="IWindowsProcessInternals"/>）。这不是为测试后开的缝。
/// </para>
/// <para>
/// <b>⚠️ 一处形状差（§198 改钉等价后果、不新增号）：</b> 上游那条「隐藏默认 taskkill 辅助窗口」
/// 用 <c>vi.mock('node:child_process')</c> 替换模块导出——C# 没有对应的模块导出替换面。
/// 上游观察的是 <c>spawnSync</c> 的调用形状（可执行名、argv、<c>windowsHide: true</c>）；
/// 本仓把它拆成两半各钉一次：① <see cref="WindowsProcessInspectorDefaults.TaskkillArguments"/>
/// 钉住 <strong>argv 拼装</strong>（<c>/PID</c>／<c>/T</c>／<c>/F</c>）；
/// ② 判据另钉 <strong>无窗口启动</strong>这一事实——上游的 <c>windowsHide: true</c> 在
/// C# 侧的等价物是 <c>ProcessStartInfo.CreateNoWindow = true</c>（本仓
/// <c>Dsh.Infra</c> 的 <c>SystemProcessRunner</c> 已有这个先例）。
/// </para>
/// <para>
/// <b>⚠️ 缺席 ≠ 默认值 ≠ 空串。</b> <c>ProcessState</c> 读不到时给 <see langword="null"/>，
/// 树遍历据此把该成员<strong>排除</strong>（漏检），不是给它一个空身份。
/// </para>
/// </remarks>
public sealed class WindowsProcessInspectorTests
{
    /// <summary>假 internals（等价于上游的 <c>fakeInternals()</c>）。</summary>
    private sealed class FakeInternals : IWindowsProcessInternals
    {
        private readonly List<ProcessEntry> _entries = [];
        private readonly Dictionary<int, WindowsProcessState> _states = [];

        /// <summary>进程表被枚举的次数。</summary>
        public int Enumerations { get; private set; }

        /// <summary>进程状态被读的次数。</summary>
        public int StateReads { get; private set; }

        /// <summary>被终止的（PID，强制）对。</summary>
        public List<(int Pid, bool Force)> Kills { get; } = [];

        /// <summary>加一行表记录；给了 <paramref name="started"/> 就同时登记身份。</summary>
        public void Add(ProcessEntry entry, string? started = null, bool active = true)
        {
            _entries.Add(entry);
            if (started is not null)
            {
                _states[entry.Pid] = new WindowsProcessState(started, active);
            }
        }

        public IReadOnlyList<ProcessEntry> Snapshot()
        {
            Enumerations += 1;
            return [.. _entries];
        }

        public WindowsProcessState? ProcessState(int pid)
        {
            StateReads += 1;
            return _states.GetValueOrDefault(pid);
        }

        public void Taskkill(int pid, bool force) => Kills.Add((pid, force));
    }

    /// <summary>一比一：<c>enumerates the process table only for questions that need it</c>。</summary>
    /// <remarks>
    /// <b>存活是逐句柄的问题。</b> 只问存活的快照一次 Toolhelp32 都不付——
    /// Windows 的拆除轮询正是每 25 毫秒这么问一次。
    /// </remarks>
    [Fact]
    public void EnumeratesTheProcessTableOnlyForQuestionsThatNeedIt()
    {
        var fake = new FakeInternals();
        fake.Add(new ProcessEntry(10, 0), "t10");
        fake.Add(new ProcessEntry(11, 10), "t11");
        var inspector = new WindowsProcessInspector(fake);

        var observed = inspector.Snapshot();
        Assert.True(observed.Alive(new ProcessIdentity(11, "t11")));
        Assert.Equal(0, fake.Enumerations);

        Assert.Equal(2, observed.Tree(10).Count);
        Assert.Equal(1, fake.Enumerations);

        // 第二个树问题复用同一次观察。
        observed.Tree(10);
        Assert.Equal(1, fake.Enumerations);
    }

    /// <summary>一比一：<c>walks a table children-first with readable identities only</c>。</summary>
    [Fact]
    public void WalksATableChildrenFirstWithReadableIdentitiesOnly()
    {
        var started = (int pid) => pid == 12 ? null : $"t{pid}";

        var tree = WindowsProcessTree.Walk(
            [
                new ProcessEntry(10, 0),
                new ProcessEntry(11, 10),
                new ProcessEntry(12, 11),
                new ProcessEntry(13, 11),
                new ProcessEntry(14, 10),
            ],
            10,
            started);

        Assert.Equal(
            [
                new ProcessIdentity(13, "t13"),
                new ProcessIdentity(11, "t11"),
                new ProcessIdentity(14, "t14"),
                new ProcessIdentity(10, "t10"),
            ],
            tree);
    }

    /// <summary>一比一：<c>returns an empty walk for an absent root</c>。</summary>
    [Fact]
    public void ReturnsAnEmptyWalkForAnAbsentRoot()
    {
        var tree = WindowsProcessTree.Walk([new ProcessEntry(10, 0)], 99, _ => "t");

        Assert.Empty(tree);
    }

    /// <summary>一比一：<c>terminates on a parent cycle instead of recursing forever</c>。</summary>
    [Fact]
    public void TerminatesOnAParentCycleInsteadOfRecursingForever()
    {
        var entries = new[] { new ProcessEntry(10, 11), new ProcessEntry(11, 10) };

        var tree = WindowsProcessTree.Walk(entries, 10, _ => "t");

        Assert.Equal(2, tree.Count);
    }

    /// <summary>
    /// 一比一：<c>hides the default taskkill helper window for both termination tiers</c>。
    /// </summary>
    /// <remarks>
    /// <b>上游观察 <c>spawnSync</c> 的调用形状；本仓拆成两半。</b>
    /// ① argv 拼装由 <see cref="WindowsProcessInspectorDefaults.TaskkillArguments"/> 钉；
    /// ② 「无辅助窗口」这一事实由 <see cref="TheDefaultTaskkillHelperRunsWithoutAVisibleWindow"/> 钉。
    /// </remarks>
    [Fact]
    public void HidesTheDefaultTaskkillHelperWindowForBothTerminationTiers()
    {
        Assert.Equal(
            ["/PID", "77", "/T", "/F"],
            WindowsProcessInspectorDefaults.TaskkillArguments(77, force: true));

        Assert.Equal(
            ["/PID", "78", "/T"],
            WindowsProcessInspectorDefaults.TaskkillArguments(78, force: false));
    }

    /// <summary>
    /// 补上游那条判据的另一半：默认 taskkill 辅助进程<strong>不弹窗口</strong>。
    /// </summary>
    /// <remarks>
    /// <b>这是上游 <c>windowsHide: true</c> 的等价后果。</b> C# 没有 <c>windowsHide</c>，
    /// 它的等价物是 <c>ProcessStartInfo.CreateNoWindow = true</c>——本仓
    /// <c>Dsh.Infra</c> 的 <c>SystemProcessRunner</c> 已有这个先例。
    /// </remarks>
    [Fact]
    public void TheDefaultTaskkillHelperRunsWithoutAVisibleWindow()
    {
        var startInfo = WindowsProcessInspectorDefaults.TaskkillStartInfo(77, force: true);

        Assert.Equal("taskkill", startInfo.FileName);
        Assert.True(startInfo.CreateNoWindow);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal(
            ["/PID", "77", "/T", "/F"],
            startInfo.ArgumentList.ToArray());
    }

    /// <summary>一比一：<c>exposes the shell pid as the pseudo foreground group and never proves stdin waits</c>。</summary>
    [Fact]
    public void ExposesTheShellPidAsThePseudoForegroundGroupAndNeverProvesStdinWaits()
    {
        var fake = new FakeInternals();
        var inspector = new WindowsProcessInspector(fake);

        Assert.Equal(77, inspector.ForegroundPgid(77));
        Assert.False(inspector.IsStdinWaiting(77, 10));
        Assert.Empty(inspector.Snapshot().Session(77));
    }

    /// <summary>一比一：<c>delegates tree walks and identity checks to the internals</c>。</summary>
    [Fact]
    public void DelegatesTreeWalksAndIdentityChecksToTheInternals()
    {
        var fake = new FakeInternals();
        fake.Add(new ProcessEntry(10, 0), "t10");
        fake.Add(new ProcessEntry(11, 10), "t11");
        var inspector = new WindowsProcessInspector(fake);

        Assert.Equal(
            [
                new ProcessIdentity(11, "t11"),
                new ProcessIdentity(10, "t10"),
            ],
            inspector.Snapshot().Tree(10));

        Assert.True(inspector.IsAlive(new ProcessIdentity(11, "t11")));
        Assert.False(inspector.IsAlive(new ProcessIdentity(11, "stale")));
        Assert.False(inspector.IsAlive(new ProcessIdentity(99, "t99")));

        fake.Add(new ProcessEntry(12, 10), "t12", active: false);
        Assert.False(inspector.IsAlive(new ProcessIdentity(12, "t12")));
    }

    /// <summary>一比一：<c>maps SIGKILL to a forced taskkill and other signals to the grace form</c>。</summary>
    [Fact]
    public void MapsSigkillToAForcedTaskkillAndOtherSignalsToTheGraceForm()
    {
        var fake = new FakeInternals();
        var inspector = new WindowsProcessInspector(fake);

        inspector.SignalGroup(77, SubprocessTerminalSignal.Sigkill);
        inspector.SignalGroup(77, SubprocessTerminalSignal.Sigterm);
        inspector.SignalGroup(0, SubprocessTerminalSignal.Sigkill);

        Assert.Equal([(77, true), (77, false), (0, true)], fake.Kills);
    }

    /// <summary>一比一：<c>signals a process only while its start identity matches</c>。</summary>
    [Fact]
    public void SignalsAProcessOnlyWhileItsStartIdentityMatches()
    {
        var fake = new FakeInternals();
        fake.Add(new ProcessEntry(10, 0), "t10");
        fake.Add(new ProcessEntry(11, 10), "t11", active: false);
        var inspector = new WindowsProcessInspector(fake);

        inspector.SignalProcess(new ProcessIdentity(10, "t10"), ProcessTerminationSignal.Sigkill);
        inspector.SignalProcess(new ProcessIdentity(11, "t11"), ProcessTerminationSignal.Sigkill);
        inspector.SignalProcess(new ProcessIdentity(10, "stale"), ProcessTerminationSignal.Sigterm);

        Assert.Equal([(10, true)], fake.Kills);
    }

    /// <summary>一比一：<c>accepts an injected internals factory through the creator</c>。</summary>
    [Fact]
    public void AcceptsAnInjectedInternalsFactoryThroughTheCreator()
    {
        var fake = new FakeInternals();

        Assert.IsType<WindowsProcessInspector>(WindowsProcessInspectors.Create(fake));
        Assert.IsType<WindowsProcessInspector>(WindowsProcessInspectors.Create());
    }

    /// <summary>一比一：<c>rejects null, zero, and the all-ones INVALID_HANDLE_VALUE forms</c>。</summary>
    [Fact]
    public void RejectsNullZeroAndTheAllOnesInvalidHandleValueForms()
    {
        Assert.True(WindowsNativeHandle.IsInvalid(null));
        Assert.True(WindowsNativeHandle.IsInvalid(0));
        Assert.True(WindowsNativeHandle.IsInvalid(-1));
        Assert.True(WindowsNativeHandle.IsInvalid(unchecked((nint)0xFFFFFFFFFFFFFFFF)));
        Assert.False(WindowsNativeHandle.IsInvalid(1234));
    }

    /// <summary>
    /// 补上游那条判据的一处缺口：PID 非正时<strong>不起</strong> taskkill。
    /// </summary>
    /// <remarks>
    /// <b>上游的 <c>if (pid &lt;= 0) return</c> 在 <c>taskkillTree</c> 内部</b>——
    /// 上游那条 <c>signalGroup(0, 'SIGKILL')</c> 的判据走的是注入的 fake，
    /// 记下 <c>[0, true]</c>，所以它压根没测这层守卫。
    /// 本仓把它做成生产真正调用的纯函数
    /// （<see cref="WindowsProcessInspectorDefaults.ShouldSkipTaskkill"/>），
    /// 判据钉的是它，<strong>不是</strong>副本。
    /// </remarks>
    [Fact]
    public void TheDefaultTaskkillHelperIsNeverStartedForANonPositivePid()
    {
        Assert.True(WindowsProcessInspectorDefaults.ShouldSkipTaskkill(0));
        Assert.True(WindowsProcessInspectorDefaults.ShouldSkipTaskkill(-1));
        Assert.True(WindowsProcessInspectorDefaults.ShouldSkipTaskkill(int.MinValue));
        Assert.False(WindowsProcessInspectorDefaults.ShouldSkipTaskkill(1));
    }

    /// <summary>
    /// 补上游那条判据的一处形状差：<c>ProcessSnapshot.complete</c> 在 Windows 侧<strong>未验证</strong>。
    /// </summary>
    /// <remarks>
    /// <b>缺席不是 <c>false</c>。</b> 上游的 <c>complete</c> 是可选属性，缺席表示「没验证过」，
    /// 而不是「扫过且漏了行」。本仓用可空布尔表达同一个三态：<c>null</c> 是未验证，
    /// <c>false</c> 才是「漏了行」。
    /// </remarks>
    [Fact]
    public void TheWindowsSnapshotNeverClaimsToHaveVerifiedTheTable()
    {
        var fake = new FakeInternals();
        fake.Add(new ProcessEntry(10, 0), "t10");
        var inspector = new WindowsProcessInspector(fake);

        Assert.Null(inspector.Snapshot().Complete);
    }
}
