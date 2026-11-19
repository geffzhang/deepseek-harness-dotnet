namespace Dsh.Tools;

/// <summary>
/// 终端子进程可以收的信号（上游 <c>SubprocessTerminalSignal</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 形状差：本仓自带这个词表，不复用 BCL 的 <c>System.Runtime.InteropServices.PosixSignal</c>。</b>
/// 上游这个词表是「subprocess 自己的信号词汇」，成员含 <c>SIGTSTP</c>／<c>SIGHUP</c>——
/// 这些在 POSIX 上是真的，但 Windows 上没有对应实现；BCL 的 <c>PosixSignal</c> 是
/// <c>kill(2)</c> 的参数类型，语义域不同（它没有 <c>SIGTSTP</c>），而且它是
/// <c>System.Runtime.InteropServices</c> 里的 OS 边界类型——工具层不该把 OS 边界类型
/// 写进自己的公开词汇表。
/// </para>
/// <para>
/// <b>为什么是枚举而不是字符串联合。</b> 上游的 <c>'SIGINT' | 'SIGTERM' | 'SIGKILL' | 'SIGTSTP' | 'SIGHUP'</c>
/// 是封闭字面量联合；本仓用枚举 ＋ <see cref="SubprocessTerminalSignals.ToWire"/> 投影成
/// 逐字线格式串，判据断言的是那根线格式串（与上游 <c>signal === 'SIGKILL'</c> 的观察点同一个）。
/// </para>
/// </remarks>
public enum SubprocessTerminalSignal
{
    /// <summary>中断（<c>SIGINT</c>）。</summary>
    Sigint,

    /// <summary>终止（<c>SIGTERM</c>）。</summary>
    Sigterm,

    /// <summary>强制终止（<c>SIGKILL</c>）。</summary>
    Sigkill,

    /// <summary>暂停（<c>SIGTSTP</c>）。</summary>
    Sigtstp,

    /// <summary>挂断（<c>SIGHUP</c>）。</summary>
    Sighup,
}

/// <summary>把 <see cref="SubprocessTerminalSignal"/> 投影成上游逐字的线格式串。</summary>
public static class SubprocessTerminalSignals
{
    /// <summary>线格式。</summary>
    /// <param name="signal">信号。</param>
    /// <returns>上游那个字面量（<c>"SIGKILL"</c> 之类）。</returns>
    /// <exception cref="ArgumentOutOfRangeException">未知成员。</exception>
    public static string ToWire(SubprocessTerminalSignal signal) => signal switch
    {
        SubprocessTerminalSignal.Sigint => "SIGINT",
        SubprocessTerminalSignal.Sigterm => "SIGTERM",
        SubprocessTerminalSignal.Sigkill => "SIGKILL",
        SubprocessTerminalSignal.Sigtstp => "SIGTSTP",
        SubprocessTerminalSignal.Sighup => "SIGHUP",
        _ => throw new ArgumentOutOfRangeException(nameof(signal), signal, "unknown terminal signal"),
    };
}

/// <summary>
/// 进程身份：PID ＋ 启动身份（上游 <c>ProcessIdentity</c>）。
/// </summary>
/// <remarks>
/// <b>启动身份是 PID 复用的护栏。</b> 只凭 PID 相同不足以证明「还是原来那个进程」——
/// 那个 PID 上可能早就换了一个别的进程。判据要钉的是<b>这一对</b>的相等，不只是 PID。
/// </remarks>
public sealed record ProcessIdentity(int Pid, string Started);

/// <summary>
/// 一行进程表记录（上游 <c>ProcessEntry</c>）。
/// </summary>
/// <param name="Pid">进程号。</param>
/// <param name="ParentPid">父进程号。</param>
public sealed record ProcessEntry(int Pid, int ParentPid);

/// <summary>
/// 一个进程的创建身份 ＋ 当前等待状态（上游 <c>WindowsProcessState</c>）。
/// </summary>
/// <param name="Started">创建时间身份，用来围住 PID 复用。</param>
/// <param name="Active">零超时等待是否报告进程仍在跑。</param>
public sealed record WindowsProcessState(string Started, bool Active);

