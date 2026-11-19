namespace Dsh.Tools;

/// <summary>
/// 平台进程表检查的共用契约：Linux 的 <c>/proc</c> 与 macOS 的 <c>ps</c> 两个实现，
/// 加上平台分派（上游 <c>subprocess-local/src/process-inspector.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片是 §484 的续片。</b> §484 只落了 Windows 那半边（<c>windows-inspector.ts</c>），
/// 共用契约（<see cref="IProcessInspector"/>／<see cref="IProcessSnapshot"/>／
/// <see cref="ProcessIdentity"/>／<see cref="SubprocessTerminalSignal"/>／
/// <see cref="ProcessTerminationSignal"/>）当时就一并落了，本片直接复用、不重复定义。
/// </para>
/// <para>
/// <b>⚠️ 注入缝是生产签名自带的。</b> 上游把 <see cref="IProcessInspectorInternals"/> 写在
/// <c>process-inspector.ts</c> 里并明说「Testable boundary around filesystem, process-table, and
/// signal syscalls」；判据 <c>tests/process-inspector.spec.ts</c> 的 <c>fakeInternals()</c> 把九个方法
/// 全部脚本化。于是整套逻辑零真 <c>/proc</c>、零真进程、零平台依赖——本机是 Windows 也能逐条跑
/// 全部 Linux 与 macOS 场景。
/// </para>
/// <para>
/// <b>⚠️ 本片<strong>不</strong>落 Linux 的 <c>isStdinWaiting</c> 内核探针。</b>
/// 那一半要读 <c>/proc/&lt;pid&gt;/task/&lt;tid&gt;/syscall</c> 的六参数、按架构查 syscall 号表
/// （x64／arm64 各一套，read／select／pselect／poll／ppoll／epoll_wait／epoll_pwait）、
/// 还要从 <c>/proc/&lt;pid&gt;/mem</c> 里按位判 fd_set、从 <c>fdinfo</c> 里认 epoll 的 <c>tfd: 0</c>。
/// 它是一整片独立的 ABI 语义，如实留后（记 <c>C372</c>）。本片落的是它<strong>fail-closed 的形状</strong>：
/// 观测不到时恒 <see langword="false"/>（"不声称 stdin 在等"），这本身是一条上游判据
/// （<c>makes no stdin-wait claim when process or task directories cannot be enumerated</c>）。
/// </para>
/// </remarks>
public interface IProcessInspectorInternals
{
    /// <summary>读一个文件全文（<c>/proc/&lt;pid&gt;/stat</c> 之类）；读不到时抛。</summary>
    /// <param name="path">路径。</param>
    /// <returns>文件全文。</returns>
    string ReadFile(string path);

    /// <summary>列一个目录的条目名（<c>/proc</c> 之类）；读不到时抛。</summary>
    /// <param name="path">路径。</param>
    /// <returns>条目名。</returns>
    IReadOnlyList<string> ReadDir(string path);

    /// <summary>读一个符号链接的目标（<c>/proc/&lt;pid&gt;/fd/0</c>）；读不到时抛。</summary>
    /// <param name="path">路径。</param>
    /// <returns>链接目标。</returns>
    string ReadLink(string path);

    /// <summary>取一个路径的状态（只需要设备号与"是不是字符设备"）；读不到时抛。</summary>
    /// <param name="path">路径。</param>
    /// <returns>状态。</returns>
    FileStatus Stat(string path);

    /// <summary>打开一个文件用于读（<c>/proc/&lt;pid&gt;/mem</c>）；打不开时抛。</summary>
    /// <param name="path">路径。</param>
    /// <returns>文件描述符。</returns>
    int Open(string path);

    /// <summary>从描述符读一段到缓冲区指定位置。</summary>
    /// <param name="fd">描述符。</param>
    /// <param name="buffer">目标缓冲区。</param>
    /// <param name="length">要读的字节数。</param>
    /// <param name="position">偏移。</param>
    /// <returns>实际读到的字节数。</returns>
    int Read(int fd, byte[] buffer, int length, long position);

