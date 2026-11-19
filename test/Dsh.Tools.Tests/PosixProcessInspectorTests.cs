namespace Dsh.Tools.Tests;

/// <summary>
/// Linux／macOS 进程表检查器（上游 <c>packages/subprocess/subprocess-local/src/process-inspector.ts</c>；
/// 判据 <c>tests/process-inspector.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片是 §484 的续片。</b> §484 只落 Windows 那半边；共用契约
/// （<see cref="IProcessInspector"/>／<see cref="IProcessSnapshot"/>／<see cref="ProcessIdentity"/>）
/// 当时一并落了，本片复用。
/// </para>
/// <para>
/// <b>⚠️ 注入缝是生产签名自带的。</b> 上游 <see cref="IProcessInspectorInternals"/> 的九个方法在
/// 判据里全部脚本化（<c>fakeInternals()</c>）⇒ 零真 <c>/proc</c>、零真进程、零平台依赖。
/// </para>
/// <para>
/// <b>⚠️ 本片<strong>不</strong>落 Linux 的 <c>isStdinWaiting</c> 内核探针</b>（syscall 号表 ＋
/// fd_set 位读 ＋ epoll fdinfo，占上游 4 条判据：<c>detects supported kernel ABI waits across
/// non-leader threads</c>／<c>uses the waiting thread fd table and recognizes the controlling-terminal
/// alias</c>／<c>fails closed on unsupported, malformed, unreadable, or non-stdin waits</c>／
/// <c>contains unreadable syscall, memory, and fdinfo boundaries</c>）。那 4 条**不声明后果**，
/// 差异记 <c>C372</c>。本片只落它 fail-closed 的形状 ＋ 那条"目录读不到就不声称"的判据。
/// </para>
/// </remarks>
public sealed class PosixProcessInspectorTests
{
    /// <summary>造一行 <c>/proc/&lt;pid&gt;/stat</c>（等价于上游 <c>stat()</c> 帮手）。</summary>
    private static string Stat(
        int pid,
        int pgrp,
        int session,
        int tpgid,
        string started,
        int parentPid = 1,
        string state = "S",
        long ttyDevice = 99)
    {
        var rest = new List<string>
        {
            state,
            parentPid.ToString(System.Globalization.CultureInfo.InvariantCulture),
            pgrp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            session.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ttyDevice.ToString(System.Globalization.CultureInfo.InvariantCulture),
            tpgid.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        while (rest.Count < 19)
        {
            rest.Add("0");
        }

        rest.Add(started);
        // 进程名里带空格：这正是「不能按空白切」的那条契约。
        return $"{pid} (command with space) {string.Join(' ', rest)}";
    }

    /// <summary>假 internals（等价于上游 <c>fakeInternals()</c>）。</summary>
    private sealed class FakeInternals : IProcessInspectorInternals
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<string>> Dirs { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Links { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, FileStatus> Devices { get; } = new(StringComparer.Ordinal);

        /// <summary>`/proc/&lt;pid&gt;/mem` 的内容（键是路径）。</summary>
        public Dictionary<string, byte[]> Memories { get; } = new(StringComparer.Ordinal);

        public List<(int Pid, string Signal)> Kills { get; } = [];

        public string Ps { get; set; } = string.Empty;
        public string Tpgid { get; set; } = "0";

        /// <summary>让 <c>readDir</c> 抛（用来造「/proc 读不到」）。</summary>
        public Exception? ReadDirFailure { get; set; }

        /// <summary>让 <c>exec</c> 抛（用来造「ps 不在了」）。</summary>
        public Exception? ExecFailure { get; set; }

        private readonly Dictionary<int, string> _openFiles = [];
        private int _nextFd = 10;

        public string ReadFile(string path) =>
            Files.TryGetValue(path, out var value) ? value : throw new InvalidOperationException($"missing {path}");

        public IReadOnlyList<string> ReadDir(string path)
        {
            if (ReadDirFailure is not null)
            {
                throw ReadDirFailure;
            }

            return Dirs.TryGetValue(path, out var value) ? value : throw new InvalidOperationException($"missing {path}");
        }

        public string ReadLink(string path) =>
            Links.TryGetValue(path, out var value) ? value : throw new InvalidOperationException($"missing {path}");

        public FileStatus Stat(string path) =>
            Devices.TryGetValue(path, out var value) ? value : throw new InvalidOperationException($"missing {path}");

        public int Open(string path)
        {
            if (!Memories.ContainsKey(path))
            {
                throw new InvalidOperationException($"missing {path}");
            }

            var fd = _nextFd++;
            _openFiles[fd] = path;
            return fd;
        }

        public int Read(int fd, byte[] buffer, int length, long position)
        {
            if (!_openFiles.TryGetValue(fd, out var path) || !Memories.TryGetValue(path, out var source))
            {
                throw new InvalidOperationException("bad fd");
            }

            var count = (int)Math.Min(source.Length - position, length);
            if (count <= 0)
            {
                return 0;
            }

            Array.Copy(source, position, buffer, 0, count);
            return count;
        }

        public void Close(int fd) => _openFiles.Remove(fd);

        public string Exec(string file, IReadOnlyList<string> arguments)
        {
            if (ExecFailure is not null)
            {
                throw ExecFailure;
            }

            return arguments.Contains("tpgid=") ? Tpgid : Ps;
        }

        public void Kill(int pid, string signal) => Kills.Add((pid, signal));
    }

    /// <summary>
    /// 一比一：<c>refuses to publish an empty snapshot when /proc enumeration fails</c>
    /// （上游 <c>it.each(['EACCES','EMFILE'])</c> 两趟）。
    /// </summary>
    /// <param name="code">枚举失败的 errno 码（只是给情形一个名字）。</param>
    /// <remarks>
    /// <b>⚠️ 关键在"拒绝发布空快照"。</b> 枚举失败时返回一个空树会读成「进程表是空的」，
    /// 拆除路径据此以为树已经没了——那是把"我不知道"伪装成"我知道，是空的"。
    /// 所以这里必须抛，而抛完之后**同一实例**还能正常工作（读得到的时候照常）。
    /// </remarks>
    [Theory]
    [InlineData("EACCES")]
    [InlineData("EMFILE")]
    public void RefusesToPublishAnEmptySnapshotWhenProcEnumerationFails(string code)
    {
        var fake = new FakeInternals();
        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        fake.ReadDirFailure = new InvalidOperationException($"Enumeration failed ({code})");
        var error = Assert.Throws<InvalidOperationException>(() => inspector.Snapshot());
        Assert.Equal("Cannot inspect processes: /proc directory is unreadable", error.Message);

        // 恢复之后同一实例照常工作：这不是"坏了就永久坏"。
        fake.ReadDirFailure = null;
        fake.Dirs["/proc"] = ["10"];
        fake.Files["/proc/10/stat"] = Stat(10, 10, 10, 10, "500");

        Assert.True(inspector.Snapshot().Complete);
        Assert.Equal([new ProcessIdentity(10, "500")], inspector.Snapshot().Tree(10));
    }

    /// <summary>
    /// 一比一：<c>makes no stdin-wait claim when process or task directories cannot be enumerated</c>。
    /// </summary>
    /// <remarks>
    /// <b>本片只落这条 fail-closed 形状</b>（内核探针留后，见 <c>C372</c>）。方向的理由：
    /// <see langword="false"/> 只是"没证据"，不会让调用方误以为要等；反过来把它硬说成
    /// <see langword="true"/> 会让等待路径空转。
    /// </remarks>
    [Fact]
    public void MakesNoStdinWaitClaimWhenProcessOrTaskDirectoriesCannotBeEnumerated()
    {
        var fake = new FakeInternals();
        fake.Files["/proc/10/stat"] = Stat(10, 10, 10, 10, "500");
        fake.Links["/proc/10/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/10/fd/0"] = new FileStatus(99, IsCharacterDevice: true);

        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        // /proc 都列不出来 ⇒ 不声称。
        Assert.False(inspector.IsStdinWaiting(10, 10));
        fake.Dirs["/proc"] = ["10"];
        Assert.False(inspector.IsStdinWaiting(10, 10));
    }

    /// <summary>
    /// 一比一：<c>treats zombie-only process groups as quiescent and fails closed when unobservable</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 三态是这条判据的全部内容。</b> <c>false</c> 是"看过、全是僵尸"；
    /// <c>null</c> 是"没看成"或"一条都没匹配上"。把后者并入 <c>false</c> 会让
    /// 「组早就没了」（可放心清理）与「我读不到 /proc」（不能清）变成同一件事。
    /// </remarks>
    [Fact]
    public void TreatsZombieOnlyProcessGroupsAsQuiescentAndFailsClosedWhenUnobservable()
    {
        var fake = new FakeInternals();

        // /proc 读不到 ⇒ 证明不了。
        Assert.Null(ProcessInspectors.LinuxProcessGroupHasLiveMembers(77, fake));

        fake.Dirs["/proc"] = ["self", "10", "11", "12"];
        fake.Files["/proc/10/stat"] = Stat(10, 77, 10, -1, "500", 1, "Z");
        fake.Files["/proc/11/stat"] = Stat(11, 77, 10, -1, "501", 1, "X");
        fake.Files["/proc/12/stat"] = Stat(12, 88, 12, -1, "502");

        // 组里只有僵尸与死掉的行 ⇒ false（看过，确认没有活的）。
        Assert.False(ProcessInspectors.LinuxProcessGroupHasLiveMembers(77, fake));
        // 一条都没匹配上 ⇒ null（不是 false）。
        Assert.Null(ProcessInspectors.LinuxProcessGroupHasLiveMembers(99, fake));

        // 把一个改成活的 ⇒ true。
        fake.Files["/proc/11/stat"] = Stat(11, 77, 10, -1, "501");
        Assert.True(ProcessInspectors.LinuxProcessGroupHasLiveMembers(77, fake));
    }

    /// <summary>
    /// 一比一：<c>parses stat safely, captures only the rooted process tree, and signals identities</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条判据把五件事钉在一起</b>：stat 解析的四类畸形、前台组的三档、
    /// 只摘根子树、会话成员、以及"僵尸在表里但永不可发信号"。它们不是可以拆开的东西——
    /// 上游就是一条 <c>it</c>，因为后四件都要同一份 fake 表。
    /// </remarks>
    [Fact]
    public void ParsesStatSafelyCapturesOnlyTheRootedTreeAndSignalsIdentities()
    {
        // 四类畸形：无括号、空进程名、缺状态、状态两个字符。
        Assert.Null(LinuxProcStat.Parse("bad"));
        Assert.Null(LinuxProcStat.Parse("1 () "));
        Assert.Null(LinuxProcStat.Parse("1 () S"));
        Assert.Null(LinuxProcStat.Parse(Stat(10, 20, 30, 40, "500", 1, "SS")));

        // 正常行：进程名带空格也必须解析对（这是"不能按空白切"的证据）。
        Assert.Equal(
            new ProcStat(10, 1, 20, 30, "S", 99, 40, "500"),
            LinuxProcStat.Parse(Stat(10, 20, 30, 40, "500")));

        var fake = new FakeInternals();
        fake.Dirs["/proc"] = ["x", "10", "11", "12", "13", "14"];
        fake.Files["/proc/10/stat"] = Stat(10, 20, 30, 40, "500");
        fake.Files["/proc/11/stat"] = Stat(11, 21, 30, -1, "501");
        fake.Files["/proc/12/stat"] = Stat(12, 22, 30, -1, "502", 10);
        fake.Files["/proc/13/stat"] = Stat(13, 23, 30, -1, "503", 12);
        // 注意 /proc/14 没有 stat ⇒ 那次扫描不完整（但行不丢）。

        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        Assert.Equal(40, inspector.ForegroundPgid(10));
        Assert.Null(inspector.ForegroundPgid(11));   // tpgid == -1
        Assert.Null(inspector.ForegroundPgid(99));   // 没有这一行

        var observed = inspector.Snapshot();
        // 只摘从 10 出发的子树，子孙优先。
        Assert.Equal(
            [
                new ProcessIdentity(13, "503"),
                new ProcessIdentity(12, "502"),
                new ProcessIdentity(10, "500"),
            ],
            observed.Tree(10));
        Assert.Empty(observed.Tree(99));
        Assert.Equal(
            [
                new ProcessIdentity(10, "500"),
                new ProcessIdentity(11, "501"),
                new ProcessIdentity(12, "502"),
                new ProcessIdentity(13, "503"),
            ],
            observed.Session(30));
        Assert.Empty(observed.Session(99));
        Assert.True(observed.Alive(new ProcessIdentity(10, "500")));
        Assert.False(observed.Alive(new ProcessIdentity(10, "old")));

        inspector.SignalGroup(40, SubprocessTerminalSignal.Sigint);
        inspector.SignalProcess(new ProcessIdentity(10, "500"), ProcessTerminationSignal.Sigterm);
        inspector.SignalProcess(new ProcessIdentity(10, "old"), ProcessTerminationSignal.Sigkill);
        Assert.Equal([(-40, "SIGINT"), (10, "SIGTERM")], fake.Kills);

        // 变成僵尸之后：批量视图与信号围栏都报"不活了"，且不再发信号。
        fake.Files["/proc/10/stat"] = Stat(10, 20, 30, 40, "500", 1, "Z");
        Assert.False(inspector.Snapshot().Alive(new ProcessIdentity(10, "500")));
        Assert.False(inspector.IsAlive(new ProcessIdentity(10, "500")));
        inspector.SignalProcess(new ProcessIdentity(10, "500"), ProcessTerminationSignal.Sigkill);
        Assert.Equal([(-40, "SIGINT"), (10, "SIGTERM")], fake.Kills);
    }

    /// <summary>
    /// 一比一：<c>reads tpgid and process trees, contains cycles, and identity-fences signals</c>（macOS）。
    /// </summary>
    [Fact]
    public void ReadsTpgidAndProcessTreesContainsCyclesAndIdentityFencesSignals()
    {
        var fake = new FakeInternals();
        fake.Tpgid = "55\n";
        fake.Ps = " 10 1 Mon Jul 21 10:00:00 2026\n"
            + " 11 10 Mon Jul 21 10:00:01 2026\n"
            + " 12 11 Mon Jul 21 10:00:02 2026\n"
            + " 13 99 Mon Jul 21 10:00:03 2026\n"
            + "malformed\n";

        var inspector = ProcessInspectors.Create("darwin", "arm64", fake);

        Assert.Equal(55, inspector.ForegroundPgid(10));
        Assert.False(inspector.IsStdinWaiting(55, 10));

        var observed = inspector.Snapshot();
        Assert.Equal(
            [
                new ProcessIdentity(12, "Mon Jul 21 10:00:02 2026"),
                new ProcessIdentity(11, "Mon Jul 21 10:00:01 2026"),
                new ProcessIdentity(10, "Mon Jul 21 10:00:00 2026"),
            ],
            observed.Tree(10));
        Assert.Empty(observed.Tree(99));
        // ps 这个格式没有会话列 ⇒ 恒空。
        Assert.Empty(observed.Session(10));
        Assert.True(observed.Alive(new ProcessIdentity(11, "Mon Jul 21 10:00:01 2026")));

        inspector.SignalGroup(55, SubprocessTerminalSignal.Sigtstp);
        inspector.SignalProcess(new ProcessIdentity(11, "Mon Jul 21 10:00:01 2026"), ProcessTerminationSignal.Sigkill);
        inspector.SignalProcess(new ProcessIdentity(12, "missing"), ProcessTerminationSignal.Sigterm);
        Assert.Equal([(-55, "SIGTSTP"), (11, "SIGKILL")], fake.Kills);

        // 父指针成环：靠已访问集合收住，不死循环。
        fake.Ps = " 10 11 Mon Jul 21 10:00:00 2026\n 11 10 Mon Jul 21 10:00:01 2026\n";
        Assert.Equal(
            [
                new ProcessIdentity(11, "Mon Jul 21 10:00:01 2026"),
                new ProcessIdentity(10, "Mon Jul 21 10:00:00 2026"),
            ],
            inspector.Snapshot().Tree(10));
    }

    /// <summary>
    /// 一比一：<c>re-reads the process table before signalling instead of trusting an earlier observation</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条判据守的是"早先的观察不能顶替信号前一刻的检查"。</b> 同一个成员在观察之后退出了，
    /// 一个被回收的 PID 会继承那份观察里的身份，于是接一发本该发给原来那个进程的信号。
    /// </remarks>
    [Fact]
    public void ReReadsTheProcessTableBeforeSignallingInsteadOfTrustingAnEarlierObservation()
    {
        var fake = new FakeInternals();
        fake.Ps = " 11 10 Mon Jul 21 10:00:01 2026\n";
        var inspector = ProcessInspectors.Create("darwin", "arm64", fake);

        inspector.Snapshot();

        // 那个成员在观察之后退出了。
        fake.Ps = string.Empty;

        inspector.SignalProcess(new ProcessIdentity(11, "Mon Jul 21 10:00:01 2026"), ProcessTerminationSignal.Sigkill);

        Assert.Empty(fake.Kills);
    }

    /// <summary>
    /// 一比一：<c>returns undefined for missing or invalid foreground groups and dispatches platform inspectors</c>。
    /// </summary>
    [Fact]
    public void ReturnsNullForMissingOrInvalidForegroundGroupsAndDispatchesPlatformInspectors()
    {
        var fake = new FakeInternals();

        // tpgid 是负数 ⇒ 没有前台组。
        fake.Tpgid = "-1";
        Assert.Null(ProcessInspectors.Create("darwin", "arm64", fake).ForegroundPgid(1));

        // ps 不在了 ⇒ 也给 null（不抛）。
        fake.ExecFailure = new InvalidOperationException("gone");
        Assert.Null(ProcessInspectors.Create("darwin", "arm64", fake).ForegroundPgid(1));

        // 平台分派。
        Assert.IsType<WindowsProcessInspector>(ProcessInspectors.Create("win32", "x64", fake));

        var unsupported = Assert.Throws<ArgumentOutOfRangeException>(
            () => ProcessInspectors.Create("freebsd", "x64", fake));
        Assert.Contains("unsupported on platform freebsd", unsupported.Message, StringComparison.Ordinal);
    }

    // ── §487：Linux stdin 等待内核探针（补 C372）──────────────────────────

    /// <summary>造一行 <c>syscall</c>（等价于上游 <c>syscall()</c> 帮手）。</summary>
    private static string Syscall(int number, params long[] arguments)
    {
        var six = arguments.Take(6).ToList();
        while (six.Count < 6)
        {
            six.Add(0);
        }

        return $"{number} {string.Join(' ', six.Select(value => $"0x{value:x}"))}";
    }

    /// <summary>
    /// 一比一：<c>detects supported kernel ABI waits across non-leader threads</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这条判据把四类等待系统调用各钉一次</b>：read（<c>x64</c> 的 0／<c>arm64</c> 的 63）、
    /// pselect（fd_set 位读）、poll（pollfd 数组）、epoll_wait（fdinfo 的 <c>tfd: 0</c>）。
    /// </para>
    /// <para>
    /// <b>⚠️ 输入是精心构造的：每个"命中"用例都必须<strong>只有一条通路</strong>能给出
    /// <see langword="true"/>。</b> 首版判据在这里栽过——`pselect` 用 `nfds=0` 的输入，
    /// 变异"不查 nfds"仍然返回 false（因为 `address==0` 那道门先挡住了）⇒ 判据绿得毫无意义。
    /// 现在每个用例的**非目标参数都取非零、非命中值**，于是只有目标那条分支能翻盘。
    /// </para>
    /// </remarks>
    [Fact]
    public void DetectsSupportedKernelAbiWaitsAcrossNonLeaderThreads()
    {
        var fake = new FakeInternals();
        fake.Dirs["/proc"] = ["100", "101"];
        fake.Files["/proc/100/stat"] = Stat(100, 77, 100, 77, "1");
        fake.Files["/proc/101/stat"] = Stat(101, 77, 100, 77, "2");
        fake.Dirs["/proc/100/task"] = ["100"];
        fake.Dirs["/proc/101/task"] = ["101", "102"];
        fake.Links["/proc/100/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/100/fd/0"] = new FileStatus(99, IsCharacterDevice: true);
        fake.Links["/proc/101/task/102/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/101/task/102/fd/0"] = new FileStatus(99, IsCharacterDevice: true);

        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        // 领头线程在跑 / 内核拒答 ⇒ 跳过；非领头线程在 read fd 0 ⇒ 才算。
        fake.Files["/proc/100/task/100/syscall"] = "running";
        fake.Files["/proc/101/task/101/syscall"] = "-1 0x0";
        fake.Files["/proc/101/task/102/syscall"] = Syscall(0, 0);
        Assert.True(inspector.IsStdinWaiting(77, 100));

        // arm64 的 read（63）在 x64 实例上也要认——用户态模拟。
        fake.Files["/proc/101/task/102/syscall"] = Syscall(63, 0);
        Assert.True(inspector.IsStdinWaiting(77, 100));

        // pselect（270）：a0 >= 1 且 fd_set 首字节最低位是 1。
        // ⚠️ a1 取非零地址：否则 `address == 0` 那道门会替 nfds 判定兜底，让"不查 nfds"的变异绿掉。
        // ⚠️ 数组要**比 8 字节长且末字节不是 1**：首版用 0x11 长、把 1 放在 0x10（正好是末字节），
        //    "判末字节"的变异于是也命中 ⇒ 判据绿得毫无意义。
        fake.Files["/proc/101/task/102/syscall"] = Syscall(270, 1, 0x10);
        var fdSet = new byte[0x20];
        fdSet[0x10] = 1;
        fake.Memories["/proc/101/mem"] = fdSet;
        Assert.True(inspector.IsStdinWaiting(77, 100));

        // poll（7）：a1 >= 1（nfds）且 pollfd[0].fd == 0 带 POLLIN。
        // ⚠️ a0 取非零地址、nfds 取 1：两个都在，才只有"两条都查"才命中。
        var poll = new byte[8];
        BitConverter.GetBytes(0).CopyTo(poll, 0);
        BitConverter.GetBytes((short)1).CopyTo(poll, 4);
        fake.Files["/proc/101/task/102/syscall"] = Syscall(7, 0x20, 1);
        var pollMemory = new byte[0x20 + 8];
        poll.CopyTo(pollMemory, 0x20);
        fake.Memories["/proc/101/mem"] = pollMemory;
        Assert.True(inspector.IsStdinWaiting(77, 100));

        // epoll_wait（232）：a2 >= 1（maxevents）且 fdinfo 里有 `tfd: 0`。
        fake.Files["/proc/101/task/102/syscall"] = Syscall(232, 5, 0, 1);
        fake.Files["/proc/101/task/102/fdinfo/5"] = "pos: 0\ntfd: 0 events: 19\n";
        Assert.True(inspector.IsStdinWaiting(77, 100));

        // `tfd: 10` 不能命中（词界）：去掉 `\b` 会误报。
        fake.Files["/proc/101/task/102/fdinfo/5"] = "pos: 0\ntfd: 10 events: 19\n";
        Assert.False(inspector.IsStdinWaiting(77, 100));
    }

    /// <summary>
    /// 一比一：<c>uses the waiting thread fd table and recognizes the controlling-terminal alias</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 两件事：</b>① 比的是**那个线程自己的** fd 0，不是进程的（<c>/proc/100/fd/0</c> 指向
    /// pts/1 不算数，<c>/proc/100/task/100/fd/0</c> 指向 pipe 才是判据）；② <c>/dev/tty</c> 是
    /// "当前控制终端"的别名，看到它就直接采信该进程自己的 <c>tty_nr</c>，不按设备号比。
    /// </remarks>
    [Fact]
    public void UsesTheWaitingThreadFdTableAndRecognizesTheControllingTerminalAlias()
    {
        var fake = new FakeInternals();
        fake.Dirs["/proc"] = ["100"];
        fake.Files["/proc/99/stat"] = Stat(99, 99, 99, 77, "0");
        fake.Files["/proc/100/stat"] = Stat(100, 77, 100, 77, "1");
        fake.Dirs["/proc/100/task"] = ["100"];
        fake.Files["/proc/100/task/100/syscall"] = Syscall(0, 0);
        fake.Links["/proc/99/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/99/fd/0"] = new FileStatus(99, IsCharacterDevice: true);
        fake.Links["/proc/100/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/100/fd/0"] = new FileStatus(99, IsCharacterDevice: true);

        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        // 线程的 fd 0 是管道 ⇒ 不是在等终端（进程的 fd 0 是 pts/1 也不算数）。
        fake.Links["/proc/100/task/100/fd/0"] = "pipe:[123]";
        fake.Devices["/proc/100/task/100/fd/0"] = new FileStatus(0, IsCharacterDevice: false);
        Assert.False(inspector.IsStdinWaiting(77, 99));

        // 读不到线程的 fd 0 ⇒ 同样不声称。
        fake.Links.Remove("/proc/100/task/100/fd/0");
        Assert.False(inspector.IsStdinWaiting(77, 99));

        // `/dev/tty` 别名 ⇒ 采信该进程自己的 tty_nr（99）。
        fake.Links["/proc/100/task/100/fd/0"] = "/dev/tty";
        Assert.True(inspector.IsStdinWaiting(77, 99));

        // 另一个 PTY（rdev 100 ≠ 99）⇒ 不是同一个终端。
        fake.Links["/proc/100/task/100/fd/0"] = "/dev/pts/2";
        fake.Devices["/proc/100/task/100/fd/0"] = new FileStatus(100, IsCharacterDevice: true);
        Assert.False(inspector.IsStdinWaiting(77, 99));
    }

    /// <summary>
    /// 一比一：<c>fails closed on unsupported, malformed, unreadable, or non-stdin waits</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 每个用例都要让"该拒"与"错放"后果不同。</b> 首版有几条栽在这里：
    /// </para>
    /// <list type="bullet">
    /// <item><c>mips</c> 那条用了 <c>read a0=2</c>——即使把表退回 x64，"read 但 a0≠0"也是 false，
    /// 于是"不支持架构也去查表"这个变异绿掉。现在改成 <c>read a0=0</c>：只有"真的没有表"才 false。</item>
    /// <item><c>pselect nfds=0</c> 那条用了 <c>a1=0</c>——"不查 nfds"也因 <c>address==0</c> 而 false。
    /// 现在改成 <c>nfds=0 且 a1 非零</c>。"不查 nfds"会去读内存，若那块内存首字节是 1 就会误报。</item>
    /// <item><c>poll</c>／<c>epoll</c> 同理：count 参数清零但地址／fd 非零。</item>
    /// </list>
    /// </remarks>
    [Fact]
    public void FailsClosedOnUnsupportedMalformedUnreadableOrNonStdinWaits()
    {
        var fake = new FakeInternals();
        fake.Dirs["/proc"] = ["100"];
        fake.Files["/proc/100/stat"] = Stat(100, 77, 100, 77, "1");
        fake.Dirs["/proc/100/task"] = ["100"];
        fake.Links["/proc/100/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/100/fd/0"] = new FileStatus(99, IsCharacterDevice: true);
        fake.Links["/proc/100/task/100/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/100/task/100/fd/0"] = new FileStatus(99, IsCharacterDevice: true);

        // ⚠️ 这块 mem 的**首字节是 1**、且 pollfd 处放的是 fd 0 + POLLIN。
        //    于是"漏查 count／nfds"的变异会真的命中 ⇒ 判据有牙齿。
        var memory = new byte[0x40];
        memory[0x10] = 1;
        BitConverter.GetBytes(0).CopyTo(memory, 0x20);
        BitConverter.GetBytes((short)1).CopyTo(memory, 0x24);
        fake.Memories["/proc/100/mem"] = memory;
        fake.Files["/proc/100/task/100/fdinfo/5"] = "pos: 0\ntfd: 0 events: 19\n";

        // 不支持的架构 ⇒ 没有表 ⇒ 不声称。⚠️ 用 `read a0=0`：这不是"a0≠0 自然否"，而是"没有表"。
        fake.Files["/proc/100/task/100/syscall"] = Syscall(0, 0);
        Assert.False(ProcessInspectors.Create("linux", "mips", fake).IsStdinWaiting(77, 100));

        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        // x64 的 read 但读的是 fd 2 ⇒ 不等 stdin。
        fake.Files["/proc/100/task/100/syscall"] = Syscall(0, 2);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // pselect 但 nfds = 0，而地址非零（"不查 nfds"会去读那块首字节为 1 的内存 ⇒ 误报）。
        fake.Files["/proc/100/task/100/syscall"] = Syscall(270, 0, 0x10);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // poll 但 nfds = 0，地址非零且那块正好是 fd 0 + POLLIN。
        fake.Files["/proc/100/task/100/syscall"] = Syscall(7, 0x20, 0);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // poll 但地址是 0。
        fake.Files["/proc/100/task/100/syscall"] = Syscall(7, 0, 1);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // poll 地址非零、nfds = 1，但 mem 里那一项不是 fd 0（用另一块内存）。
        var noStdinPoll = new byte[0x40];
        BitConverter.GetBytes(2).CopyTo(noStdinPoll, 0x20);
        BitConverter.GetBytes((short)1).CopyTo(noStdinPoll, 0x24);
        fake.Memories["/proc/100/mem"] = noStdinPoll;
        fake.Files["/proc/100/task/100/syscall"] = Syscall(7, 0x20, 1);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // epoll_wait 但 maxevents = 0，而 fdinfo 里**确实**有 `tfd: 0`（"不查 maxevents"会误报）。
        fake.Memories["/proc/100/mem"] = memory;
        fake.Files["/proc/100/task/100/syscall"] = Syscall(232, 5, 0, 0);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // 未知号。
        fake.Files["/proc/100/task/100/syscall"] = Syscall(999);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // 非数字的 syscall 行。
        fake.Files["/proc/100/task/100/syscall"] = "not-a-number 0x0";
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // task 目录读不到。
        fake.Dirs.Remove("/proc/100/task");
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // 组内多一个进程：它的 pgrp 不匹配，但**它的线程在 read fd 0**。
        // ⚠️ 这一条是"不按 pgrp 过滤"变异的唯一观察点——它的终端设备也指向同一个 pts。
        fake.Dirs["/proc"] = ["100", "200"];
        fake.Files["/proc/200/stat"] = Stat(200, 88, 200, 88, "2");
        fake.Dirs["/proc/200/task"] = ["200"];
        fake.Files["/proc/200/task/200/syscall"] = Syscall(0, 0);
        fake.Links["/proc/200/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/200/fd/0"] = new FileStatus(99, IsCharacterDevice: true);
        fake.Links["/proc/200/task/200/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/200/task/200/fd/0"] = new FileStatus(99, IsCharacterDevice: true);
        Assert.False(inspector.IsStdinWaiting(77, 100));
    }

    /// <summary>
    /// 一比一：<c>contains unreadable syscall, memory, and fdinfo boundaries</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 四道边界各钉一次</b>：stat 读不到、<c>tty_nr</c> 是 0（没有终端）、进程 fd 0 认不出、
    /// <c>mem</c> 打不开（fd_set 读不了）、<c>fdinfo</c> 读不到。
    /// </remarks>
    [Fact]
    public void ContainsUnreadableSyscallMemoryAndFdinfoBoundaries()
    {
        var fake = new FakeInternals();
        fake.Dirs["/proc"] = ["100"];
        fake.Files["/proc/100/stat"] = Stat(100, 77, 100, 77, "1");
        fake.Dirs["/proc/100/task"] = ["100"];
        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        // shell 的 stat 读不到。
        fake.Files.Remove("/proc/100/stat");
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // tty_nr 是 0 ⇒ 没有终端可等。
        fake.Files["/proc/100/stat"] = Stat(100, 77, 100, 77, "1", 1, "S", 0);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // 有 tty_nr 但 fd 0 认不出。
        fake.Files["/proc/100/stat"] = Stat(100, 77, 100, 77, "1");
        Assert.False(inspector.IsStdinWaiting(77, 100));
        fake.Links["/proc/100/fd/0"] = "/dev/pts/1";
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // fd 0 都认得出，但 mem 打不开（pselect 的 fd_set 读不了）。
        fake.Devices["/proc/100/fd/0"] = new FileStatus(99, IsCharacterDevice: true);
        fake.Links["/proc/100/task/100/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/100/task/100/fd/0"] = new FileStatus(99, IsCharacterDevice: true);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        fake.Files["/proc/100/task/100/syscall"] = Syscall(270, 1, 0x10);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // epoll 但 fdinfo 读不到。
        fake.Files["/proc/100/task/100/syscall"] = Syscall(232, 5, 0, 1);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // poll 但 pollfd 里那一项不是 fd 0。
        var noStdinPoll = new byte[0x28];
        BitConverter.GetBytes(2).CopyTo(noStdinPoll, 0x20);
        BitConverter.GetBytes((short)1).CopyTo(noStdinPoll, 0x24);
        fake.Memories["/proc/100/mem"] = noStdinPoll;
        fake.Files["/proc/100/task/100/syscall"] = Syscall(7, 0x20, 1);
        Assert.False(inspector.IsStdinWaiting(77, 100));

        // poll 但那一项是 fd 0、**events 不含 POLLIN**（只有 POLLOUT = 0x4）。
        // ⚠️ 这一条是"不查 events 位"变异的唯一观察点：只看 fd == 0 就会误报。
        var writeOnlyPoll = new byte[0x28];
        BitConverter.GetBytes(0).CopyTo(writeOnlyPoll, 0x20);
        BitConverter.GetBytes((short)4).CopyTo(writeOnlyPoll, 0x24);
        fake.Memories["/proc/100/mem"] = writeOnlyPoll;
        fake.Files["/proc/100/task/100/syscall"] = Syscall(7, 0x20, 1);
        Assert.False(inspector.IsStdinWaiting(77, 100));
    }

    /// <summary>
    /// 补判据：<c>tty_nr</c> 按 <b>32 位无符号</b> 重解释后才与 <c>st_rdev</c> 可比。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条守的是 <c>&gt;&gt;&gt; 0</c> 那一半。</b> <c>/proc/&lt;pid&gt;/stat</c> 把
    /// <c>tty_nr</c> 写成**有符号** 32 位，而 <c>stat(2)</c> 的 <c>st_rdev</c> 是非负的同一批位。
    /// 一个高位为 1 的设备号（比如内核编码里带主次设备号的那种）在两处渲染成不同的十进制数——
    /// 不在比较前拉回无符号，就永远比不中，探针会把"确实在等终端"报成"不等"。
    /// </remarks>
    [Fact]
    public void ReinterpretsTheSignedTtyNrAsUnsignedBeforeComparing()
    {
        var fake = new FakeInternals();
        fake.Dirs["/proc"] = ["100"];
        // tty_nr = -99（有符号渲染）；同一批位的无符号值是 4294967197。
        fake.Files["/proc/100/stat"] = Stat(100, 77, 100, 77, "1", 1, "S", -99);
        fake.Dirs["/proc/100/task"] = ["100"];
        fake.Files["/proc/100/task/100/syscall"] = Syscall(0, 0);
        fake.Links["/proc/100/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/100/fd/0"] = new FileStatus(4294967197, IsCharacterDevice: true);
        fake.Links["/proc/100/task/100/fd/0"] = "/dev/pts/1";
        fake.Devices["/proc/100/task/100/fd/0"] = new FileStatus(4294967197, IsCharacterDevice: true);

        var inspector = ProcessInspectors.Create("linux", "x64", fake);

        // 不拉回无符号：terminalDevice = -99，rdev 转成 4294967197 ⇒ 比不中 ⇒ 误报"不等"。
        Assert.True(inspector.IsStdinWaiting(77, 100));
    }
}
