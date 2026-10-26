namespace Dsh.AtomicWrite.Tests;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// <see cref="AtomicFile.WithFileLockAsync{T}"/>：上游 <c>describe('withFileLock')</c> 的 20 条 <c>it</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组几乎全部在判"该不该接管"。</b> 锁的全部风险都压在一句话上：**证明不了持锁者已经走了，
/// 就必须等**。等错了只是慢；接管错了是两个写者同时以为自己在写同一份文件。
/// 所以下面八种"记录长得像死的但其实不能动"、两种"删不掉"、三种"claim 出事"全都有独立用例。
/// </para>
/// <para>
/// <b>超时那几条必须真的等过期限。</b> `waitMs: 50` 之外没有别的办法区分"真的等到超时"与
/// "实现压根没看这个参数"——除非断言墙上时间（第 20 条就是干这个的）。
/// </para>
/// </remarks>
public sealed class FileLockTests : TempRoots
{
    /// <summary>
    /// 一个探针报告"不存在"的 pid。真的已退出的 pid 会在用例跑的过程里被重新发出去
    /// （Windows 尤其快），所以固定用一个不可能被分配的号。
    /// </summary>
    private const int ExitedPid = 2_000_000_000;

    private const string LockSuffix = ".lock";

    private static string Record(int pid) => $"{pid}\n";

