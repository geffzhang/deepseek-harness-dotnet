namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>一个可以逐方法替换的租约文件系统。</summary>
/// <remarks>
/// <b>默认转发到真实磁盘。</b> 这一层的判据一半是"真文件被真独占"（<see cref="FileShare.None"/>
/// 在两个平台上都真的排他），换成全假的内存实现就把那半边一起换掉了；另一半是"路径在复核
/// 那一刻变成了别的东西"，那件事在 Windows 上**物理上做不出来**（持有时删除会撞共享冲突，
/// 实测 <c>HResult=0x80070020</c>），只能靠注入。所以两类用例共用这一个假件，
/// 各自只替换它要的那一个方法。
/// </remarks>
internal sealed class LeaseFileSystemFake : IJsonlLeaseFileSystem
{
    /// <summary>真实磁盘实现，作为默认转发目标。</summary>
    private readonly IJsonlLeaseFileSystem _inner = JsonlLeaseFileSystem.Instance;

    /// <summary><c>ensureDirectory</c> 的替换实现。</summary>
    public Func<string, Task>? OnEnsureDirectory { get; init; }

    /// <summary><c>open</c> 的替换实现。</summary>
    public Func<string, Task<IJsonlLeaseLockHandle>>? OnOpen { get; init; }

    /// <summary><c>inspect</c> 的替换实现。</summary>
    public Func<string, Task<JsonlLockIdentity>>? OnInspect { get; init; }

    /// <summary>被打开过几次。</summary>
    public int Opens { get; private set; }

    /// <summary>被检查过几次。</summary>
    public int Inspects { get; private set; }

    /// <inheritdoc />
    public Task EnsureDirectoryAsync(string path) =>
        OnEnsureDirectory is null ? _inner.EnsureDirectoryAsync(path) : OnEnsureDirectory(path);

    /// <inheritdoc />
    public Task<IJsonlLeaseLockHandle> OpenAsync(string path)
    {
        Opens++;
        return OnOpen is null ? _inner.OpenAsync(path) : OnOpen(path);
    }

    /// <inheritdoc />
    public Task<JsonlLockIdentity> InspectAsync(string path)
    {
        Inspects++;
        return OnInspect is null ? _inner.InspectAsync(path) : OnInspect(path);
    }
}

/// <summary>一个假锁句柄（记录自己被关过几次）。</summary>
internal sealed class LeaseLockHandleFake(JsonlLockIdentity held) : IJsonlLeaseLockHandle
{
    /// <summary>被关过几次。</summary>
    public int Closes { get; private set; }

    /// <inheritdoc />
    public JsonlLockIdentity Held { get; } = held;

    /// <inheritdoc />
    public Task CloseAsync()
    {
        Closes++;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(CloseAsync());
}

/// <summary>
/// 跨进程写锁（上游 <c>tests/lease.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游那份 spec 有 19 条</b>（10 条直跑 + 9 条 <c>it.skipIf(win32)</c>），其中 <b>18 条</b>经
/// <c>backend.create()</c> / <c>backend.open()</c> 走到锁——它们同时在测 <c>index.ts</c> 的取锁时机、
/// <c>close()</c> 的聚合顺序，以及"未物化的会话没有磁盘足迹"。只有 1 条
/// （<c>release is idempotent and never removes the lock file</c>）直接碰
/// <c>SessionWriteLease.acquire</c>。
/// </para>
/// <para>
/// 所以这一组不是"上游 19 条的翻译"，而是<b>把那 18 条里属于这一层的可观察部分分离出来</b>：
/// 排他、释放、幂等、错误码翻译、有界重试、复核失败时关句柄；剩下"取锁时机 / 聚合 / 足迹"
/// 那半边归 <c>index.ts</c>。反过来，上游那 9 条 <c>skipIf(win32)</c> 在本仓**能测**——
/// 因为 <see cref="FileShare.None"/> 在 Windows 上也是强制排他，且 Win32 那条真信号量路径
/// 上游根本没法覆盖（它被 <c>v8 ignore</c> 包着）。
/// </para>
/// <para>
/// <b>一处上游的两条在本仓合成一条</b>：上游"打开锁文件被拒"(<c>open</c> 抛 EACCES) 与
/// "flock 非争用失败"是两个 syscall 两个失败点；本仓把取锁合成<b>一次</b>
/// <c>OpenAsync</c>（<see cref="FileShare.None"/> 的排他就是那把锁），所以两者都从
/// <c>OpenAsync</c> 出来，由 <see cref="SurfacesANonContentionFileFailure"/> 一并覆盖。
/// </para>
/// </remarks>
public sealed class JsonlWriteLeaseTests
{
    private static string NewDirectory() =>
        Path.Combine(Path.GetTempPath(), "dsh-jsonl-lease-" + Guid.NewGuid().ToString("N"));