    /// <summary>关描述符。</summary>
    /// <param name="fd">描述符。</param>
    void Close(int fd);

    /// <summary>跑一个外部命令并收集 stdout（macOS 的 <c>/bin/ps</c>）；失败时抛。</summary>
    /// <param name="file">可执行文件。</param>
    /// <param name="arguments">参数。</param>
    /// <returns>stdout 全文。</returns>
    string Exec(string file, IReadOnlyList<string> arguments);

    /// <summary>发一个信号；进程不在时抛。</summary>
    /// <param name="pid">进程号（负数表示进程组）。</param>
    /// <param name="signal">信号。</param>
    void Kill(int pid, string signal);
}

/// <summary>一个路径的状态里本片用得上的两项（上游 <c>FileStatus</c>）。</summary>
/// <param name="Rdev">设备号（<c>st_rdev</c>）。</param>
/// <param name="IsCharacterDevice">是不是字符设备。</param>
public sealed record FileStatus(long Rdev, bool IsCharacterDevice);

/// <summary>从 Linux <c>/proc/&lt;pid&gt;/stat</c> 里取出来的字段（上游 <c>ProcStat</c>）。</summary>
/// <param name="Pid">进程号。</param>
/// <param name="ParentPid">父进程号。</param>
/// <param name="Pgrp">进程组号。</param>
/// <param name="Session">会话号。</param>
/// <param name="State">单字母状态。</param>
/// <param name="TtyDevice">终端设备号（<c>tty_nr</c>）。</param>
/// <param name="Tpgid">终端前台进程组号。</param>
/// <param name="Started">启动身份（<c>starttime</c>）。</param>
public sealed record ProcStat(
    int Pid,
    int ParentPid,
    int Pgrp,
    int Session,
    string State,
    long TtyDevice,
    int Tpgid,
    string Started);

/// <summary>
/// 解析 Linux <c>/proc/&lt;pid&gt;/stat</c>（上游 <c>parseProcStat</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 必须按括号定位，不能按空白切。</b> 第二个字段 <c>comm</c> 是**带空格的进程名**且可以含
/// 括号，所以正解是「第一个 <c>(</c> 到**最后一个** <c>)</c>」之间跳过，之后从 <c>) </c> 之后开始按
/// 空白切。按空白切会让一个名叫 <c>command with space</c> 的进程把后面所有字段错位一格——
/// 于是 <c>pgrp</c> 变成 <c>ppid</c>，信号会发给错的组。
/// </para>
/// <para>
/// <b>⚠️ 状态必须是单字符。</b> 判据里 <c>stat(10, 20, 30, 40, '500', 1, 'SS')</c> 要返回
/// <see langword="undefined"/>——<c>state.length !== 1</c> 是硬条件。放宽它会让一个畸形行
/// 装成合法进程，而状态正是"僵尸算不算活着"的唯一依据。
/// </para>
/// </remarks>
public static class LinuxProcStat
{
    /// <summary>解析一行 stat。</summary>
    /// <param name="text">完整的 stat 行。</param>
    /// <returns>解析出的字段；输入畸形时为 <see langword="null"/>。</returns>
    public static ProcStat? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var open = text.IndexOf('(', StringComparison.Ordinal);
        var close = text.LastIndexOf(')', StringComparison.Ordinal);
        if (open <= 0 || close <= open)
        {
            return null;
        }

        if (!int.TryParse(text[..open].Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var pid))
        {
            return null;
        }

        // `close + 2` 跳过 ")" 与它后面那一个空白，与上游 `text.slice(close + 2)` 逐字等价。
        var rest = text[Math.Min(close + 2, text.Length)..].Trim();
        var fields = rest.Length == 0
            ? []
            : rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        var state = fields.Length > 0 ? fields[0] : string.Empty;
        if (state.Length != 1)
        {
            return null;
        }