/// <summary>
/// 一次本地 PTY 会话用到的可注入 Windows 进程操作（上游 <c>WindowsProcessInspectorInternals</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 注入缝是生产签名自带的，不是为测试后开的。</b> 上游把这个接口写在
/// <c>windows-inspector.ts</c> 里、注释明说「all decision logic takes an injectable internals
/// boundary so suites can pin it on any host」，本片照搬。这样一来决策逻辑零平台依赖：
/// 本机是 Windows 也能逐条跑全部 Windows 场景。
/// </para>
/// <para>
/// <b>三件事各自是不同观察面。</b> <see cref="Snapshot"/> 枚举整张进程表；
/// <see cref="ProcessState"/> 是**逐句柄**的问题（Windows 的存活判定不需要进程表）；
/// <see cref="Taskkill"/> 终止一棵树。三者的失败处置也不同——进程表读不到是「没查到」，
/// 身份读不到是「漏检」，终止失败是「可容忍」。
/// </para>
/// </remarks>
public interface IWindowsProcessInternals
{
    /// <summary>枚举当前进程表（PID／父 PID 对）。</summary>
    IReadOnlyList<ProcessEntry> Snapshot();

    /// <summary>
    /// 读一个进程的创建身份与等待状态；读不到时为 <see langword="null"/>。
    /// </summary>
    /// <remarks><b>缺席不是「空身份」。</b> 读不到身份是**检测器漏检**，
    /// 伪装成空串会让「这个进程不在表里」与「这个进程的身份没读到」变成同一件事。</remarks>
    WindowsProcessState? ProcessState(int pid);

    /// <summary>终止一棵进程树；<paramref name="force"/> 映射到 taskkill 的 <c>/F</c>。</summary>
    void Taskkill(int pid, bool force);
}

/// <summary>
/// 一次进程表观察，回答树、会话与存活三类问题（上游 <c>ProcessSnapshot</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>进程表最多读一次。</b> 第一次需要它的问题付一次枚举的代价，之后的问题复用同一次观察——
/// 这就是「一次轮询的代价与它派生出的命令数量无关」的原因。
/// </para>
/// <para>
/// <b>Windows 的存活判定不需要进程表。</b> 等待状态是逐句柄的问题，所以只问存活的快照
/// 一次也不枚举。<b><see cref="Complete"/> 在 Windows 侧恒为「未验证」</b>——
/// 上游的 <c>complete</c> 是可选属性，缺席表示「没验证过」，而不是 <c>false</c>（那会读成
/// 「扫过且漏了行」）。本仓用可空布尔表达同一个三态。
/// </para>
/// </remarks>
public interface IProcessSnapshot
{
    /// <summary>这次扫描有没有漏掉读不到的行；<see langword="null"/> 表示未验证。</summary>
    bool? Complete { get; }

    /// <summary>返回根及其传递子孙，<b>子孙优先</b>。</summary>
    /// <param name="rootPid">树根。</param>
    /// <returns>观察到的根与子孙，子在前、父在后。</returns>
    IReadOnlyList<ProcessIdentity> Tree(int rootPid);

    /// <summary>返回一个 POSIX 会话的观察成员；Windows 没有 POSIX 会话，恒为空。</summary>
    /// <param name="sessionId">POSIX 会话号。</param>
    /// <returns>观察到的会话成员。</returns>
    IReadOnlyList<ProcessIdentity> Session(int sessionId);

    /// <summary>这个<strong>确切身份</strong>是不是一个仍在跑的非静默进程。</summary>
    /// <param name="identity">PID ＋ 启动身份。</param>
    /// <returns>那一个身份（不是仅仅那个 PID）是否在跑。</returns>
    bool Alive(ProcessIdentity identity);
}

/// <summary>进程表检查器（上游 <c>ProcessInspector</c>）。</summary>
public interface IProcessInspector
{
    /// <summary>前台进程组号。</summary>
    /// <param name="shellPid">持久终端 shell 的进程号。</param>
    /// <returns>前台组号；平台给不出时为 <see langword="null"/>。</returns>
    int? ForegroundPgid(int shellPid);

    /// <summary>前台组是否在等终端 shell 的 stdin。</summary>
    /// <param name="pgid">前台进程组号。</param>
    /// <param name="shellPid">持久终端 shell 的进程号。</param>
    /// <returns>组里有没有成员阻塞在读终端输入。</returns>
    bool IsStdinWaiting(int pgid, int shellPid);

