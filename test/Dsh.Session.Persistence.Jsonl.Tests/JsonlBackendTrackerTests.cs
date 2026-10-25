namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 后端在进程内的记账（上游 <c>storage.ts</c> 的 <c>JsonlBackendTracker</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层的判据几乎全是"谁拥有这个 id"。</b> 物化之前磁盘上什么都没有，所以
/// "这个会话已经存在/已经被写"这件事只记在这里；记错了，症状是**两个写者同时写一份日志**
/// 或者**一个写者被自己挡住**。
/// </para>
/// <para>
/// 另一半是两条扫描：服务级 flush 要把每个活着的写句柄排空+刷新（一个失败不许拖住别人），
/// 拆除要把每个还开着的句柄关掉（close 自己去排空那批路由事件）。
/// </para>
/// </remarks>
public sealed class JsonlBackendTrackerTests
{
    private static SessionHeader Header(string id) => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = "/work",
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq) =>
        new(1) { Seq = new SessionSeq(seq), Time = 1 };

    private static JsonlSessionHandle Handle(HandleStorageFake storage, string id, SessionAccess access = SessionAccess.Write) =>
        new(
            storage,
            new SessionId(id),
            Header(id),
            access,
            new JsonlStorageHandleState { InheritedEventCount = SessionLogOffset.Zero });

    [Fact]
    public void RegisterCreatedRejectsADuplicateIdBecauseTheDuplicateIsTheFact()
    {
        var tracker = new JsonlBackendTracker("jsonl");

        tracker.RegisterCreated(Header("dup"), SessionLogOffset.Zero);

        // 创建撞 id 时"重复"本身就是判据（不是"已被占用"）：调用方要报 already-exists。
        _ = Assert.Throws<SessionAlreadyExistsException>(
            () => tracker.RegisterCreated(Header("dup"), SessionLogOffset.Zero));
        Assert.True(tracker.HasPending(new SessionId("dup")));
    }

    [Fact]
    public void ClaimWriteRejectsAnActiveOwner()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        tracker.ClaimWrite(new SessionId("taken"));

        _ = Assert.Throws<SessionAlreadyOwnedException>(() => tracker.ClaimWrite(new SessionId("taken")));

        // 回滚之后可以重新占：失败的写打开不能把这个 id 永久锁死。
        tracker.ReleaseClaim(new SessionId("taken"));
        tracker.ClaimWrite(new SessionId("taken"));
    }

    [Fact]
    public void ADistinctSessionIsIndependentlyOwned()
    {
        var tracker = new JsonlBackendTracker("jsonl");

        tracker.RegisterCreated(Header("a"), SessionLogOffset.Zero);
        tracker.RegisterCreated(Header("b"), SessionLogOffset.Zero);

        // 两个会话各自独立：既都能占住，也都在待物化表里。
        tracker.ClaimWrite(new SessionId("c"));
        Assert.Equal(2, tracker.PendingEntries().Count);
        Assert.True(tracker.HasPending(new SessionId("a")));
        Assert.True(tracker.HasPending(new SessionId("b")));
    }

    [Fact]
    public void MaterializingDropsThePendingEntryButKeepsTheOwnership()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        tracker.RegisterCreated(Header("m"), SessionLogOffset.Zero);

        tracker.Materialized(new SessionId("m"));

        Assert.False(tracker.HasPending(new SessionId("m")));
        // 所有权还在：同一个进程里再来一次写打开仍然要报已占用。
        _ = Assert.Throws<SessionAlreadyOwnedException>(() => tracker.ClaimWrite(new SessionId("m")));
    }

    [Fact]
    public void ReleaseDropsThePendingEntryOnlyWhenTheSessionNeverMaterialized()
    {
        var pending = new JsonlBackendTracker("jsonl");
        var storage = new HandleStorageFake();
        var unmaterialized = Handle(storage, "gone");
        pending.RegisterCreated(Header("gone"), SessionLogOffset.Zero);
        pending.Adopt(unmaterialized);

        pending.Release(unmaterialized, materialized: false);

        // 从未物化的创建者什么都不留下——那个会话从来没有存在过。
        Assert.False(pending.HasPending(new SessionId("gone")));
        pending.ClaimWrite(new SessionId("gone"));

        var durable = new JsonlBackendTracker("jsonl2");
        var kept = Handle(storage, "kept");
        durable.RegisterCreated(Header("kept"), SessionLogOffset.Zero);
        durable.Adopt(kept);
        durable.Release(kept, materialized: true);

        // 物化过的会话即使句柄关了，"它存在"这个事实也不能被抹掉。
        Assert.True(durable.HasPending(new SessionId("kept")));
    }

    [Fact]
    public async Task ServiceFlushSkipsAWriteClaimWhoseHandleIsStillOpening()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        var storage = new HandleStorageFake();
        var open = tracker.Adopt(Handle(storage, "opening"));
        await open.FlushAsync();
        await open.CloseAsync();
        // 关掉之后重新占一份"句柄还在构造中"的所有权（值为 null 的占位）。
        tracker.ReleaseClaim(new SessionId("opening"));
        tracker.ClaimWrite(new SessionId("opening"));

        // 构造中的占位没有任何东西可路由：跳过它不是漏，而是唯一正确的做法。
        await tracker.FlushAllAsync();
        Assert.Equal(1, storage.HeaderWrites);
    }

    [Fact]
    public async Task ServiceFlushDrainsEveryActiveHandleAndAggregatesFailures()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        var healthyStorage = new HandleStorageFake();
        var failingStorage = new HandleStorageFake();
        var healthy = tracker.Adopt(Handle(healthyStorage, "healthy"));
        var failing = tracker.Adopt(Handle(failingStorage, "failing"));
        await healthy.FlushAsync();
        await failing.FlushAsync();
        var refused = new IOException("backend write refused");
        failingStorage.OnPersistBatch = (_, _, _) => throw refused;
        healthy.EnqueueLive(TurnStart(0), _ => { });
        failing.EnqueueLive(TurnStart(0), _ => { });

        var failure = await Assert.ThrowsAsync<AggregateException>(() => tracker.FlushAllAsync());

        // 一个失败不拖住别人：健康的那个照旧落了盘。
        Assert.Equal([refused], failure.InnerExceptions, ReferenceEqualityComparer.Instance);
        Assert.Single(healthyStorage.Log);
        Assert.Empty(failingStorage.Log);

        // 失败的批次被保留：后端恢复之后再刷一次，恰好落一次。
        failingStorage.OnPersistBatch = null;
        await tracker.FlushAllAsync();
        Assert.Single(failingStorage.Log);
    }

    /// <summary>
    /// 决定性实验：**两个**句柄同时失败时，`await` 交出的到底是聚合还是被拆开的第一个（`C151`）。
    /// </summary>
    /// <remarks>
    /// <b>为什么必须两个。</b> C# 的 `await` 只在**恰好一个**内层异常时把它拆出来；
    /// 多个时抛出的是那个 `AggregateException` 本身。所以"一个失败"证明不了聚合契约，
    /// 而现有相邻用例恰好只造一个失败——它们能过，不代表 `C151` 不存在。
    /// </remarks>
    [Fact]
    public async Task TwoSimultaneousFailuresSurfaceTheWholeAggregate()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        var first = new HandleStorageFake();
        var second = new HandleStorageFake();
        var firstHandle = tracker.Adopt(Handle(first, "first"));
        var secondHandle = tracker.Adopt(Handle(second, "second"));
        await firstHandle.FlushAsync();
        await secondHandle.FlushAsync();

        var firstError = new IOException("first refused");
        var secondError = new IOException("second refused");
        first.OnPersistBatch = (_, _, _) => throw firstError;
        second.OnPersistBatch = (_, _, _) => throw secondError;
        firstHandle.EnqueueLive(TurnStart(0), _ => { });
        secondHandle.EnqueueLive(TurnStart(1), _ => { });

        var failure = await Assert.ThrowsAsync<AggregateException>(() => tracker.FlushAllAsync());

        // **两个失败、两条都在**：`await` 没有把它们拆成一个。这直接推翻了 `C151` 的前提——
        // C# 只在"任务里只有一个内层异常"时拆包，而 async 方法里显式抛出的 `AggregateException`
        // 会被任务再包一层，于是拆出来的正是那个聚合本身，`InnerExceptions` 原样保留。
        Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.Contains(failure.InnerExceptions, inner => ReferenceEquals(inner, firstError));
        Assert.Contains(failure.InnerExceptions, inner => inner.Message.Contains("seq mismatch", StringComparison.Ordinal));
        Assert.Empty(first.Log);
        Assert.Empty(second.Log);
    }

    [Fact]
    public async Task ServiceFlushTreatsAHandleClosedDuringTheSweepAsFlushed()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        var storage = new HandleStorageFake();
        var handle = tracker.Adopt(Handle(storage, "closed-mid-sweep"));
        await handle.FlushAsync();
        // 关掉句柄但**不**从记账里摘掉：真实装配里 releaseHandle 会摘，
        // 而这条判据要的正是"扫描撞上一个刚关掉的句柄"。
        await handle.CloseAsync();

        await tracker.FlushAllAsync();

        // 不报错：close 自己已经在拒绝这次 flush 之前把路由缓冲耐久排空了。
        Assert.Equal(1, storage.HeaderWrites);
    }

    [Fact]
    public async Task CloseAllClosesEveryOpenHandleAndAggregatesTheFailures()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        var healthyStorage = new HandleStorageFake { Tracker = tracker };
        var failingStorage = new HandleStorageFake { Tracker = tracker };
        var healthy = tracker.Adopt(Handle(healthyStorage, "h"));
        var failing = tracker.Adopt(Handle(failingStorage, "f"));
        await healthy.FlushAsync();
        await failing.FlushAsync();
        failingStorage.OnPersistBatch = (_, _, _) => throw new IOException("drain exploded");
        failing.EnqueueLive(TurnStart(1), _ => { });

        var failure = await Assert.ThrowsAsync<AggregateException>(() => tracker.CloseAllAsync());

        // 一个失败不阻止其余的关闭。
        Assert.Single(failure.InnerExceptions);
        Assert.Empty(tracker.OpenHandles);
        Assert.Equal(1, healthyStorage.LeaseReleases);
    }

    [Fact]
    public async Task CloseAllOnAnEmptyTrackerIsANoOp()
    {
        var tracker = new JsonlBackendTracker("jsonl");

        await tracker.CloseAllAsync();

        Assert.Empty(tracker.OpenHandles);
    }

    [Fact]
    public async Task ReleaseUnbindsTheLiveRouteSoALaterSweepIgnoresTheHandle()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        var storage = new HandleStorageFake();
        var handle = tracker.Adopt(Handle(storage, "unbound"));
        await handle.FlushAsync();
        tracker.Release(handle, materialized: true);
        handle.EnqueueLive(TurnStart(0), _ => { });

        await tracker.FlushAllAsync();

        // 已经交还记账的句柄不再被服务级 flush 照顾（它的缓冲由它自己的 close 负责）。
        Assert.Empty(storage.Log);
        Assert.Equal(1, storage.HeaderWrites);
    }

    [Fact]
    public async Task AReadHandleIsTrackedForTeardownButOwnsNothing()
    {
        var tracker = new JsonlBackendTracker("jsonl");
        var storage = new HandleStorageFake { Tracker = tracker };
        var reader = tracker.Adopt(Handle(storage, "read", SessionAccess.Read));

        // 只读句柄要进拆除集合，但不占写所有权——否则别人永远打不开这个会话来写。
        tracker.ClaimWrite(new SessionId("read"));
        await tracker.CloseAllAsync();

        Assert.Empty(tracker.OpenHandles);
        Assert.True(reader.IsClosed);
    }
}