        if (!TryInt(fields, 1, out var parentPid)
            || !TryInt(fields, 2, out var pgrp)
            || !TryInt(fields, 3, out var session)
            || !TryLong(fields, 4, out var ttyDevice)
            || !TryInt(fields, 5, out var tpgid)
            || fields.Length <= 19)
        {
            return null;
        }

        var started = fields[19];
        return new ProcStat(pid, parentPid, pgrp, session, state, ttyDevice, tpgid, started);

        static bool TryInt(string[] fields, int index, out int value)
        {
            value = 0;
            return fields.Length > index && int.TryParse(
                fields[index], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        static bool TryLong(string[] fields, int index, out long value)
        {
            value = 0;
            return fields.Length > index && long.TryParse(
                fields[index], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }
    }
}

/// <summary>
/// 平台进程表检查器的工厂与几个共用件（上游 <c>createProcessInspector</c> 一族）。
/// </summary>
/// <remarks>
/// <b>⚠️ <c>isStdinWaiting</c> 的 Linux 内核探针不在本片。</b> 见 <see cref="IProcessInspectorInternals"/>
/// 的说明与差异 <c>C372</c>：那两个实现在这里只落 fail-closed 的 <see langword="false"/>。
/// </remarks>
public static class ProcessInspectors
{
    /// <summary>Linux 上的 <c>/proc</c> 根。</summary>
    public const string ProcRoot = "/proc";

    /// <summary>macOS 上列进程表的命令。</summary>
    public const string PsExecutable = "/bin/ps";

    /// <summary>
    /// 一个进程组里还有没有正在跑的成员（上游 <c>linuxProcessGroupHasLiveMembers</c>）。
    /// </summary>
    /// <param name="processGroupId">要看的进程组号。</param>
    /// <param name="internals">可注入的进程表操作。</param>
    /// <returns>
    /// <see langword="true"/> 有活跃成员；<see langword="false"/> 组里只有僵尸／死掉的行；
    /// <see langword="null"/> 进程表读不到、或这个组一条都没匹配上（两种情况都"证明不了"）。
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三态而不是两态。</b> <c>false</c> 是"看过、确认全是僵尸"；<c>null</c> 是"没看成"
    /// 或"一条都没匹配上"。把后者并入 <c>false</c> 会让「组早就没了」与「我读不到 /proc」
    /// 变成同一件事，而前者可以放心清理、后者不能。
    /// </para>
    /// <para>
    /// <b>非数字目录名直接跳过。</b> <c>/proc</c> 下有 <c>self</c>／<c>sys</c> 这些，它们不是进程。
    /// </para>
    /// </remarks>
    public static bool? LinuxProcessGroupHasLiveMembers(
        int processGroupId,
        IProcessInspectorInternals internals)
    {
        ArgumentNullException.ThrowIfNull(internals);

        IReadOnlyList<string> entries;
        try
        {
            entries = internals.ReadDir(ProcRoot);
        }
        catch (Exception)
        {
            return null;
        }

        var matched = false;
        foreach (var entry in entries)
        {
            if (!IsAllDigits(entry)
                || !int.TryParse(entry, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            var stat = ReadLinuxStat(internals, pid);
            if (stat is null || stat.Pgrp != processGroupId)
            {
                continue;
            }

            matched = true;
            if (!IsQuiescent(stat.State))
            {
                return true;
            }
        }

        return matched ? false : null;
    }

    /// <summary>僵尸与死掉的状态码：在表里，但永远不是"还在跑"。</summary>
    /// <param name="state">单字母状态。</param>
    /// <returns>是不是静默（僵尸／死掉）。</returns>
    public static bool IsQuiescent(string? state) =>
        state is { Length: 1 } && state[0] is 'Z' or 'X' or 'x';

    /// <summary>按平台建检查器（上游 <c>createProcessInspector</c>）。</summary>
    /// <param name="platform">目标平台名（<c>linux</c>／<c>darwin</c>／<c>win32</c>）。</param>
    /// <param name="architecture">CPU 架构名（Linux 的 syscall 表要用；本片只落形状）。</param>
    /// <param name="internals">可注入的进程表操作；Windows 分支不用它。</param>
    /// <returns>该平台的检查器。</returns>
    /// <exception cref="ArgumentOutOfRangeException">平台不支持。</exception>
    /// <remarks>
    /// <b>⚠️ 不支持就抛，不静默退化成空检查器。</b> 返回一个"永远说没进程"的检查器会让拆除路径
    /// 以为树已经空了 —— 那比当场失败更坏，因为它把"我不知道"伪装成"我知道，是空的"。
    /// </remarks>
    public static IProcessInspector Create(
        string platform,
        string architecture,
        IProcessInspectorInternals internals)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(internals);

        return platform switch
        {
            "linux" => new LinuxProcessInspector(architecture, internals),
            "darwin" => new MacProcessInspector(internals),
            "win32" => new WindowsProcessInspector(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(platform),
                platform,
                $"subprocess-local: terminal inspection is unsupported on platform {platform}"),
        };
    }

    // ── 内部共用件 ───────────────────────────────────────────────────────

    internal static ProcStat? ReadLinuxStat(IProcessInspectorInternals internals, int pid)
    {
        try
        {
            return LinuxProcStat.Parse(internals.ReadFile($"{ProcRoot}/{pid}/stat"));
        }
        catch (Exception)
        {
            // 读不到 /proc/<pid>/stat 是常见的竞态（进程刚退出）：那是"漏检"，不是错误。
            return null;
        }
    }

    internal static bool IsAllDigits(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>一棵进程表的行（上游 <c>ProcessRow</c>）。</summary>
    internal sealed record ProcessRow(
        int Pid,
        int ParentPid,
        string Started,
        int? Session,
        string? State);

    /// <summary>
    /// 从一张行表里走出一棵树，<b>子孙优先</b>（上游 <c>processTree</c>）。
    /// </summary>
    /// <remarks>
    /// <b>与 §484 的 <see cref="WindowsProcessTree"/> 同一套顺序契约</b>（先落子、再落父，
    /// 已访问集合收住父指针成环），差别只在这里的每一行**已经带好**身份、不再逐行回查。
    /// </remarks>
    internal static IReadOnlyList<ProcessIdentity> WalkTree(
        IReadOnlyList<ProcessRow> rows,
        int rootPid)
    {
        var byPid = new Dictionary<int, ProcessRow>();
        foreach (var row in rows)
        {
            byPid[row.Pid] = row;
        }

        if (!byPid.TryGetValue(rootPid, out var root))
        {
            return [];
        }

        var byParent = new Dictionary<int, List<ProcessRow>>();
        foreach (var row in rows)
        {
            if (!byParent.TryGetValue(row.ParentPid, out var children))
            {
                children = [];
                byParent[row.ParentPid] = children;
            }

            children.Add(row);
        }

        var visited = new HashSet<int>();
        var result = new List<ProcessIdentity>();
        Visit(root);
        return result;

        void Visit(ProcessRow row)
        {
            if (!visited.Add(row.Pid))
            {
                return;
            }

            if (byParent.TryGetValue(row.Pid, out var children))
            {
                foreach (var child in children)
                {
                    Visit(child);
                }
            }

            result.Add(new ProcessIdentity(row.Pid, row.Started));
        }
    }

    /// <summary>一次 POSIX 进程表观察（上游 <c>PosixProcessSnapshot</c>）。</summary>
    internal sealed class PosixSnapshot : IProcessSnapshot
    {
        private readonly IReadOnlyList<ProcessRow> _rows;
        private readonly Dictionary<int, ProcessRow> _byPid;

        internal PosixSnapshot(IReadOnlyList<ProcessRow> rows, bool complete)
        {
            _rows = rows;
            Complete = complete;
            _byPid = new Dictionary<int, ProcessRow>();
            foreach (var row in rows)
            {
                _byPid[row.Pid] = row;
            }
        }

        /// <inheritdoc />
        public bool? Complete { get; }

        /// <inheritdoc />
        public IReadOnlyList<ProcessIdentity> Tree(int rootPid) => WalkTree(_rows, rootPid);

        /// <inheritdoc />
        public IReadOnlyList<ProcessIdentity> Session(int sessionId)
        {
            var members = new List<ProcessIdentity>();
            foreach (var row in _rows)
            {
                if (row.Session == sessionId)
                {
                    members.Add(new ProcessIdentity(row.Pid, row.Started));
                }
            }

            return members;
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>⚠️ 只比"启动身份"，并且僵尸不算活着。</b> 表里有一行不等于还在跑——
        /// 僵尸正是"留着行、已经死了"的那一档。
        /// </remarks>
        public bool Alive(ProcessIdentity identity) =>
            _byPid.TryGetValue(identity.Pid, out var row)
            && row.Started == identity.Started
            && !IsQuiescent(row.State);
    }
}

/// <summary>
/// Linux 进程表检查器（上游 <c>LinuxProcessInspector</c>）。
/// </summary>
/// <param name="architecture">CPU 架构名（上游的 syscall 表要用；本片未落那半边）。</param>
/// <param name="internals">可注入的进程表操作。</param>
public sealed class LinuxProcessInspector(
    string architecture,
    IProcessInspectorInternals internals) : IProcessInspector
{
    /// <summary>本实例的 CPU 架构名。</summary>
    public string Architecture { get; } = architecture;

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ <c>tpgid &gt; 0</c> 才算有前台组。</b> 没有终端时内核写 <c>-1</c>，
    /// 直接返回它会让调用方去给 <c>-1</c> 组发信号（那是 1 号进程那一组）。
    /// </remarks>
    public int? ForegroundPgid(int shellPid)
    {
        var tpgid = ProcessInspectors.ReadLinuxStat(internals, shellPid)?.Tpgid;
        return tpgid is { } value && value > 0 ? value : null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ 本片只落 fail-closed 的形状。</b> 真正的内核探针（syscall 号表 ＋ fd_set ＋ epoll）
    /// 留后（<c>C372</c>）；这里恒 <see langword="false"/>，即"不声称 stdin 在等"。
    /// 这个方向是安全的：<c>false</c> 只是"没证据"，不会让调用方误以为要等。
    /// </remarks>
    public bool IsStdinWaiting(int pgid, int shellPid) => false;

    /// <inheritdoc />
    public bool IsAlive(ProcessIdentity identity)
    {
        var stat = ProcessInspectors.ReadLinuxStat(internals, identity.Pid);
        return stat is not null
            && stat.Started == identity.Started
            && !ProcessInspectors.IsQuiescent(stat.State);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException"><c>/proc</c> 目录读不到。</exception>
    public IProcessSnapshot Snapshot()
    {
        var pids = NumericEntries(internals, ProcessInspectors.ProcRoot)
            ?? throw new InvalidOperationException("Cannot inspect processes: /proc directory is unreadable");

        var complete = true;
        var rows = new List<ProcessInspectors.ProcessRow>(pids.Count);
        foreach (var pid in pids)
        {
            var stat = ProcessInspectors.ReadLinuxStat(internals, pid);
            if (stat is null)
            {
                // 读不懂／读不到的行 ⇒ 这次扫描不完整，但**不丢它**：
                // "complete = false" 是给调用方的信号，静默当没有才是更坏的那一种。
                complete = false;
                continue;
            }

            rows.Add(new ProcessInspectors.ProcessRow(
                pid, stat.ParentPid, stat.Started, stat.Session, stat.State));
        }

        return new ProcessInspectors.PosixSnapshot(rows, complete);
    }

    /// <inheritdoc />
    public void SignalGroup(int pgid, SubprocessTerminalSignal signal) =>
        internals.Kill(-pgid, SubprocessTerminalSignals.ToWire(signal));

    /// <inheritdoc />
    public void SignalProcess(ProcessIdentity identity, ProcessTerminationSignal signal)
    {
        if (IsAlive(identity))
        {
            internals.Kill(identity.Pid, ProcessTerminationSignals.ToWire(signal));
        }
    }

    private static List<int>? NumericEntries(IProcessInspectorInternals internals, string path)
    {
        try
        {
            var result = new List<int>();
            foreach (var entry in internals.ReadDir(path))
            {
                if (ProcessInspectors.IsAllDigits(entry)
                    && int.TryParse(entry, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var value))
                {
                    result.Add(value);
                }
            }

            return result;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// macOS 进程表检查器（上游 <c>MacProcessInspector</c>）。
/// </summary>
/// <param name="internals">可注入的进程表操作。</param>
/// <remarks>
/// <b>⚠️ <c>/bin/ps</c> 的这个格式既没有会话号也没有状态列。</b> 于是 macOS 的行只能回答
/// 「在表里」与「父是谁」，**永远回答不了会话成员资格**——所以 <see cref="IProcessSnapshot.Session"/>
/// 恒空、僵尸也判不出来（没有状态列）。这是平台表的限制，不是实现偷懒。
/// </remarks>
public sealed class MacProcessInspector(IProcessInspectorInternals internals) : IProcessInspector
{
    /// <inheritdoc />
    /// <remarks>读 <c>ps -o tpgid= -p &lt;pid&gt;</c>；非正数或读不到都给 <see langword="null"/>。</remarks>
    public int? ForegroundPgid(int shellPid)
    {
        try
        {
            var text = internals.Exec(
                ProcessInspectors.PsExecutable,
                ["-o", "tpgid=", "-p", shellPid.ToString(System.Globalization.CultureInfo.InvariantCulture)]).Trim();
            return int.TryParse(text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
                ? value
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>与上游一致的常量 <see langword="false"/>：<c>ps</c> 给不出 stdin 等待的证据。</remarks>
    public bool IsStdinWaiting(int pgid, int shellPid) => false;

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ 每次都要重新读表。</b> 同一轮里早先取的那次观察不能顶替——它保住了原 PID 与
    /// 启动时间的配对，于是被回收过的 PID 仍然会匹配上，接一发本该发给"那个已经退出的进程"的信号。
    /// </remarks>
    public bool IsAlive(ProcessIdentity identity)
    {
        foreach (var row in ReadTable().Rows)
        {
            if (row.Pid == identity.Pid && row.Started == identity.Started)
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public IProcessSnapshot Snapshot()
    {
        var table = ReadTable();
        return new ProcessInspectors.PosixSnapshot(table.Rows, table.Complete);
    }

    /// <inheritdoc />
    public void SignalGroup(int pgid, SubprocessTerminalSignal signal) =>
        internals.Kill(-pgid, SubprocessTerminalSignals.ToWire(signal));

    /// <inheritdoc />
    public void SignalProcess(ProcessIdentity identity, ProcessTerminationSignal signal)
    {
        // ⚠️ 这里的 IsAlive **重新读表**，不复用调用方可能持有的观察。
        if (IsAlive(identity))
        {
            internals.Kill(identity.Pid, ProcessTerminationSignals.ToWire(signal));
        }
    }

    private (IReadOnlyList<ProcessInspectors.ProcessRow> Rows, bool Complete) ReadTable()
    {
        var complete = true;
        var rows = new List<ProcessInspectors.ProcessRow>();
        var text = internals.Exec(ProcessInspectors.PsExecutable, ["-axo", "pid=,ppid=,lstart="]);

        foreach (var line in text.Split('\n'))
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                line,
                @"^\s*(\d+)\s+(\d+)\s+(.+?)\s*$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);

            if (!match.Success)
            {
                if (line.Trim().Length > 0)
                {
                    // 非空却读不懂的行 ⇒ 这次扫描不完整。
                    complete = false;
                }

                continue;
            }

            var pid = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var parentPid = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            // ps 的这个格式既没有会话号也没有状态列 ⇒ 两项都是"平台表没提供"。
            rows.Add(new ProcessInspectors.ProcessRow(pid, parentPid, match.Groups[3].Value, null, null));
        }

        return (rows, complete);
    }
}