    /// <summary>读一次进程表并据此回答树、会话与存活三类问题。</summary>
    /// <returns>共享同一次读取的观察。</returns>
    IProcessSnapshot Snapshot();

    /// <summary>这个<strong>确切身份</strong>此刻是不是仍在跑。</summary>
    /// <param name="identity">PID ＋ 启动身份。</param>
    /// <returns>那一个身份（不是仅仅那个 PID）是否在跑。</returns>
    bool IsAlive(ProcessIdentity identity);

    /// <summary>给一个进程组发信号。</summary>
    /// <param name="pgid">进程组号。</param>
    /// <param name="signal">信号。</param>
    void SignalGroup(int pgid, SubprocessTerminalSignal signal);

    /// <summary>
    /// 给一个确切身份发终止信号，PID 复用被围住。
    /// </summary>
    /// <param name="identity">PID ＋ 启动身份。</param>
    /// <param name="signal">终止信号。</param>
    /// <remarks>
    /// <b>围栏读的是「信号前一刻」的当前状态。</b> 同一轮里早先取的观察不能顶替它：
    /// 观察保住了原 PID 与启动时间的配对，所以一个被回收过的 PID 仍然会匹配上，
    /// 于是接一发本该发给「那个已经退出的进程」的信号。
    /// </remarks>
    void SignalProcess(ProcessIdentity identity, ProcessTerminationSignal signal);
}

/// <summary>只用于终止一个确切进程的信号（上游 <c>'SIGTERM' | 'SIGKILL'</c>）。</summary>
public enum ProcessTerminationSignal
{
    /// <summary>优雅终止（<c>SIGTERM</c>）。</summary>
    Sigterm,

    /// <summary>强制终止（<c>SIGKILL</c>）。</summary>
    Sigkill,
}

/// <summary>把 <see cref="ProcessTerminationSignal"/> 投影成上游逐字的线格式串。</summary>
public static class ProcessTerminationSignals
{
    /// <summary>线格式。</summary>
    /// <param name="signal">信号。</param>
    /// <returns>上游那个字面量（<c>"SIGKILL"</c> 之类）。</returns>
    /// <exception cref="ArgumentOutOfRangeException">未知成员。</exception>
    public static string ToWire(ProcessTerminationSignal signal) => signal switch
    {
        ProcessTerminationSignal.Sigterm => "SIGTERM",
        ProcessTerminationSignal.Sigkill => "SIGKILL",
        _ => throw new ArgumentOutOfRangeException(nameof(signal), signal, "unknown termination signal"),
    };
}

/// <summary>
/// Windows 的进程表检查器（上游 <c>WindowsProcessInspector</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>shell 的 PID 顶替前台进程组。</b> Windows 没有 POSIX 进程组，于是 shell PID 就是一个
/// 稳定的伪组：它让「等提示符」的路径可以比较前台身份，而真正发信号时仍然针对整棵树。
/// </para>
/// <para>
/// <b>⚠️ 本片不落 Toolhelp32 那半边。</b> 上游的默认 internals 走 koffi 绑
/// <c>CreateToolhelp32Snapshot</c>／<c>Process32FirstW</c>／<c>OpenProcess</c>／
/// <c>GetProcessTimes</c>／<c>WaitForSingleObject</c>。本片只落**决策逻辑**，
/// 真实进程表绑定与那两条平台专属判据如实留后（见 <c>WindowsProcessInspectorDefaults</c>）。
/// </para>
/// </remarks>
public sealed class WindowsProcessInspector : IProcessInspector
{
    private readonly IWindowsProcessInternals _internals;

    /// <summary>建检查器。</summary>
    /// <param name="internals">可注入的进程操作；缺省用真实平台的那一套。</param>
    public WindowsProcessInspector(IWindowsProcessInternals? internals = null) =>
        _internals = internals ?? WindowsProcessInspectorDefaults.Create();

    /// <inheritdoc />
    public int? ForegroundPgid(int shellPid) => shellPid;

    /// <inheritdoc />
    public bool IsStdinWaiting(int pgid, int shellPid) => false;

    /// <inheritdoc />
    public bool IsAlive(ProcessIdentity identity)
    {
        var state = _internals.ProcessState(identity.Pid);
        return state is { Active: true } && state.Started == identity.Started;
    }

