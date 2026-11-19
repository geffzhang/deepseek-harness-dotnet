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

    // ── Linux stdin 等待探针（§487，补 C372）────────────────────────────

    /// <summary>一套内核 ABI 的 syscall 号（上游 <c>SyscallTable</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 为什么是"一套"而不是一组常量。</b> `/proc/&lt;pid&gt;/task/&lt;tid&gt;/syscall` 写的是
    /// **内核 ABI 的号**，而用户态模拟（qemu-user、Rosetta 之类）可以让一个 <c>arm64</c> 进程在
    /// <c>x64</c> 内核上跑，于是 <c>process.arch</c> 与真实 ABI 不一致。上游为此遍历**所有受支持的**
    /// 表，本仓照抄——判据里 <c>syscall(63, 0)</c>（arm64 的 read）在 <c>x64</c> 实例上也要认出来。
    /// </remarks>
    /// <param name="Read">read 的号。</param>
    /// <param name="Select">select 的号；这套 ABI 没有 select 时为 <see langword="null"/>。</param>
    /// <param name="Pselect">pselect 的号。</param>
    /// <param name="Poll">poll 的号；没有时为 <see langword="null"/>。</param>
    /// <param name="Ppoll">ppoll 的号。</param>
    /// <param name="EpollWait">epoll_wait 的号；没有时为 <see langword="null"/>。</param>
    /// <param name="EpollPwait">epoll_pwait 的号。</param>
    public sealed record SyscallTable(
        int Read,
        int? Select,
        int Pselect,
        int? Poll,
        int Ppoll,
        int? EpollWait,
        int EpollPwait);

    /// <summary>x64 的 syscall 号表。</summary>
    public static readonly SyscallTable X64Syscalls =
        new(Read: 0, Select: 23, Pselect: 270, Poll: 7, Ppoll: 271, EpollWait: 232, EpollPwait: 281);

    /// <summary>arm64 的 syscall 号表（这套 ABI 没有 select／poll／epoll_wait）。</summary>
    public static readonly SyscallTable Arm64Syscalls =
        new(Read: 63, Select: null, Pselect: 72, Poll: null, Ppoll: 73, EpollWait: null, EpollPwait: 22);

    /// <summary>今天受支持的全部 syscall 表。</summary>
    public static readonly IReadOnlyList<SyscallTable> SupportedSyscallTables = [X64Syscalls, Arm64Syscalls];

    /// <summary>
    /// 给定架构名，排出要挨个试的 syscall 表：**主表在前、其余受支持表在后**。
    /// </summary>
    /// <param name="architecture">CPU 架构名（<c>x64</c>／<c>arm64</c>）。</param>
    /// <returns>要试的表；这个架构不支持时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 主表在前、其余在后，顺序有后果。</b> 同一个号在不同 ABI 上含义可能不同
    /// （<c>0</c> 在 x64 是 read、在 arm64 是 io_setup），所以先按"声明的架构"解释、
    /// 对不上再按其余表解释，是对"这个进程大概是什么 ABI"这一先验的尊重。
    /// </remarks>
    public static IReadOnlyList<SyscallTable>? SyscallTablesFor(string architecture)
    {
        ArgumentNullException.ThrowIfNull(architecture);

        SyscallTable? primary = architecture switch
        {
            "x64" => X64Syscalls,
            "arm64" => Arm64Syscalls,
            _ => null,
        };

        if (primary is null)
        {
            return null;
        }

        var tables = new List<SyscallTable>(SupportedSyscallTables.Count) { primary };
        foreach (var table in SupportedSyscallTables)
        {
            if (!ReferenceEquals(table, primary))
            {
                tables.Add(table);
            }
        }

        return tables;
    }

    /// <summary>一个线程当前在哪个 syscall 上（上游 <c>SyscallInfo</c>）。</summary>
    /// <param name="Number">syscall 号。</param>
    /// <param name="Arguments">前六个参数。</param>
    public sealed record SyscallInfo(int Number, IReadOnlyList<long> Arguments);

    /// <summary>
    /// 读一个线程的 <c>/proc/&lt;pid&gt;/task/&lt;tid&gt;/syscall</c>（上游 <c>readSyscall</c>）。
    /// </summary>
    /// <param name="internals">可注入的进程表操作。</param>
    /// <param name="pid">进程号。</param>
    /// <param name="tid">线程号。</param>
    /// <returns>读到的 syscall；线程在跑或读不到时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>两种"读不到"要认得出来。</b> <c>running</c> 表示线程正在用户态跑（没有 syscall）；
    /// <c>-1 </c> 前缀表示内核拒绝透露（比如调用方权限不够）。两者都不是"它在等 fd 0"。
    /// </para>
    /// <para>
    /// <b>⚠️ 参数是十六进制。</b> <c>fields.slice(1, 7)</c> 按 16 进制解析成六个参数；
    /// 按十进制解析会把 <c>0x10</c> 读成 <c>16</c> 之外的别的东西（其实是读成 0，因为 <c>0x10</c>
    /// 不是合法十进制）——于是 fd_set 的地址变成 0，探针永远说"不等"。
    /// </para>
    /// </remarks>
    public static SyscallInfo? ReadSyscall(IProcessInspectorInternals internals, int pid, int tid)
    {
        ArgumentNullException.ThrowIfNull(internals);

        string text;
        try
        {
            text = internals.ReadFile($"{ProcRoot}/{pid}/task/{tid}/syscall").Trim();
        }
        catch (Exception)
        {
            return null;
        }

        if (text.Length == 0
            || string.Equals(text, "running", StringComparison.Ordinal)
            || text.StartsWith("-1 ", StringComparison.Ordinal))
        {
            return null;
        }

        var fields = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (!int.TryParse(fields[0], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var arguments = new List<long>(6);
        for (var index = 1; index < 7 && index < fields.Length; index++)
        {
            // ⚠️ `NumberStyles.HexNumber` **不认 `0x` 前缀**，而 `/proc/.../syscall` 写成 `0x10`。
            //    直接传会解析失败（连 `0x0` 都失败），于是每个参数都变成"读不到"⇒ 探针永远 false。
            var field = fields[index];
            if (field.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                field = field[2..];
            }

            if (!long.TryParse(field, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }

            arguments.Add(value);
        }

        return new SyscallInfo(number, arguments);
    }

    /// <summary>
    /// 从 <c>/proc/&lt;pid&gt;/mem</c> 读一段（上游 <c>readMemory</c>）。
    /// </summary>
    /// <param name="internals">可注入的进程表操作。</param>
    /// <param name="pid">进程号。</param>
    /// <param name="address">用户态地址。</param>
    /// <param name="length">要读的字节数。</param>
    /// <returns>读到的字节；打不开／读不了时为 <see langword="null"/>。</returns>
    /// <remarks><b>描述符一定要关。</b> <c>mem</c> 是真实文件描述符，泄漏会一直攒到进程退出。</remarks>
    internal static byte[]? ReadMemory(IProcessInspectorInternals internals, int pid, long address, int length)
    {
        var fd = -1;
        var opened = false;
        try
        {
            fd = internals.Open($"{ProcRoot}/{pid}/mem");
            opened = true;
            var buffer = new byte[length];
            var count = internals.Read(fd, buffer, length, address);
            return count >= buffer.Length ? buffer : buffer[..Math.Max(count, 0)];
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (opened)
            {
                internals.Close(fd);
            }
        }
    }

    /// <summary>
    /// 一个 <c>fd_set</c> 里是否含 fd 0（上游 <c>fdSetHasStdin</c>）。
    /// </summary>
    /// <remarks>
    /// <b>只读 8 字节、只看首字节的最低位。</b> <c>fd_set</c> 是位图，fd 0 落在第一个字节的
    /// bit 0。上游写的是 <c>memory[0] % 2 === 1</c>——判奇偶就够了，不必关心其余 63 位。
    /// 地址为 0 直接否（那是"没有这个缓冲区"，不是"缓冲区里没有 fd 0"）。
    /// </remarks>
    internal static bool FdSetHasStdin(IProcessInspectorInternals internals, int pid, long address)
    {
        if (address == 0)
        {
            return false;
        }

        var memory = ReadMemory(internals, pid, address, 8);
        return memory is { Length: > 0 } && (memory[0] & 1) == 1;
    }

    /// <summary>
    /// 一个 <c>pollfd</c> 数组里是否含"等 fd 0 的读事件"（上游 <c>pollHasStdin</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 有上限：最多扫 1024 个条目。</b> 上游写 <c>Math.min(count, 1024) * 8</c>。
    /// <c>count</c> 是调用方传进来的 nfds，来自目标进程的寄存器——**不可信**。
    /// 不设上限的话一个撒谎的 nfds 会让这里去读好几个 GB 的 <c>/proc/&lt;pid&gt;/mem</c>。
    /// </para>
    /// <para>
    /// <b>每个条目 8 字节：<c>fd</c> 在偏移 0（int32），<c>events</c> 在偏移 4（int16）。</b>
    /// 命中条件是 <c>fd == 0</c> <b>且</b> <c>events &amp; POLLIN</c>（<c>0x001</c>）。
    /// 只看 fd 不看事件会把"等 fd 0 写"也当成本地读等待。
    /// </para>
    /// </remarks>
    internal static bool PollHasStdin(IProcessInspectorInternals internals, int pid, long address, long count)
    {
        if (address == 0 || count <= 0)
        {
            return false;
        }

        var memory = ReadMemory(internals, pid, address, (int)Math.Min(count, 1024) * 8);
        if (memory is null)
        {
            return false;
        }

        for (var offset = 0; offset + 8 <= memory.Length; offset += 8)
        {
            var fd = BitConverter.ToInt32(memory, offset);
            var events = BitConverter.ToInt16(memory, offset + 4);
            if (fd == 0 && (events & 0x001) != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 一个 epoll 实例是否在等 fd 0（上游 <c>epollHasStdin</c>）。
    /// </summary>
    /// <remarks>
    /// <b>认的是 <c>fdinfo</c> 里那一行 <c>tfd: 0</c>。</b> 内核把每个被监听的 target fd 写在
    /// <c>tfd:</c> 后面；<c>\b</c> 那条词界保证 <c>tfd: 10</c> 不会命中。
    /// </remarks>
    internal static bool EpollHasStdin(IProcessInspectorInternals internals, int pid, int tid, long epfd)
    {
        string text;
        try
        {
            text = internals.ReadFile($"{ProcRoot}/{pid}/task/{tid}/fdinfo/{epfd}");
        }
        catch (Exception)
        {
            return false;
        }

        foreach (var line in text.Split('\n'))
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(
                    line.Trim(),
                    @"^tfd:\s+0\b",
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 一个 syscall 是不是在等 stdin（上游 <c>syscallWaitsOnStdin</c>）。
    /// </summary>
    /// <param name="internals">可注入的进程表操作。</param>
    /// <param name="pid">进程号。</param>
    /// <param name="tid">线程号。</param>
    /// <param name="syscall">读到的那次 syscall。</param>
    /// <param name="tables">要挨个试的 syscall 表。</param>
    /// <returns>是否在等 fd 0。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ <c>read</c> 与其余三类判的不是同一件事。</b> <c>read</c> 只看**第一个参数是不是 0**
    /// （在哪个 fd 上读）；select／pselect／poll／ppoll／epoll 要先看**条目数 ≥ 1**（那个集合非空），
    /// 再去内存里找 fd 0。把两者混成一条会让"在 fd 5 上 read"被误判成等 stdin。
    /// </para>
    /// <para>
    /// <b>⚠️ 参数可能不足六个。</b> 上游用 <c>const [a0 = 0, a1 = 0, a2 = 0] = syscall.args</c>
    /// 兜底；本仓同义——缺的当 0，于是"参数不全"自然落到"不等"。
    /// </para>
    /// </remarks>
    internal static bool SyscallWaitsOnStdin(
        IProcessInspectorInternals internals,
        int pid,
        int tid,
        SyscallInfo syscall,
        IReadOnlyList<SyscallTable> tables)
    {
        var a0 = syscall.Arguments.Count > 0 ? syscall.Arguments[0] : 0;
        var a1 = syscall.Arguments.Count > 1 ? syscall.Arguments[1] : 0;
        var a2 = syscall.Arguments.Count > 2 ? syscall.Arguments[2] : 0;

        foreach (var table in tables)
        {
            if (syscall.Number == table.Read)
            {
                return a0 == 0;
            }

            if (syscall.Number == table.Select || syscall.Number == table.Pselect)
            {
                return a0 >= 1 && FdSetHasStdin(internals, pid, a1);
            }

            if (syscall.Number == table.Poll || syscall.Number == table.Ppoll)
            {
                return a1 >= 1 && PollHasStdin(internals, pid, a0, a1);
            }

            if (syscall.Number == table.EpollWait || syscall.Number == table.EpollPwait)
            {
                return a2 >= 1 && EpollHasStdin(internals, pid, tid, a0);
            }
        }

        return false;
    }

    /// <summary>
    /// 认出一个成员进程的 stdin 指向哪个终端设备（上游 <c>readLinuxTerminalDevice</c>）。
    /// </summary>
    /// <param name="internals">可注入的进程表操作。</param>
    /// <param name="pid">进程号。</param>
    /// <param name="ttyDevice">该进程 stat 里的 <c>tty_nr</c>。</param>
    /// <param name="tid">线程号；给了就看那个线程的 fd 0。</param>
    /// <returns>终端设备号；认不出时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ <c>/dev/tty</c> 不能按设备号比。</b> 它是"当前控制终端"的别名，<c>stat</c> 给的是
    /// 别名设备而不是被选中的那个 PTY。所以看到链接目标是 <c>/dev/tty</c> 时，直接采信那个进程自己的
    /// <c>tty_nr</c>——那是唯一可比的终端身份。
    /// </para>
    /// <para>
    /// <b>⚠️ <c>tty_nr</c> 是有符号 32 位、<c>st_rdev</c> 是非负。</b> 同一批位两处渲染不同，
    /// 所以要 <c>&gt;&gt;&gt; 0</c>（本仓用 <c>(uint)</c>）把它拉回无符号再比；
    /// 直接比会让有 TTY 的进程一律认不出（高位为 1 时差 2³²）。
    /// </para>
    /// </remarks>
    internal static long? ReadLinuxTerminalDevice(
        IProcessInspectorInternals internals,
        int pid,
        long ttyDevice,
        int? tid = null)
    {
        var terminalDevice = LinuxDeviceNumber(ttyDevice);
        if (terminalDevice == 0)
        {
            return null;
        }

        var path = tid is { } thread
            ? $"{ProcRoot}/{pid}/task/{thread}/fd/0"
            : $"{ProcRoot}/{pid}/fd/0";

        try
        {
            if (string.Equals(internals.ReadLink(path), "/dev/tty", StringComparison.Ordinal))
            {
                return terminalDevice;
            }

            var status = internals.Stat(path);
            return status.IsCharacterDevice && LinuxDeviceNumber(status.Rdev) == terminalDevice
                ? terminalDevice
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary><c>/proc/&lt;pid&gt;/stat</c> 的 <c>tty_nr</c> 按 32 位无符号重解释。</summary>
    internal static long LinuxDeviceNumber(long value) => (uint)value;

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
/// <remarks>
/// <b>⚠️ <paramref name="architecture"/> 存成显式字段而不是主构造参数捕获。</b>
/// 它同时要进 <see cref="Architecture"/> 属性、又要被 <see cref="IsStdinWaiting"/>
/// 读，主构造参数两用会触发 <c>CS9124</c>。
/// </remarks>
public sealed class LinuxProcessInspector : IProcessInspector
{
    private readonly string _architecture;
    private readonly IProcessInspectorInternals _internals;

    /// <summary>建检查器。</summary>
    /// <param name="architecture">CPU 架构名（决定先试哪套 syscall 表）。</param>
    /// <param name="internals">可注入的进程表操作。</param>
    public LinuxProcessInspector(string architecture, IProcessInspectorInternals internals)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(internals);

        _architecture = architecture;
        _internals = internals;
        Architecture = architecture;
    }

    /// <summary>本实例的 CPU 架构名。</summary>
    public string Architecture { get; }

    /// <inheritdoc />
    /// <remarks>
    /// <b>⚠️ <c>tpgid &gt; 0</c> 才算有前台组。</b> 没有终端时内核写 <c>-1</c>，
    /// 直接返回它会让调用方去给 <c>-1</c> 组发信号（那是 1 号进程那一组）。
    /// </remarks>
    public int? ForegroundPgid(int shellPid)
    {
        var tpgid = ProcessInspectors.ReadLinuxStat(_internals, shellPid)?.Tpgid;
        return tpgid is { } value && value > 0 ? value : null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// <b>⚠️ 判据链是「终端身份 → 组内每个线程的 syscall → 参数指向的 fd 集合」。</b>
    /// 少任何一环都会把"这个组的 stdin 指在别处"误判成"它在等 stdin"：
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// <b>先认终端的设备号</b>（<see cref="ProcessInspectors.ReadLinuxTerminalDevice"/>）。认不出就
    /// <see langword="false"/>——没有终端就没有"终端输入"这回事。注意这里用**每个成员自己的**
    /// <c>tty_nr</c> 与**它自己的** fd 0 比对，不是拿 shell 的终端号去比成员的。
    /// </description></item>
    /// <item><description>
    /// <b>遍历 <c>/proc</c> 里 <c>pgrp</c> 匹配的每个进程的每个线程</b>。看线程而不是进程，是因为
    /// 阻塞在 read 上的可能不是领头线程。
    /// </description></item>
    /// <item><description>
    /// <b>那个线程的 fd 0 必须指向**同一个**终端设备</b>，才让它的 syscall 参与判断。这一条挡住
    /// "同一个组里另一个成员的 stdin 是管道"这种情形。
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>⚠️ 任何一环读不到都退成 <see langword="false"/>。</b> 这是 fail-closed 的方向：
    /// <c>false</c> 只是"没证据"，不会让调用方误以为要等；反过来硬说 <c>true</c> 会让等待路径空转。
    /// </para>
    /// </remarks>
    public bool IsStdinWaiting(int pgid, int shellPid)
    {
        // 声明的架构不支持 ⇒ 连表都没有 ⇒ 不声称。
        var tables = ProcessInspectors.SyscallTablesFor(_architecture);
        if (tables is null)
        {
            return false;
        }

        // 用 shell 自己的终端身份做基准：没有终端就没什么可等的。
        var shell = ProcessInspectors.ReadLinuxStat(_internals, shellPid);
        if (shell is null)
        {
            return false;
        }

        var terminalDevice = ProcessInspectors.ReadLinuxTerminalDevice(
            _internals, shellPid, shell.TtyDevice);
        if (terminalDevice is null)
        {
            return false;
        }

        foreach (var pid in NumericEntries(_internals, ProcessInspectors.ProcRoot) ?? [])
        {
            var process = ProcessInspectors.ReadLinuxStat(_internals, pid);
            if (process?.Pgrp != pgid)
            {
                continue;
            }

            foreach (var tid in NumericEntries(_internals, $"{ProcessInspectors.ProcRoot}/{pid}/task") ?? [])
            {
                var syscall = ProcessInspectors.ReadSyscall(_internals, pid, tid);
                if (syscall is null
                    || !ProcessInspectors.SyscallWaitsOnStdin(_internals, pid, tid, syscall, tables)
                    || ProcessInspectors.ReadLinuxTerminalDevice(
                        _internals, pid, process.TtyDevice, tid) != terminalDevice)
                {
                    continue;
                }

                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public bool IsAlive(ProcessIdentity identity)
    {
        var stat = ProcessInspectors.ReadLinuxStat(_internals, identity.Pid);
        return stat is not null
            && stat.Started == identity.Started
            && !ProcessInspectors.IsQuiescent(stat.State);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException"><c>/proc</c> 目录读不到。</exception>
    public IProcessSnapshot Snapshot()
    {
        var pids = NumericEntries(_internals, ProcessInspectors.ProcRoot)
            ?? throw new InvalidOperationException("Cannot inspect processes: /proc directory is unreadable");

        var complete = true;
        var rows = new List<ProcessInspectors.ProcessRow>(pids.Count);
        foreach (var pid in pids)
        {
            var stat = ProcessInspectors.ReadLinuxStat(_internals, pid);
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
        _internals.Kill(-pgid, SubprocessTerminalSignals.ToWire(signal));

    /// <inheritdoc />
    public void SignalProcess(ProcessIdentity identity, ProcessTerminationSignal signal)
    {
        if (IsAlive(identity))
        {
            _internals.Kill(identity.Pid, ProcessTerminationSignals.ToWire(signal));
        }
    }

    private static List<int>? NumericEntries(IProcessInspectorInternals _internals, string path)
    {
        try
        {
            var result = new List<int>();
            foreach (var entry in _internals.ReadDir(path))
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
