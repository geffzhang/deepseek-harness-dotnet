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
        public List<(int Pid, string Signal)> Kills { get; } = [];

        public string Ps { get; set; } = string.Empty;
        public string Tpgid { get; set; } = "0";

        /// <summary>让 <c>readDir</c> 抛（用来造「/proc 读不到」）。</summary>
        public Exception? ReadDirFailure { get; set; }

        /// <summary>让 <c>exec</c> 抛（用来造「ps 不在了」）。</summary>
        public Exception? ExecFailure { get; set; }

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

        public int Open(string path) => throw new InvalidOperationException($"missing {path}");

        public int Read(int fd, byte[] buffer, int length, long position) =>
            throw new InvalidOperationException("bad fd");

        public void Close(int fd) { }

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
}