    /// <inheritdoc />
    public IProcessSnapshot Snapshot()
    {
        // 进程表在第一个需要它的问题上枚举一次。存活判定永远不需要它——等待状态是
        // 逐句柄的问题——所以只问存活的 Windows 拆除轮询一次 Toolhelp32 都不付。
        IReadOnlyList<ProcessEntry>? entries = null;
        return new WindowsProcessSnapshot(this, () => entries ??= _internals.Snapshot());
    }

    /// <inheritdoc />
    public void SignalGroup(int pgid, SubprocessTerminalSignal signal) =>
        _internals.Taskkill(pgid, signal == SubprocessTerminalSignal.Sigkill);

    /// <inheritdoc />
    public void SignalProcess(ProcessIdentity identity, ProcessTerminationSignal signal)
    {
        if (IsAlive(identity))
        {
            _internals.Taskkill(identity.Pid, signal == ProcessTerminationSignal.Sigkill);
        }
    }

    /// <summary>那一次进程表观察（上游那个内联的 <c>snapshot()</c> 返回对象）。</summary>
    private sealed class WindowsProcessSnapshot : IProcessSnapshot
    {
        private readonly WindowsProcessInspector _owner;
        private readonly Func<IReadOnlyList<ProcessEntry>> _entries;

        internal WindowsProcessSnapshot(WindowsProcessInspector owner, Func<IReadOnlyList<ProcessEntry>> entries)
        {
            _owner = owner;
            _entries = entries;
        }

        /// <inheritdoc />
        /// <remarks><b>恒为「未验证」。</b> Windows 的进程表没有 POSIX 那种「读到但读不懂的行」，
        /// 上游这一侧也从不设 <c>complete</c>——缺席表示未验证，不是 <c>false</c>。</remarks>
        public bool? Complete => null;

        /// <inheritdoc />
        public IReadOnlyList<ProcessIdentity> Tree(int rootPid) =>
            WindowsProcessTree.Walk(_entries(), rootPid, pid => _owner._internals.ProcessState(pid)?.Started);

        /// <inheritdoc />
        public IReadOnlyList<ProcessIdentity> Session(int sessionId) => [];

        /// <inheritdoc />
        public bool Alive(ProcessIdentity identity) => _owner.IsAlive(identity);
    }
}

/// <summary>建 Windows 进程表检查器（上游 <c>createWindowsProcessInspector</c>）。</summary>
/// <param name="internals">可注入的进程操作；缺省用真实平台的那一套。</param>
/// <returns>Windows 检查器。</returns>
public static class WindowsProcessInspectors
{
    /// <summary>建一个 Windows 进程表检查器。</summary>
    /// <param name="internals">可注入的进程操作；缺省用真实平台的那一套。</param>
    /// <returns>Windows 检查器。</returns>
    public static WindowsProcessInspector Create(IWindowsProcessInternals? internals = null) =>
        new(internals);
}

/// <summary>
/// 从一张进程表自一个根走出一棵树，<b>子孙优先</b>，只留身份读得到的成员
/// （上游 <c>windowsProcessTree</c>）。
/// </summary>
/// <param name="entries">进程表快照。</param>
/// <param name="rootPid">要下的树根。</param>
/// <param name="started">一个成员的创建时间身份解析器；读不到时给 <see langword="null"/>。</param>
/// <returns>根及其当前的传递子孙，子孙在前。</returns>
/// <remarks>
/// <para>
/// <b>⚠️ 身份读不到的成员<strong>不</strong>进结果。</b> 读不到身份是**检测器漏检**，
/// 与 Linux 上读不懂 <c>/proc</c> 条目同性质——它不是「这个进程不在表里」。
/// 把它伪装成空身份会让「漏检」与「缺席」变成同一件事。
/// </para>
/// <para>
/// <b>顺序是契约的一部分。</b> <b>子孙优先</b>：先落子、再落父。拆除时先杀子进程，
/// 父进程才不会被重新拉起后代。
/// </para>
/// <para>
/// <b>环不死循环。</b> 父指针成环（PID 复用或内核竞态都能造出来）时靠已访问集合收住。
/// </para>
/// </remarks>
public static class WindowsProcessTree
{
    /// <summary>走出一棵树。</summary>
    /// <param name="entries">进程表快照。</param>
    /// <param name="rootPid">要下的树根。</param>
    /// <param name="started">一个成员的创建时间身份解析器；读不到时给 <see langword="null"/>。</param>
    /// <returns>根及其当前的传递子孙，子孙在前。</returns>
    public static IReadOnlyList<ProcessIdentity> Walk(
        IReadOnlyList<ProcessEntry> entries,
        int rootPid,
        Func<int, string?> started)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(started);