    private static JsonlLeaseRuntimeOverrides Posix(IJsonlLeaseFileSystem? files = null) => new()
    {
        Platform = "linux",
        FileSystem = files,
    };

    private static void Cleanup(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task ExcludesASecondAcquireWhileTheSemaphoreIsHeldAndAdmitsItAfterRelease()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // 命名信号量是 Win32 原语；非 Windows 上走文件那条路。
        }

        var directory = NewDirectory();
        try
        {
            var holder = await JsonlWriteLease.AcquireAsync(directory, new SessionId("excluded"));

            var contention = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
                () => JsonlWriteLease.AcquireAsync(directory, new SessionId("excluded")));
            Assert.Equal("excluded", contention.SessionId.Value);

            await holder.ReleaseAsync();

            // 释放之后后来者拿到的是**同一把**内核对象（名字一样，计数回到 1）。
            var successor = await JsonlWriteLease.AcquireAsync(directory, new SessionId("excluded"));
            await successor.ReleaseAsync();
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task CreatesTheSessionDirectoryBeforeTakingTheLock()
    {
        // 锁有可能是第一个碰这个目录的东西：上游在建目录之后才 open 锁文件，
        // 顺序反过来的症状是"第一次物化永远失败、第二次就好了"。
        var directory = NewDirectory();
        try
        {
            Assert.False(Directory.Exists(directory));
            var lease = await JsonlWriteLease.AcquireAsync(directory, new SessionId("s"));
            try
            {
                Assert.True(Directory.Exists(directory));
            }
            finally
            {
                await lease.ReleaseAsync();
            }
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task ReleaseIsIdempotent()
    {
        var directory = NewDirectory();
        try
        {
            var lease = await JsonlWriteLease.AcquireAsync(directory, new SessionId("once"), Posix());
            await lease.ReleaseAsync();
            await lease.ReleaseAsync();
            await lease.DisposeAsync();
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task KeepsDistinctSessionsIndependentlyLockable()
    {
        var first = NewDirectory();
        var second = NewDirectory();
        try
        {
            var a = await JsonlWriteLease.AcquireAsync(first, new SessionId("indep-a"));
            var b = await JsonlWriteLease.AcquireAsync(second, new SessionId("indep-b"));
            await a.ReleaseAsync();
            await b.ReleaseAsync();
        }
        finally
        {
            Cleanup(first);
            Cleanup(second);
        }
    }

    [Fact]
    public void DerivesACaseFoldedSemaphoreName()
    {
        // Windows 的路径不区分大小写：同一个目录用两种拼法打开必须落到同一把锁上，
        // 否则两个写者各拿一把锁、各自以为自己是唯一写者。
        Assert.Equal(
            JsonlWriteLease.SemaphoreName(@"C:\Sessions\A\session.lock"),
            JsonlWriteLease.SemaphoreName(@"c:\sessions\a\SESSION.LOCK"));
        Assert.NotEqual(
            JsonlWriteLease.SemaphoreName(@"C:\Sessions\A\session.lock"),
            JsonlWriteLease.SemaphoreName(@"C:\Sessions\B\session.lock"));
        Assert.StartsWith("Local\\dsh-session-lock-", JsonlWriteLease.SemaphoreName("x"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MapsSemaphoreContentionToAlreadyOwned()
    {
        var directory = NewDirectory();
        try
        {
            var failure = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
                () => JsonlWriteLease.AcquireAsync(directory, new SessionId("busy"), new JsonlLeaseRuntimeOverrides
                {
                    Platform = "win32",
                    AcquireWin32 = _ => throw new JsonlFileSystemException("EBUSY", "injected contention"),
                }));

            Assert.Equal("busy", failure.SessionId.Value);
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task SurfacesANonContentionSemaphoreFailure()
    {
        var directory = NewDirectory();
        try
        {
            // "创建不了内核对象"不是"别人占着"：把它翻成已占用会让用户去查一个不存在的写者。
            var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(
                () => JsonlWriteLease.AcquireAsync(directory, new SessionId("eio"), new JsonlLeaseRuntimeOverrides
                {
                    Platform = "win32",
                    AcquireWin32 = _ => throw new JsonlFileSystemException("EIO", "injected CreateSemaphore failure"),
                }));

            Assert.Equal("EIO", failure.Code);
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task SurfacesASemaphoreReleaseFailure()
    {
        var directory = NewDirectory();
        try
        {
            var lease = await JsonlWriteLease.AcquireAsync(directory, new SessionId("release"), new JsonlLeaseRuntimeOverrides
            {
                Platform = "win32",
                AcquireWin32 = _ => Task.FromResult<nint>(1),
                ReleaseWin32 = _ => throw new JsonlFileSystemException("EIO", "injected release failure"),
            });

            var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(() => lease.ReleaseAsync());
            Assert.Equal("EIO", failure.Code);

            // 失败也把实例标成已释放：再试一次**静默返回**，不会二次释放。
            // 上游 `if (this.released) return` 在赋值之前就 return，所以第一次失败之后
            // `released` 已经是 true —— 幂等在这里的含义是"最多尝试一次"，不是"失败可重试"。
            await lease.ReleaseAsync();
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task ExcludesASecondFileLockAndAdmitsItAfterRelease()
    {
        var directory = NewDirectory();
        try
        {
            var holder = await JsonlWriteLease.AcquireAsync(directory, new SessionId("file-lock"), Posix());
            Assert.True(File.Exists(Path.Combine(directory, JsonlWriteLease.LeaseFilename)));

            var contention = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
                () => JsonlWriteLease.AcquireAsync(directory, new SessionId("file-lock"), Posix()));
            Assert.Equal("file-lock", contention.SessionId.Value);

            await holder.ReleaseAsync();

            // 释放从不删掉锁文件：留下的文件提供了后来者要复核的那个稳定身份。
            Assert.True(File.Exists(Path.Combine(directory, JsonlWriteLease.LeaseFilename)));
            var successor = await JsonlWriteLease.AcquireAsync(directory, new SessionId("file-lock"), Posix());
            await successor.ReleaseAsync();
            Assert.True(File.Exists(Path.Combine(directory, JsonlWriteLease.LeaseFilename)));
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task MapsFileContentionSpellingToAlreadyOwned()
    {
        var directory = NewDirectory();
        try
        {
            foreach (var code in new[] { "EAGAIN", "EWOULDBLOCK" })
            {
                var failure = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
                    () => JsonlWriteLease.AcquireAsync(directory, new SessionId("spelled"), Posix(new LeaseFileSystemFake
                    {
                        OnOpen = _ => throw new JsonlFileSystemException(code, "injected contention"),
                    })));

                Assert.Equal("spelled", failure.SessionId.Value);
            }
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task SurfacesANonContentionFileFailure()
    {
        var directory = NewDirectory();
        try
        {
            // 只读目录下"打不开锁文件"是真的失败，不是争用。
            var lease = JsonlWriteLease.AcquireAsync(directory, new SessionId("denied"), Posix(new LeaseFileSystemFake
            {
                OnOpen = _ => throw new JsonlFileSystemException("EACCES", "injected open refusal"),
            }));

            var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(() => lease);
            Assert.Equal("EACCES", failure.Code);
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task RetriesWhenTheLockPathIsReplacedUnderTheVerification()
    {
        // 一次"换掉"（unlink + 重建）把第一个被锁住的 inode 变成孤儿；重试锁上新的那个文件，
        // 复核通过。Windows 上真做不出这个动作（持有时删除会撞共享冲突，实测 0x80070020），
        // 所以这一条靠注入，注入的正是"复核那一刻路径已经不是打开时那一份"这个观测量。
        var directory = NewDirectory();
        try
        {
            // 两条身份的**长度都是 0**：真磁盘上锁文件永远是空的（取锁就截断，没有任何代码往里写
            // 字节），所以长度这条通道是退化的，unlink + 重建能改变的**只有 mtime**。
            // 让夹具把长度也改掉，就等于在钉一条现实中不会发生的判别通道 —— 那种用例看着更严，
            // 实际测的是"我实现的比较逻辑"而不是"上游那个 inode 判据的替代品够不够用"。
            var held = new JsonlLockIdentity(Exists: true, Length: 0, MtimeNs: 100);
            var orphaned = new JsonlLockIdentity(Exists: true, Length: 0, MtimeNs: 200);
            var handles = new List<LeaseLockHandleFake>();
            var files = new LeaseFileSystemFake
            {
                OnOpen = _ =>
                {
                    var handle = new LeaseLockHandleFake(held);
                    handles.Add(handle);
                    return Task.FromResult<IJsonlLeaseLockHandle>(handle);
                },
                OnInspect = _ => Task.FromResult(handles.Count == 1 ? orphaned : held),
            };

            var lease = await JsonlWriteLease.AcquireAsync(directory, new SessionId("churned"), Posix(files));

            Assert.Equal(2, files.Opens);
            Assert.Equal(2, files.Inspects);
            Assert.Equal(1, handles[0].Closes);
            await lease.ReleaseAsync();
            Assert.Equal(1, handles[1].Closes);
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task RetriesWhenTheLockPathVanishesUnderTheVerification()
    {
        var directory = NewDirectory();
        try
        {
            var held = new JsonlLockIdentity(Exists: true, Length: 0, MtimeNs: 100);
            var handles = new List<LeaseLockHandleFake>();
            var files = new LeaseFileSystemFake
            {
                OnOpen = _ =>
                {
                    var handle = new LeaseLockHandleFake(held);
                    handles.Add(handle);
                    return Task.FromResult<IJsonlLeaseLockHandle>(handle);
                },
                OnInspect = _ => Task.FromResult(handles.Count == 1 ? default : held),
            };

            var lease = await JsonlWriteLease.AcquireAsync(directory, new SessionId("vanished"), Posix(files));

            Assert.Equal(2, files.Opens);
            Assert.Equal(1, handles[0].Closes);
            await lease.ReleaseAsync();
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task GivesUpAsAlreadyOwnedWhenTheLockPathNeverStabilizes()
    {
        // 每次都被换掉：有界重试拒绝，而不是无休止地转。
        var directory = NewDirectory();
        try
        {
            var held = new JsonlLockIdentity(Exists: true, Length: 0, MtimeNs: 100);
            var unstable = new JsonlLockIdentity(Exists: true, Length: 999, MtimeNs: 999);
            var handles = new List<LeaseLockHandleFake>();
            var files = new LeaseFileSystemFake
            {
                OnOpen = _ =>
                {
                    var handle = new LeaseLockHandleFake(held);
                    handles.Add(handle);
                    return Task.FromResult<IJsonlLeaseLockHandle>(handle);
                },
                OnInspect = _ => Task.FromResult(unstable),
            };

            await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
                () => JsonlWriteLease.AcquireAsync(directory, new SessionId("unstable"), Posix(files)));

            Assert.Equal(JsonlWriteLease.MaxAttempts, files.Opens);
            // 每一次失败的尝试都把自己的描述符关掉——不关的话重试自己在跟自己抢锁。
            Assert.All(handles, handle => Assert.Equal(1, handle.Closes));
        }
        finally
        {
            Cleanup(directory);
        }
    }

    [Fact]
    public async Task ClosesTheHeldDescriptorWhenTheVerificationItselfFails()
    {
        var directory = NewDirectory();
        try
        {
            // 句柄必须是被**假件**造出来的，否则"关没关"没有观测量：只断言异常类型
            // 的话，把实现里那句 `handle.CloseAsync()` 删掉这条用例照样绿（变异验证抓出来的）。
            var handles = new List<LeaseLockHandleFake>();
            var files = new LeaseFileSystemFake
            {
                OnOpen = _ =>
                {
                    var handle = new LeaseLockHandleFake(new JsonlLockIdentity(true, 0, 100));
                    handles.Add(handle);
                    return Task.FromResult<IJsonlLeaseLockHandle>(handle);
                },
                OnInspect = _ => throw new JsonlFileSystemException("EACCES", "injected stat refusal"),
            };

            var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(
                () => JsonlWriteLease.AcquireAsync(directory, new SessionId("stat-blocked"), Posix(files)));

            Assert.Equal("EACCES", failure.Code);
            var handle = Assert.Single(handles);
            Assert.Equal(1, handle.Closes);
        }
        finally
        {
            Cleanup(directory);
        }
    }
}
