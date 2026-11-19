namespace Dsh.Tools.Tests;

/// <summary>
/// Windows 进程表的真实 Win32 绑定（上游 <c>packages/subprocess/subprocess-local/src/windows-inspector.ts</c>
/// 的 <c>win32Bindings()</c> 那一半；判据 <c>tests/windows-inspector.spec.ts</c> 末尾那条
/// <c>describe('WindowsProcessInspector over the real koffi bindings')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落上游那两条 <c>win32</c> 专属判据。</b> 它们挂在
/// <c>process.platform === 'win32' ? describe : describe.skip</c> 后面——上游只在 Windows 上跑。
/// 本仓的跑道本来就是 Windows，而 §491 把 Toolhelp32 那半边真落了，
/// 于是这两条<strong>可以真跑</strong>（上游的 <c>C371</c> 差异条目随之转 <c>resolved</c>）。
/// </para>
/// <para>
/// <b>⚠️ 平台条件用「跳过」而不是「改成永真」。</b> 本仓的机器是 Windows，
/// 但判据不能因为「本机恰好是 Windows」就失去可判性——在别的平台上它必须<strong>明确跳过</strong>，
/// 而不是变成一条恒过的断言（那会让「这一族根本没测」与「这一族测过了」读起来一样）。
/// </para>
/// <para>
/// <b>⚠️ 注入缝是上游本来就有的那一层。</b> 上游的 <c>Win32Bindings</c> 是模块私有的
/// （koffi 绑定表），本仓把它放宽成 <c>internal</c> ＋ <c>InternalsVisibleTo</c>，
/// 为了让「读不到时怎么办」这一族语义可判——真实调用里「快照句柄无效」几乎不可达
/// （上游自己的注释就说它 <c>not producible through the public API</c>），
/// 不开口子就只能靠注释自证。
/// </para>
/// </remarks>
public sealed class WindowsProcessTableTests
{
    /// <summary>
    /// 一比一：<c>walks the live process table from the test runner itself</c>。
    /// </summary>
    /// <remarks>
    /// <b>本片的核心后果。</b> 真实 Toolhelp32 枚举走通 ⇒ 真实进程树走得出；
    /// 真实 <c>OpenProcess</c> ＋ <c>GetProcessTimes</c> ⇒ 那个身份真的读得到；
    /// 零超时等待返回 <c>WAIT_TIMEOUT</c> ⇒ <c>active</c> 为真。
    /// <b>「找到自己」不是「表非空」</b>——它证明的是「这一行确实是我」，
    /// 而 PID 复用会让「同一个 PID」不等于「同一个进程」，所以还要配对启动身份。
    /// </remarks>
    [Fact]
    public void WalksTheLiveProcessTableFromTheTestRunnerItself()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Toolhelp32 is a Win32 facility（上游同样只在 win32 上跑这条）");
        }

        var inspector = WindowsProcessInspectors.Create();
        var snapshot = inspector.Snapshot();
        var tree = snapshot.Tree(Environment.ProcessId);

        var self = Assert.Single(tree, member => member.Pid == Environment.ProcessId);

        Assert.True(snapshot.Alive(self));
        Assert.Equal(Environment.ProcessId, inspector.ForegroundPgid(Environment.ProcessId));
    }

    /// <summary>
    /// 一比一：<c>reports unreadable identities for absent processes and no-ops tree signalling</c>。
    /// </summary>
    /// <remarks>
    /// <b>「读不到」必须是 <see langword="false"/> 而不是抛。</b>
    /// 那个 <c>0x7FFFFFFF</c> 的 PID 不可能存在 ⇒ <c>OpenProcess</c> 打不开 ⇒
    /// 身份读不到 ⇒ <c>isAlive</c> 为假。
    /// <b>信号那一路也不许抛</b>：树已经不在了、或者 PID 非正，
    /// 都与 POSIX 上的 <c>ESRCH</c> 同等可容忍。
    /// </remarks>
    [Fact]
    public void ReportsUnreadableIdentitiesForAbsentProcessesAndNoOpsTreeSignalling()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("OpenProcess is a Win32 facility（上游同样只在 win32 上跑这条）");
        }

        var inspector = WindowsProcessInspectors.Create();

        Assert.False(inspector.IsAlive(new ProcessIdentity(0x7FFFFFFF, "absent")));

        var exception = Record.Exception(() => inspector.SignalGroup(0x7FFFFFFF, SubprocessTerminalSignal.Sigkill));
        Assert.Null(exception);

        exception = Record.Exception(() => inspector.SignalGroup(0x7FFFFFFF, SubprocessTerminalSignal.Sigterm));
        Assert.Null(exception);

        exception = Record.Exception(() => inspector.SignalGroup(0, SubprocessTerminalSignal.Sigkill));
        Assert.Null(exception);

        exception = Record.Exception(() =>
            inspector.SignalProcess(new ProcessIdentity(0x7FFFFFFF, "absent"), ProcessTerminationSignal.Sigkill));
        Assert.Null(exception);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<c>PROCESSENTRY32W</c> 的 ABI 尺寸被钉住。
    /// </summary>
    /// <remarks>
    /// <b>568 是契约。</b> 上游在 koffi 那侧钉了同一条
    /// （<c>if (PROCESSENTRY32W.size !== 568) throw</c>）。本仓把同一个数字写成常量，
    /// 并由生产代码在每次真实调用前复核——<b>那不是注释，是会抛的守卫</b>。
    /// </remarks>
    [Fact]
    public void TheToolhelp32RowLayoutIsPinnedToTheWindowsHeaders()
    {
        Assert.Equal(568, WindowsProcessTable.ProcessEntry32WSize);
        Assert.Equal(568, System.Runtime.InteropServices.Marshal.SizeOf<ProcessEntry32W>());

        // 守卫本身要能过（布局对得上），且它是真的守卫而不是空转。
        WindowsProcessTable.EnsureProcessEntry32WLayout();
    }

    /// <summary>
    /// 补上游判据的一处缺口：布局守卫<strong>真的会抛</strong>，不是一句注释。
    /// </summary>
    /// <remarks>
    /// <b>为什么把运行时尺寸做成参数。</b> 「守卫会抛」这件事必须<strong>可判</strong>，
    /// 而在真实运行里它几乎永远不抛（布局是对的）——不开口子就只剩注释自证。
    /// <b>守卫抛的是 <see cref="PlatformNotSupportedException"/></b>，
    /// 因为那说的是「这台机器／这个运行时的 ABI 对不上」，不是「调用方用错了」。
    /// </remarks>
    [Fact]
    public void TheLayoutGuardThrowsWhenTheRuntimeLayoutDoesNotMatch()
    {
        // 对得上 ⇒ 不抛。
        WindowsProcessTable.EnsureProcessEntry32WLayout(WindowsProcessTable.ProcessEntry32WSize);

        // 对不上 ⇒ 抛，且抛的是 PlatformNotSupportedException。
        var error = Assert.Throws<PlatformNotSupportedException>(
            () => WindowsProcessTable.EnsureProcessEntry32WLayout(556));

        Assert.Contains("568", error.Message, StringComparison.Ordinal);
        Assert.Contains("556", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 补上游判据的一处缺口：启动身份的<strong>顺序与进制</strong>被钉住。
    /// </summary>
    /// <remarks>
    /// <b>顺序是 <c>high:low</c>。</b> 上游是
    /// <c>`${record.dwHighDateTime}:${record.dwLowDateTime}</c>——写成 <c>low:high</c>
    /// 的话两侧算出的启动身份不同，而启动身份正是围住 PID 复用的那把锁。
    /// <b>进制是十进制、不补零。</b> JS 的模板串是十进制无填充；
    /// 写成十六进制或补零都会让同一进程的两侧算出不同的身份。
    /// </remarks>
    [Fact]
    public void TheStartIdentityIsTheHighThenLowDecimalPair()
    {
        Assert.Equal("31291426:278276310", WindowsProcessTable.FormatStarted(31291426u, 278276310u));
        Assert.Equal("0:0", WindowsProcessTable.FormatStarted(0u, 0u));
        Assert.Equal("1:2", WindowsProcessTable.FormatStarted(1u, 2u));

        // 高低位互换必须看得出来——否则这条判据在「顺序写反」的实现下也是绿的。
        Assert.NotEqual(
            WindowsProcessTable.FormatStarted(1u, 2u),
            WindowsProcessTable.FormatStarted(2u, 1u));
    }

    /// <summary>
    /// 补上游判据的一处缺口：<c>dwSize</c> 必填，缺了会让枚举<strong>静默返回空表</strong>。
    /// </summary>
    /// <remarks>
    /// <b>这是最危险的一族失败。</b> Win32 要求 <c>dwSize</c> 等于结构体尺寸，
    /// 否则 <c>Process32FirstW</c> 直接失败（实测错误码 24 <c>ERROR_INSUFFICIENT_BUFFER</c>）。
    /// 而那会让枚举<strong>返回空表且不报错</strong>——读起来像「这张表是空的」，
    /// 拆除路径会以为树已经空了。
    /// </remarks>
    [Fact]
    public void TheToolhelp32RowAlwaysCarriesItsOwnSize()
    {
        var entry = WindowsProcessTable.CreateEntry();

        Assert.Equal((uint)WindowsProcessTable.ProcessEntry32WSize, entry.DwSize);
        Assert.Equal(WindowsProcessTable.ExeFileNameLength, entry.SzExeFile.Length);
    }

    /// <summary>
    /// 补上游判据的一处缺口：真实枚举拿到的行是<strong>真行</strong>，
    /// 不是一堆零。
    /// </summary>
    /// <remarks>
    /// <b>「有行」不等于「行里有我」。</b> 上一条判据钉的是「表里能找到自己」，
    /// 这一条钉的是「表本身不是空的、而且父 PID 这一列不是恒零」——
    /// 后者专门抓「封送布局错了但恰好能跑」的那一类坏实现
    /// （PID 列读对了、父 PID 列读的是别处的字节）。
    /// </remarks>
    [Fact]
    public void TheRealProcessTableHasRowsAndRealParentLinks()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Toolhelp32 is a Win32 facility");
        }

        var entries = WindowsProcessTable.Snapshot();

        Assert.NotEmpty(entries);

        // 父 PID 不是恒零：系统上一定有进程的父不是 0（PID 0 与 1 除外）。
        Assert.Contains(entries, entry => entry.ParentPid != 0);
    }

    /// <summary>
    /// 补上游判据的一处缺口：真实进程状态读得到，方向是<strong>仍在跑</strong>。
    /// </summary>
    /// <remarks>
    /// <b><c>active</c> 的方向是「仍在跑」。</b> 零超时等待返回 <c>WAIT_TIMEOUT</c>
    /// 才说明进程还在跑；返回 <c>WAIT_OBJECT_0</c> 说明它已经退出了。
    /// 方向写反会让「已退出」被读成「活着」——拆除路径会一直等一个已经没了的进程。
    /// </remarks>
    [Fact]
    public void TheRealProcessStateOfThisProcessReadsAsStillRunning()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("OpenProcess is a Win32 facility");
        }

        var state = WindowsProcessTable.ProcessState(Environment.ProcessId);

        Assert.NotNull(state);
        Assert.True(state!.Active);
        Assert.NotEmpty(state.Started);
        Assert.Contains(':', state.Started);
    }

    /// <summary>
    /// 补上游判据的一处缺口：真实缺席进程的<strong>状态</strong>是「读不到」，
    /// 不是「空身份」、也不是「已退出」。
    /// </summary>
    /// <remarks>
    /// <b>三态要分清。</b> 空身份会让「漏检」与「缺席」变成同一件事；
    /// <c>active=false</c> 会让「已经退出」与「读不到」变成同一件事。
    /// 那个 <c>0x7FFFFFFF</c> 的 PID 不可能存在 ⇒ <c>OpenProcess</c> 打不开 ⇒ 读不到。
    /// </remarks>
    [Fact]
    public void AnAbsentProcessHasNoReadableStateAtAll()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("OpenProcess is a Win32 facility");
        }

        Assert.Null(WindowsProcessTable.ProcessState(0x7FFFFFFF));
        Assert.Null(WindowsProcessTable.ProcessState(0));
    }

    /// <summary>
    /// 补上游判据的一处缺口：<strong>快照句柄无效</strong>⇒ 空表，不是抛。
    /// </summary>
    /// <remarks>
    /// <b>这条只能靠注入判。</b> 真实调用里「快照句柄无效」几乎不可达
    /// （上游自己的注释就说它 <c>not producible through the public API</c>），
    /// 所以这里用注入的绑定把它造出来。
    /// <b>为什么是空表而不是抛。</b> 上游的 <c>if (isInvalidHandle(snapshot)) return []</c>
    /// 原样照搬：那说的是「没查到」，不是「这次失败」。
    /// 抛会被调用方读成「这次失败」——那与上游的读法不同。
    /// <b>⚠️ 还要钉「没去枚举」。</b> 只断言「结果是空表」的话，
    /// 一个「不检查句柄、直接拿去枚举」的实现也是绿的——
    /// 而拿一个无效句柄去枚举是未定义行为。
    /// </remarks>
    [Fact]
    public void AnInvalidSnapshotHandleYieldsAnEmptyTableRatherThanThrowing()
    {
        var bindings = new FakeBindings
        {
            SnapshotHandle = -1,
        };

        var entries = WindowsProcessTable.Snapshot(bindings);

        Assert.Empty(entries);
        Assert.Equal(0, bindings.CloseHandleCalls);

        // 关键：无效句柄**不该**被拿去枚举。
        Assert.Equal(0, bindings.FirstCalls);
        Assert.Equal(0, bindings.NextCalls);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<strong>枚举过程会把快照句柄还回去</strong>。
    /// </summary>
    /// <remarks>
    /// <b>句柄泄漏的后果不是「慢」，是「上限」。</b> 每次拆除轮询都拍一张快照；
    /// 泄漏一次就是漏一个内核句柄，跑够几万次就会撞上进程句柄上限，
    /// 届时连「拍快照」本身都会失败——而且失败得很晚、很难查。
    /// <b>即使枚举中途出错也必须还。</b>
    /// </remarks>
    [Fact]
    public void TheSnapshotHandleIsAlwaysReturned()
    {
        var bindings = new FakeBindings
        {
            SnapshotHandle = 4242,
            Rows = [new ProcessEntry32W { Th32ProcessId = 11, Th32ParentProcessId = 10 }],
        };

        var entries = WindowsProcessTable.Snapshot(bindings);

        Assert.Equal([new ProcessEntry(11, 10)], entries);
        Assert.Equal(1, bindings.CloseHandleCalls);
        Assert.Equal(4242, bindings.LastClosedHandle);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<strong>进程句柄也一定要还</strong>，
    /// 而且读失败的那条路同样要还。
    /// </summary>
    /// <remarks>
    /// <b>读失败的那条路最容易漏。</b> <c>GetProcessTimes</c> 失败时
    /// 上游是 <c>return undefined</c>——但那是在 <c>try</c> 里面，
    /// <c>finally</c> 里的 <c>closeHandle</c> 照样跑。本仓照搬那个 <c>finally</c>。
    /// </remarks>
    [Fact]
    public void TheProcessHandleIsReturnedEvenWhenTheTimesCannotBeRead()
    {
        var bindings = new FakeBindings
        {
            ProcessHandle = 77,
            GetProcessTimesSucceeds = false,
        };

        var state = WindowsProcessTable.ProcessState(bindings, 1234);

        Assert.Null(state);
        Assert.Equal(1, bindings.CloseHandleCalls);
        Assert.Equal(77, bindings.LastClosedHandle);
    }

    /// <summary>
    /// 补上游判据的一处缺口：等待返回<strong>意外值</strong>⇒ 读不到。
    /// </summary>
    /// <remarks>
    /// <b>意外值不能被当成「还在跑」。</b> 上游是
    /// <c>if (wait !== WAIT_OBJECT_0 &amp;&amp; wait !== WAIT_TIMEOUT) return undefined</c>。
    /// 把它当成「还在跑」会把一个读不准的进程记成活的；当成「已退出」会把一个
    /// 真的在跑的进程记成死的——两者都比「读不到」更坏。
    /// </remarks>
    [Fact]
    public void AnUnexpectedWaitResultMeansTheProcessCannotBeRead()
    {
        var bindings = new FakeBindings
        {
            ProcessHandle = 88,
            WaitResult = 0xFFFFFFFF,
        };

        var state = WindowsProcessTable.ProcessState(bindings, 1234);

        Assert.Null(state);
        Assert.Equal(1, bindings.CloseHandleCalls);
    }

    /// <summary>
    /// 补上游判据的一处缺口：等待返回 <c>WAIT_OBJECT_0</c> ⇒ <strong>已退出</strong>，
    /// 而 <c>WAIT_TIMEOUT</c> ⇒ 仍在跑。
    /// </summary>
    /// <remarks>
    /// <b>两个方向都要钉。</b> 只钉「超时⇒活着」的话，
    /// 把 <c>active</c> 写成恒真的实现也会是绿的。
    /// </remarks>
    [Fact]
    public void TheWaitResultDecidesWhetherTheProcessIsStillRunning()
    {
        var running = WindowsProcessTable.ProcessState(
            new FakeBindings { ProcessHandle = 1, WaitResult = WindowsProcessTable.WaitTimeout },
            1234);
        var exited = WindowsProcessTable.ProcessState(
            new FakeBindings { ProcessHandle = 2, WaitResult = WindowsProcessTable.WaitObject0 },
            1234);

        Assert.NotNull(running);
        Assert.True(running!.Active);
        Assert.NotNull(exited);
        Assert.False(exited!.Active);

        // 两者必须给出同一个启动身份格式——身份与存活是两个独立的问题。
        Assert.Equal(running.Started, exited.Started);
        Assert.Matches(@"^\d+:\d+$", running.Started);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<c>OpenProcess</c> 打不开 ⇒ 读不到（不是抛、不是「已退出」）。
    /// </summary>
    /// <remarks>
    /// <b>这一条最容易被实现成「抛」。</b> 「进程读不到」在整条拆除链路上是常态
    /// （进程已经退出了、权限不够），它必须是一次普通的「读不到」。
    /// </remarks>
    [Fact]
    public void AProcessWhoseHandleCannotBeOpenedIsUnreadableRatherThanFatal()
    {
        var bindings = new FakeBindings
        {
            ProcessHandle = 0,
        };

        var state = WindowsProcessTable.ProcessState(bindings, 1234);

        Assert.Null(state);
        Assert.Equal(0, bindings.CloseHandleCalls);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<strong>访问掩码与继承标志</strong>按上游那副发。
    /// </summary>
    /// <remarks>
    /// <b>掩码少了 <c>SYNCHRONIZE</c> 就等不了。</b> 零超时等待要句柄带同步权限；
    /// 少了 <c>PROCESS_QUERY_LIMITED_INFORMATION</c> 就读不到创建时间。
    /// <b>继承标志必须是假。</b> 传真会把句柄泄给子进程。
    /// </remarks>
    [Fact]
    public void TheProcessIsOpenedWithTheUpstreamAccessMaskAndWithoutInheritance()
    {
        var bindings = new FakeBindings { ProcessHandle = 5 };

        _ = WindowsProcessTable.ProcessState(bindings, 1234);

        Assert.Equal(
            WindowsProcessTable.ProcessQueryLimitedInformation | WindowsProcessTable.Synchronize,
            bindings.LastOpenAccess);
        Assert.False(bindings.LastOpenInheritHandle);
        Assert.Equal(1234u, bindings.LastOpenPid);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<strong>快照标志</strong>是「只快照进程」。
    /// </summary>
    /// <remarks>
    /// <b>标志错了会静默少一类行。</b> <c>TH32CS_SNAPPROCESS</c> 是 0x2；
    /// 少传或传错都可能在不报错的情况下拍出一张缺行的表——
    /// 那种表读起来像「那些进程不存在」。
    /// </remarks>
    [Fact]
    public void TheSnapshotFlagIsSnapshotProcessesOnly()
    {
        var bindings = new FakeBindings { SnapshotHandle = 3 };

        _ = WindowsProcessTable.Snapshot(bindings);

        Assert.Equal(WindowsProcessTable.Th32CsSnapProcess, bindings.LastSnapshotFlags);
        Assert.Equal(0u, bindings.LastSnapshotProcessId);
    }

    /// <summary>
    /// 补上游判据的一处缺口：枚举<strong>逐行读到底</strong>，不是只读第一行。
    /// </summary>
    /// <remarks>
    /// <b>只读第一行的实现也是绿的</b>——只要判据只问「表非空」。
    /// 这一条钉的是「读到 <c>Process32NextW</c> 返回假为止」，
    /// 而且每一行的 PID／父 PID 都要被带走。
    /// </remarks>
    [Fact]
    public void TheSnapshotReadsEveryRowUntilTheTableIsExhausted()
    {
        var bindings = new FakeBindings
        {
            SnapshotHandle = 9,
            Rows =
            [
                new ProcessEntry32W { Th32ProcessId = 100, Th32ParentProcessId = 1 },
                new ProcessEntry32W { Th32ProcessId = 101, Th32ParentProcessId = 100 },
                new ProcessEntry32W { Th32ProcessId = 102, Th32ParentProcessId = 101 },
            ],
        };

        var entries = WindowsProcessTable.Snapshot(bindings);

        Assert.Equal(
            [
                new ProcessEntry(100, 1),
                new ProcessEntry(101, 100),
                new ProcessEntry(102, 101),
            ],
            entries);
        Assert.Equal(1, bindings.FirstCalls);
        Assert.Equal(3, bindings.NextCalls);
    }

    /// <summary>
    /// 补上游判据的一处缺口：真实枚举出来的行能<strong>喂给树遍历</strong>，
    /// 树遍历给出的身份是<strong>真的</strong>。
    /// </summary>
    /// <remarks>
    /// <b>这一条把两半接起来。</b> 前面的判据各钉一半（枚举对不对、状态对不对），
    /// 这一条钉的是「两者接起来之后，拆除路径真的能拿到一棵带真身份的树」。
    /// <b>判据盯的是「树里的自己那一个身份与直接读到的状态是同一个」。</b>
    /// </remarks>
    [Fact]
    public void TheRealTreeCarriesTheSameIdentityAsADirectStateRead()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Toolhelp32 is a Win32 facility");
        }

        var inspector = WindowsProcessInspectors.Create();
        var tree = inspector.Snapshot().Tree(Environment.ProcessId);
        var self = Assert.Single(tree, member => member.Pid == Environment.ProcessId);
        var direct = WindowsProcessTable.ProcessState(Environment.ProcessId);

        Assert.NotNull(direct);
        Assert.Equal(direct!.Started, self.Started);
    }

    /// <summary>注入的 Win32 绑定（记录每一次调用，并按脚本喂回结果）。</summary>
    private sealed class FakeBindings : IWin32ProcessBindings
    {
        /// <summary>拍快照时返回的句柄。</summary>
        public nint SnapshotHandle { get; set; } = 1;

        /// <summary>打开进程时返回的句柄。</summary>
        public nint ProcessHandle { get; set; } = 1;

        /// <summary>枚举出来的行（按顺序）。</summary>
        public List<ProcessEntry32W> Rows { get; set; } = [];

        /// <summary><c>GetProcessTimes</c> 是否成功。</summary>
        public bool GetProcessTimesSucceeds { get; set; } = true;

        /// <summary>等待返回的结果。</summary>
        public uint WaitResult { get; set; } = WindowsProcessTable.WaitTimeout;

        /// <summary><c>CloseHandle</c> 被调用的次数。</summary>
        public int CloseHandleCalls { get; private set; }

        /// <summary>最后被关掉的那个句柄。</summary>
        public nint LastClosedHandle { get; private set; }

        /// <summary><c>Process32FirstW</c> 被调用的次数。</summary>
        public int FirstCalls { get; private set; }

        /// <summary><c>Process32NextW</c> 被调用的次数。</summary>
        public int NextCalls { get; private set; }

        /// <summary>最后一次拍快照用的标志。</summary>
        public uint LastSnapshotFlags { get; private set; }

        /// <summary>最后一次拍快照用的进程号。</summary>
        public uint LastSnapshotProcessId { get; private set; }

        /// <summary>最后一次开进程用的访问掩码。</summary>
        public uint LastOpenAccess { get; private set; }

        /// <summary>最后一次开进程时的继承标志。</summary>
        public bool LastOpenInheritHandle { get; private set; }

        /// <summary>最后一次开进程的进程号。</summary>
        public uint LastOpenPid { get; private set; }

        /// <inheritdoc />
        public nint CreateToolhelp32Snapshot(uint flags, uint processId)
        {
            LastSnapshotFlags = flags;
            LastSnapshotProcessId = processId;
            return SnapshotHandle;
        }

        /// <inheritdoc />
        public bool Process32FirstW(nint snapshot, ref ProcessEntry32W entry)
        {
            FirstCalls += 1;
            return Fill(ref entry, 0);
        }

        /// <inheritdoc />
        public bool Process32NextW(nint snapshot, ref ProcessEntry32W entry)
        {
            NextCalls += 1;
            return Fill(ref entry, NextCalls);
        }

        /// <inheritdoc />
        public nint OpenProcess(uint access, bool inheritHandle, uint pid)
        {
            LastOpenAccess = access;
            LastOpenInheritHandle = inheritHandle;
            LastOpenPid = pid;
            return ProcessHandle;
        }

        /// <inheritdoc />
        public bool GetProcessTimes(
            nint process,
            out WindowsFileTime creation,
            out WindowsFileTime exit,
            out WindowsFileTime kernel,
            out WindowsFileTime user)
        {
            creation = new WindowsFileTime { DwHighDateTime = 31291426u, DwLowDateTime = 278276310u };
            exit = default;
            kernel = default;
            user = default;
            return GetProcessTimesSucceeds;
        }

        /// <inheritdoc />
        public uint WaitForSingleObject(nint handle, uint milliseconds) => WaitResult;

        /// <inheritdoc />
        public bool CloseHandle(nint handle)
        {
            CloseHandleCalls += 1;
            LastClosedHandle = handle;
            return true;
        }

        private bool Fill(ref ProcessEntry32W entry, int index)
        {
            if (index >= Rows.Count)
            {
                return false;
            }

            var row = Rows[index];
            entry.Th32ProcessId = row.Th32ProcessId;
            entry.Th32ParentProcessId = row.Th32ParentProcessId;
            return true;
        }
    }
}