        var byPid = new Dictionary<int, ProcessEntry>();
        foreach (var entry in entries)
        {
            byPid[entry.Pid] = entry;
        }

        if (!byPid.TryGetValue(rootPid, out var root))
        {
            return [];
        }

        var byParent = new Dictionary<int, List<ProcessEntry>>();
        foreach (var entry in entries)
        {
            if (!byParent.TryGetValue(entry.ParentPid, out var children))
            {
                children = [];
                byParent[entry.ParentPid] = children;
            }

            children.Add(entry);
        }

        var visited = new HashSet<int>();
        var result = new List<ProcessIdentity>();

        Visit(root);

        return result;

        void Visit(ProcessEntry entry)
        {
            if (!visited.Add(entry.Pid))
            {
                return;
            }

            if (byParent.TryGetValue(entry.Pid, out var children))
            {
                foreach (var child in children)
                {
                    Visit(child);
                }
            }

            var identity = started(entry.Pid);
            if (identity is not null)
            {
                result.Add(new ProcessIdentity(entry.Pid, identity));
            }
        }
    }
}

/// <summary>
/// Win32 句柄 API 的返回值（上游 <c>NativePtr</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 形状差：上游是 branded <c>bigint</c>，本仓用 <see cref="nint"/>。</b>
/// 上游用 branding 是为了让它进不了数值语境；C# 的 <see cref="nint"/> 已经是原生整数，
/// 而且本仓已有 Win32 句柄用 <see cref="nint"/>／<see cref="IntPtr"/> 的先例。
/// <b>全 1 形式与 <c>-1</c> 在 <see cref="nint"/> 里归一为同一个值</b>——
/// 上游那条 <c>0xFFFFFFFFFFFFFFFFn</c> 与 <c>-1n</c> 两种写法在 64 位下本就是同一个数。
/// </remarks>
public static class WindowsNativeHandle
{
    /// <summary>
    /// 真表示 NULL 与 <c>INVALID_HANDLE_VALUE</c> 的返回值。
    /// </summary>
    /// <param name="value">句柄；可能为 <see langword="null"/>（API 没返回句柄）。</param>
    /// <returns>这个值是否表示无效句柄。</returns>
    public static bool IsInvalid(nint? value)
    {
        if (value is null)
        {
            return true;
        }

        return value.Value == 0 || value.Value == -1;
    }
}

/// <summary>
/// Windows 进程检查器的默认（真实平台）那一套操作（上游 <c>defaultWindowsProcessInternals</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落 taskkill 那半边。</b> 上游的默认 internals 三件事：
/// 进程表枚举（Toolhelp32 ＋ koffi）、进程状态（<c>OpenProcess</c> ＋
/// <c>GetProcessTimes</c> ＋ <c>WaitForSingleObject</c>）、taskkill。
/// 本片落<strong>决策逻辑</strong> ＋ <strong>taskkill 的参数拼装</strong>；
/// 前两件事的真实 Win32 绑定如实留后。
/// </para>
/// <para>
/// <b>留后的原因与后果。</b> Toolhelp32 那半边要 P/Invoke 一组结构体（<c>PROCESSENTRY32W</c> 的
/// ABI 布局还要钉 <c>568</c> 字节），而本仓的零 <c>unsafe</c> 铁律下最省事的做法是
/// <see cref="System.Runtime.InteropServices.StructLayoutAttribute"/> ＋ 委托封送——
/// 那是一整片带真实 ABI 风险的活儿，且它的判据**只能在 Windows 上真跑**（上游那两条
/// <c>win32</c> 专属判据正是如此）。本片不声明那两条判据的后果。
/// </para>
/// <para>
/// <b>为什么读不到时<strong>抛</strong>而不是静默返回空。</b> 静默空会被读成「进程表是空的」，
/// 那比抛更坏——拆除路径会以为树已经空了。抛出来让调用方知道「这次没读到」。
/// </para>
/// </remarks>
public static class WindowsProcessInspectorDefaults
{
    /// <summary>taskkill 的可执行名。</summary>
    public const string TaskkillExecutable = "taskkill";