    [Fact]
    public async Task CancelsAWaitingWriterWithoutReleasingTheCurrentHolder()
    {
        var target = Path.Join(NewRoot(), "document");
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var holder = AtomicFile.WithFileLockAsync(target, async () =>
        {
            entered.SetResult();
            await release.Task;
            return true;
        });
        await entered.Task;

        using var cancellation = new CancellationTokenSource();
        var called = false;
        try
        {
            var waiter = AtomicFile.WithFileLockAsync(
                target,
                () => { called = true; return Task.FromResult(true); },
                new FileLockOptions { Wait = TimeSpan.FromSeconds(10), CancellationToken = cancellation.Token });

            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);

            // 取消的是**等待者**，不是持锁者：操作没跑，锁还在，里面还是持锁者的 pid。
            Assert.False(called);
            Assert.Equal(Record(Environment.ProcessId), await File.ReadAllTextAsync(target + LockSuffix));

            // 带着已取消的令牌再要一次：连尝试都不该有。
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => AtomicFile.WithFileLockAsync(
                    target,
                    () => Task.FromResult(true),
                    new FileLockOptions { CancellationToken = cancellation.Token }));
        }
        finally
        {
            release.SetResult();
            await holder;
        }

        Assert.False(File.Exists(target + LockSuffix));
    }

    [Fact]
    public async Task RetriesEpermOnlyWhenTheLockPathCurrentlyExists()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        var lockPath = target + LockSuffix;
        await File.WriteAllTextAsync(lockPath, "holder\n");

        var fileSystem = new FaultyFileSystem { LockCreateFailures = 1 };
        using var timer = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            await Task.Delay(50, timer.Token).ConfigureAwait(false);
            File.Delete(lockPath);
        }, timer.Token);

        var called = false;
        await AtomicFile.WithFileLockAsync(
            target,
            () => { called = true; return Task.FromResult(true); },
            fileSystem: fileSystem);

        await timer.CancelAsync();
        Assert.True(called);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreservesPersistentEpermWhenNoLockPathExists(bool windows)
    {
        // **两个平台都要判。** 上游这条用 `it.each(['win32','linux'])` 就是怕只判一边：
        // Windows 侧允许一次"未确认的 EPERM"（对方可能刚好在探测前释放），非 Windows 侧一次都不许。
        var fileSystem = new FaultyFileSystem { Windows = windows, LockCreateFailures = 2 };
        var called = false;

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(
            () => AtomicFile.WithFileLockAsync(
                Path.Join(NewRoot(), "document"),
                () => { called = true; return Task.FromResult(true); },
                fileSystem: fileSystem));

        Assert.Equal(AtomicFileErrorCode.Permission, error.Code);
        Assert.False(called);
    }

    [Fact]
    public async Task AcquiresTheWindowsLockWhenItsHolderReleasesBeforeTheContentionProbe()
    {
        // Windows 上独占创建可能报 EPERM 而此刻锁已经不在——那种"未确认"只值一次重试。
        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target + LockSuffix, "holder\n");

        var fileSystem = new FaultyFileSystem
        {
            Windows = true,
            LockCreateFailures = 1,
            ReleaseLockBeforeProbe = true,
        };

        var result = await AtomicFile.WithFileLockAsync(
            target, () => Task.FromResult("acquired"), fileSystem: fileSystem);

        Assert.Equal("acquired", result);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task RejectsAnInvalidParentHierarchyBeforeRunningTheOperation()
    {
        var root = NewRoot();
        var parent = Path.Join(root, "not-a-directory");
        await File.WriteAllTextAsync(parent, "occupied");

        var called = false;
        var error = await Assert.ThrowsAnyAsync<IOException>(
            () => AtomicFile.WithFileLockAsync(
                Path.Join(parent, "document"),
                () => { called = true; return Task.FromResult(true); }));

        // ⚠️ 消息与上游不同（`C185`）：Node 给 `ENOENT`/`ENOTDIR`，.NET 给
        // `DirectoryNotFoundException` 或"目录名无效"。判的是"抛"与"操作没跑"。
        Assert.False(string.IsNullOrEmpty(error.Message));
        Assert.False(called);
    }

    [Fact]
    public async Task TakesOverALockWhoseHolderExited()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));

        var fileSystem = new FaultyFileSystem { Probe = _ => true };
        var content = await AtomicFile.WithFileLockAsync(
            target,
            () => File.ReadAllTextAsync(target + LockSuffix),
            new FileLockOptions { Wait = TimeSpan.Zero },
            fileSystem);

        // 接管之后拿到的锁里是**自己的** pid；`Wait = 0` 说明接管那一步不许顺便判超时。
        Assert.Equal(Record(Environment.ProcessId), content);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task TakesOverTheLockOfAProcessThatReallyExited()
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows 会几乎立刻把退出的 pid 重新发出去，真实的探针在这里不可判。上游正是
            // 用 `it.skipIf(process.platform === 'win32')` 处理这一条的。
            Assert.Skip("Windows 会立刻复用退出的 pid，真探针不可判");
        }

        var root = NewRoot();
        var target = Path.Join(root, "document");
        using var child = System.Diagnostics.Process.Start("/bin/sh", ["-c", "exit 0"])!;
        await child.WaitForExitAsync();
        await File.WriteAllTextAsync(target + LockSuffix, Record(child.Id));

        var result = await AtomicFile.WithFileLockAsync(
            target, () => Task.FromResult("acquired"), new FileLockOptions { Wait = TimeSpan.Zero });

        Assert.Equal("acquired", result);
    }

    [Fact]
    public async Task AdmitsOneContenderAtATimeWhenSeveralTakeOverTheSameExitedHolder()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));

        // 探针只让那一个假 pid 报"不在"（上游 `probeExited()` 的默认参数就是 `[EXITED_PID]`，
        // 其余 pid 交给真探针）。写成 `_ => true` 等于让活着的竞争者也被判成死的。
        var fileSystem = new FaultyFileSystem { Probe = pid => pid == ExitedPid };
        var active = 0;
        var overlapped = false;

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AtomicFile.WithFileLockAsync(
            target,
            async () =>
            {
                active += 1;
                overlapped |= active > 1;
                await Task.Delay(5);
                active -= 1;
                return true;
            },
            new FileLockOptions { Wait = TimeSpan.FromSeconds(10) },
            fileSystem)));

        // **八个人抢同一把死锁，一个都不许重叠。** 少了 claim 那一步，这里会同时进去两个。
        Assert.False(overlapped);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task WaitsForTheLockOfEveryRecordThatProvesNothingAboutItsHolder()
    {
        // 八种"看着像死的、其实证明不了"。每一种都配一个 `_ => absent` 的探针——
        // 也就是说：**只有那一条形状/范围/自我检查**能挡住接管，其余全放开。
        (string Label, string Text, bool Absent)[] cases =
        [
            ("a live holder", Record(ExitedPid), false),
            ("this process", Record(Environment.ProcessId), true),
            ("an empty record", "", true),
            ("an incomplete record", "12", true),
            ("a record that is not a PID", "holder\n", true),
            ("a record naming a process group", "0\n", true),
            ("a record beyond the int32 range", "2147483648\n", true),
            ("a record beyond the safe integer range", "99999999999999999999\n", true),
            // **第九种是本仓自己补的，上游没有这一条。** 它盯的是正则锚点：`"12\n\n"` 在
            // `^[0-9]+\n$` 下**通过**（.NET 的 `$` 还匹配末尾换行之前），于是这条记录会被当成
            // "pid 12"、探针说 12 不在、锁被误删。JS 的 `$` 只认串尾，所以上游那一侧看不出差别，
            // 它的八条用例里也没有任何一条的正文里带两个换行。
            ("a record with a trailing blank line", "12\n\n", true),
        ];

        foreach (var (label, text, absent) in cases)
        {
            var root = NewRoot();
            var target = Path.Join(root, "document");
            await File.WriteAllTextAsync(target + LockSuffix, text);

            var fileSystem = new FaultyFileSystem { Probe = _ => absent };
            var error = await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
                target,
                () => Task.FromResult(true),
                new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
                fileSystem));

            Assert.Contains("timed out waiting for the writer lock", error.Message, StringComparison.Ordinal);
            Assert.Equal(text, await File.ReadAllTextAsync(target + LockSuffix));
        }
    }

    [Fact]
    public async Task WaitsForAHolderWhoseProcessExistsUnderAnotherUser()
    {
        var target = Path.Join(NewRoot(), "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));

        // 探针报"访问被拒"（`EPERM`）⇒ 那个进程**在**，只是不归我管。答"走了"就会接管一个活着的写者。
        var fileSystem = new FaultyFileSystem { Probe = _ => false };

        await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => Task.FromResult(true),
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
            fileSystem));
    }

    [Fact]
    public async Task KeepsItsOwnLockWhenTheRuntimeCannotProbeItself()
    {
        var target = Path.Join(NewRoot(), "document");
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var holder = AtomicFile.WithFileLockAsync(target, async () =>
        {
            entered.SetResult();
            await release.Task;
            return true;
        });
        await entered.Task;

        try
        {
            // 探针对**所有** pid 都说"不在了"，包括自己的。没有那道自我检查，持锁者会把自己的锁接管掉。
            var fileSystem = new FaultyFileSystem { Probe = _ => true };
            await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
                target,
                () => Task.FromResult(true),
                new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
                fileSystem));
        }
        finally
        {
            release.SetResult();
            await holder;
        }
    }

    [Fact]
    public async Task KeepsALockWhoseHolderReusedTheExitedPidWhileThisContenderClaimedIt()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        var held = Record(ExitedPid);
        await File.WriteAllTextAsync(target + LockSuffix, held);

        // 第一问"不在了"，之后都"在"（pid 被复用）。claim 之后重读还要再问一次，那一次必须挡住删除。
        var answers = 1;
        var fileSystem = new FaultyFileSystem
        {
            Probe = _ => answers-- > 0,
            AfterClaim = _ =>
            {
                File.Delete(target + LockSuffix);
                File.WriteAllText(target + LockSuffix, held);
                return Task.CompletedTask;
            },
        };

        await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => Task.FromResult(true),
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
            fileSystem));

        Assert.Equal(held, await File.ReadAllTextAsync(target + LockSuffix));
    }

    [Fact]
    public async Task WaitsWhenTheExitedHoldersLockCannotBeRemoved()
    {
        var target = Path.Join(NewRoot(), "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));

        // 确证已死、也拿到了 claim，但删除本身失败（Windows 上别的软件短暂按住就是这个形状）。
        // "删不掉"必须等同于"这次没接管"，而不是"协议坏了"。
        var fileSystem = new FaultyFileSystem { Probe = _ => true, LockRemovalFails = true };
        var called = false;

        await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => { called = true; return Task.FromResult(true); },
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
            fileSystem));

        Assert.False(called);
    }

    [Fact]
    public async Task WaitsForALockItCannotRead()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");

        // 一个**同名目录**占住锁的位置：独占创建撞上它、内容又读不出来。
        // 读不出来证明不了持锁者走了，所以只能等（`TryReadTextAsync` 把读取失败折成 null）。
        Directory.CreateDirectory(target + LockSuffix);

        await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => Task.FromResult(true),
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) }));
    }

    [Fact]
    public async Task LeavesAnExitedHoldersLockToTheContenderThatClaimedItsRecord()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        var held = Record(ExitedPid);
        await File.WriteAllTextAsync(target + LockSuffix, held);

        // 已经有人为这条记录占了 claim：别人不许删。claim 的名字就是记录内容的摘要。
        var claim = $"{target}{LockSuffix}.takeover-{ClaimSuffix(held)}";
        await File.WriteAllTextAsync(claim, "1\n");

        var fileSystem = new FaultyFileSystem { Probe = _ => true };
        await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => Task.FromResult(true),
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
            fileSystem));

        Assert.Equal(held, await File.ReadAllTextAsync(target + LockSuffix));
    }

    [Fact]
    public async Task KeepsALockThatAnotherContenderAcquiredWhileThisOneClaimedTheExitedRecord()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));
        var successor = Record(Environment.ProcessId);

        var fileSystem = new FaultyFileSystem
        {
            Probe = _ => true,
            AfterClaim = _ =>
            {
                File.WriteAllText(target + LockSuffix, successor);
                return Task.CompletedTask;
            },
        };

        await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => Task.FromResult(true),
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
            fileSystem));

        // **接管必须重读一次记录。** 少了那一次重读，这里删掉的就是别人刚拿到的新锁。
        Assert.Equal(successor, await File.ReadAllTextAsync(target + LockSuffix));
        Assert.Equal("document.lock", Assert.Single(Directory.GetFileSystemEntries(root).Select(Path.GetFileName)));
    }

    [Fact]
    public async Task RetriesAfterAClaimIsRefusedWithEperm()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));

        var fileSystem = new FaultyFileSystem { Probe = _ => true, ClaimFailure = AtomicFileErrorCode.Permission };
        using var timer = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            await Task.Delay(30, timer.Token).ConfigureAwait(false);
            fileSystem.ClaimFailure = null;
        }, timer.Token);

        var result = await AtomicFile.WithFileLockAsync(
            target, () => Task.FromResult("acquired"), new FileLockOptions { Wait = TimeSpan.FromSeconds(10) }, fileSystem);

        await timer.CancelAsync();
        Assert.Equal("acquired", result);
    }

    [Fact]
    public async Task SurfacesAClaimFailureThatIsNotContention()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));

        // `EIO` 不是争用：重试只会把一次真故障拖成一次超时。
        var fileSystem = new FaultyFileSystem { Probe = _ => true, ClaimFailure = AtomicFileErrorCode.Other };
        var called = false;

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => { called = true; return Task.FromResult(true); },
            fileSystem: fileSystem));

        Assert.Equal(AtomicFileErrorCode.Other, error.Code);
        Assert.False(called);
    }

    [Fact]
    public async Task RunsTheOperationWhenItsClaimCannotBeRemovedAfterwards()
    {
        var root = NewRoot();
        var target = Path.Join(root, "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(ExitedPid));

        // 残留的 claim 命名的是一条**已经不是当前锁**的记录，所以它挡不住以后任何接管——
        // 清理失败不该让这次成功变成失败。
        var fileSystem = new FaultyFileSystem { Probe = _ => true, ClaimRemovalFails = true };

        var result = await AtomicFile.WithFileLockAsync(
            target, () => Task.FromResult("acquired"), new FileLockOptions { Wait = TimeSpan.Zero }, fileSystem);

        Assert.Equal("acquired", result);
    }

    [Fact]
    public async Task WaitsForTheCallerStatedLimitRatherThanTheProtocolDefault()
    {
        var target = Path.Join(NewRoot(), "document");
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var holder = AtomicFile.WithFileLockAsync(target, async () =>
        {
            entered.SetResult();
            await release.Task;
            return true;
        });
        await entered.Task;

        // **墙上时间是这条唯一的判据。** 不看耗时的话，"无视 waitMs、等满 2 秒默认值"也报同一句超时。
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await Assert.ThrowsAsync<TimeoutException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => Task.FromResult("impatient"),
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) }));
        Assert.True(
            System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1),
            "waitMs 被无视了：它等满了协议默认值");

        var patient = AtomicFile.WithFileLockAsync(
            target, () => Task.FromResult("patient"), new FileLockOptions { Wait = TimeSpan.FromSeconds(10) });
        release.SetResult();
        await holder;
        Assert.Equal("patient", await patient);
    }

    [Fact]
    public async Task WaitsForTheDefaultLimitWhenTheCallerStatesNone()
    {
        // **上游没有这一条。** 它判的是"不给上限时那 2 秒到底用没用上"——本仓第一版把它写成了
        // `>= options.Wait`，而 `Wait` 是 `TimeSpan?`：提升比较遇到 null 恒为 false，于是
        // "没给上限"变成"永远不超时"。任何另一条用例都判不到它（它们全给了 Wait）。
        var target = Path.Join(NewRoot(), "document");
        await File.WriteAllTextAsync(target + LockSuffix, Record(Environment.ProcessId));

        var fileSystem = new FaultyFileSystem { Probe = pid => pid == ExitedPid };
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var pending = AtomicFile.WithFileLockAsync(target, () => Task.FromResult("acquired"), fileSystem: fileSystem);

        // 回归成"永不超时"时这条不许把整轮挂住：先跟一个 5 秒的哨兵赛跑，再要那个异常。
        var finished = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(ReferenceEquals(finished, pending), "没给上限时既不超时也不返回：默认值没生效");

        var error = await Assert.ThrowsAsync<TimeoutException>(() => pending);

        Assert.Contains("timed out waiting for the writer lock", error.Message);
        Assert.InRange(
            System.Diagnostics.Stopwatch.GetElapsedTime(started),
            TimeSpan.FromSeconds(1.5),
            TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task SurfacesAnUnreleasableLockAfterRunningTheOperation()
    {
        // **上游没有这一条，但它判的正是上游的行为。** 上游的 `finally` 是一句裸的
        // `rm(lockPath, { force: true })`：删不掉就让它盖掉操作结果。本仓第一版把它吞了
        // （理由写的是"别让清理失败盖掉成功"), 于是"锁没释放"这件事彻底无声——而它意味着
        // 这把锁成了孤儿（记录里是本进程 pid，本进程还活着 ⇒ 后面每个写者都等到超时）。
        var target = Path.Join(NewRoot(), "document");
        var fileSystem = new FaultyFileSystem { LockRemovalFails = true };
        var ran = false;

        var error = await Assert.ThrowsAsync<AtomicFileSystemException>(() => AtomicFile.WithFileLockAsync(
            target,
            () => { ran = true; return Task.FromResult(true); },
            new FileLockOptions { Wait = TimeSpan.FromMilliseconds(50) },
            fileSystem));

        Assert.True(ran, "操作没跑就报了释放失败：判据读的是「跑完之后才失败」");
        Assert.Equal(AtomicFileErrorCode.Busy, error.Code);
    }

    /// <summary>claim 文件名的后缀：记录内容的 SHA-256 前 16 位十六进制（小写）。</summary>
    private static string ClaimSuffix(string record) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(record)))[..16];
}