    /// <summary>建默认的那一套进程操作。</summary>
    /// <returns>默认 internals。</returns>
    public static IWindowsProcessInternals Create() => new RealWindowsProcessInternals();

    /// <summary>
    /// 拼出终止一棵树要传给 taskkill 的参数（上游 <c>taskkillTree</c> 的 argv 拼装）。
    /// </summary>
    /// <param name="pid">树根 PID。</param>
    /// <param name="force">是否强制终止。</param>
    /// <returns>逐项的 argv 片段（不含可执行名）。</returns>
    /// <remarks>
    /// <b>参数形状是契约的一部分。</b> <c>/PID</c> 指树根、<c>/T</c> 连子孙一起、
    /// <c>/F</c> 才是强制。少一个 <c>/T</c> 就只杀掉了根，子孙会活下来；
    /// 少一个 <c>/F</c> 就是优雅终止而不是强制。
    /// </remarks>
    public static IReadOnlyList<string> TaskkillArguments(int pid, bool force)
    {
        var arguments = new List<string> { "/PID", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "/T" };
        if (force)
        {
            arguments.Add("/F");
        }

        return arguments;
    }

    /// <summary>
    /// 这个 PID 是不是<strong>不该</strong>起 taskkill。
    /// </summary>
    /// <param name="pid">树根 PID。</param>
    /// <returns>该不该跳过。</returns>
    /// <remarks>
    /// <b>PID 非正就没有树可杀。</b> 上游的 <c>taskkillTree</c> 开头就是
    /// <c>if (pid &lt;= 0) return</c>——没有这层守卫，<c>taskkill /PID 0 /T</c> 会被真的发起，
    /// 那是一条以「整棵树」为名的误伤。本仓把它做成一个**生产真正调用**的纯函数，
    /// 判据钉的是它，不是副本。
    /// </remarks>
    public static bool ShouldSkipTaskkill(int pid) => pid <= 0;

    /// <summary>
    /// 拼出启动 taskkill 辅助进程所需的启动信息。
    /// </summary>
    /// <param name="pid">树根 PID。</param>
    /// <param name="force">是否强制终止。</param>
    /// <returns>启动信息。</returns>
    /// <remarks>
    /// <b>无辅助窗口是契约的一部分。</b> 上游的 <c>windowsHide: true</c> 在 C# 侧的等价物是
    /// <c>ProcessStartInfo.CreateNoWindow = true</c>——本仓 <c>Dsh.Infra</c> 的
    /// <c>SystemProcessRunner</c> 已有这个先例。判据直接钉这个启动信息，
    /// 所以它必须是生产真正用的那一份，不是副本。
    /// </remarks>
    public static System.Diagnostics.ProcessStartInfo TaskkillStartInfo(int pid, bool force)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = TaskkillExecutable,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in TaskkillArguments(pid, force))
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private sealed class RealWindowsProcessInternals : IWindowsProcessInternals
    {
        public IReadOnlyList<ProcessEntry> Snapshot() =>
            throw new PlatformNotSupportedException(
                "the Windows process table enumeration is not ported yet; inject Windows process internals");

        public WindowsProcessState? ProcessState(int pid) =>
            throw new PlatformNotSupportedException(
                "the Windows process state query is not ported yet; inject Windows process internals");

        public void Taskkill(int pid, bool force)
        {
            if (ShouldSkipTaskkill(pid))
            {
                return;
            }

            // 结果故意不看：树已经不在了、退出竞态、以及缺 taskkill 二进制，
            // 在这里都和 POSIX 上的 ESRCH 一样可容忍。
            try
            {
                using var process = System.Diagnostics.Process.Start(TaskkillStartInfo(pid, force));
                process?.WaitForExit();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // taskkill 不在 PATH 上：与 POSIX 上 ESRCH 同等可容忍。
            }
            catch (InvalidOperationException)
            {
                // 起不来：同上。
            }
        }
    }
}
