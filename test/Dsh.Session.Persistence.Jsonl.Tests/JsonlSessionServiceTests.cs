namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 服务面：创建 / 打开 / 刷新（上游 <c>index.ts</c> 的 <c>create</c> / <c>open</c> / <c>flush</c>，
/// 当前世代这一半）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组走的是 <see cref="ISessionHandle"/> 那个接缝</b>，不再直接碰下面的层：
/// 创建 → 追加 → 关闭 → 以读打开 → 读回来 → 以写打开 → 再追加。
/// 这是"这个后端能不能被上层当后端用"的最小判据。
/// </para>
/// <para>
/// 上游对应的用例在 <c>jsonl.spec.ts</c> 与 <c>lease.spec.ts</c> 里：
/// `lazy materialization: create() writes no file until the first append`、
/// `excludes a second instance while the holder is live`、
/// `a never-materialized create leaves no filesystem footprint at all`。
/// 历史世代的打开要先做迁移准备，本片不做。
/// </para>
/// </remarks>
public sealed class JsonlSessionServiceTests
{
    private static SessionHeader Header(string id = "s", string cwd = "/work") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = cwd,
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq, long turn = 1) =>
        new(turn) { Seq = new SessionSeq(seq), Time = 1 };

    private static TurnEndEvent TurnEnd(long seq, long turn = 1) =>
        new(turn, new CompletedTurnEnd()) { Seq = new SessionSeq(seq), Time = 2 };

    private static JsonlSessionService Service(string root, JsonlCompression compression = JsonlCompression.None) =>
        new(JsonlPhysicalFileSystem.Instance, root, compression, new CatalogGenerationFormatAdapter());

    [Fact]
    public async Task CreateLeavesNoFilesystemFootprintUntilTheFirstAppend()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);

        var handle = await service.CreateAsync(Header());

        // 未物化 = 磁盘上什么都没有：没有目录、没有锁文件。会话只存在于本进程的表里。
        Assert.Empty(Directory.GetFileSystemEntries(root.Path));
        await handle.AppendAsync([TurnStart(0)]);
        var dir = JsonlPaths.SessionDir(root.Path, "/work", "s");
        Assert.True(Directory.Exists(dir));
        await handle.CloseAsync();
    }

    [Fact]
    public async Task ClosingACreatedHandleThatNeverMaterializedLeavesNothing()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var handle = await service.CreateAsync(Header());

        await handle.CloseAsync();

        // 从未物化的创建者什么都不留下——那个会话从来没有存在过。
        Assert.Empty(Directory.GetFileSystemEntries(root.Path));
        Assert.False(service.Tracker.HasPending(new SessionId("s")));
    }

    [Fact]
    public async Task CreateRejectsADuplicateIdThatIsStillPending()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        _ = await service.CreateAsync(Header());

        var failure = await Assert.ThrowsAsync<SessionAlreadyExistsException>(
            () => service.CreateAsync(Header()));

        // 创建撞 id 时"重复"本身就是判据（不是"已被占用"）。
        Assert.Equal("s", failure.SessionId.Value);
    }

    [Fact]
    public async Task CreateRejectsAnIdThatIsAlreadyOnDisk()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var created = await service.CreateAsync(Header());
        await created.AppendAsync([TurnStart(0)]);
        await created.CloseAsync();

        _ = await Assert.ThrowsAsync<SessionAlreadyExistsException>(() => service.CreateAsync(Header()));
    }

    [Fact]
    public async Task RoundTripsThroughTheSessionHandleSeam()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path, JsonlCompression.Zstd);

        var writer = await service.CreateAsync(Header());
        await writer.AppendAsync([TurnStart(0), TurnEnd(1)]);
        await writer.FlushAsync();
        await writer.CloseAsync();

        var reader = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        var read = await reader.ReadAsync();
        Assert.Equal([0L, 1L], read.Events.Select(@event => @event.Seq.Value));
        await reader.CloseAsync();

        // 再以写打开并追加一条：写句柄的光标必须接在已存储末尾之后。
        var appended = await service.OpenAsync(new SessionId("s"), SessionAccess.Write);
        await appended.AppendAsync([TurnStart(2, turn: 2)]);
        await appended.CloseAsync();

        var again = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        Assert.Equal([0L, 1L, 2L], (await again.ReadAsync()).Events.Select(@event => @event.Seq.Value));
        await again.CloseAsync();
    }

    [Fact]
    public async Task ReadsAreAllowedWhileAnotherHandleOwnsTheWrite()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var writer = await service.CreateAsync(Header());
        await writer.AppendAsync([TurnStart(0)]);

        var reader = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        Assert.Single((await reader.ReadAsync()).Events);
        await reader.CloseAsync();

        // 但第二个写者必须被拒：读从不碰所有权，写永远是独占的。
        _ = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
            () => service.OpenAsync(new SessionId("s"), SessionAccess.Write));
        await writer.CloseAsync();
    }

    [Fact]
    public async Task OpenRejectsAnIdThatIsNotOnDisk()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);

        _ = await Assert.ThrowsAsync<SessionPersistenceNotFoundException>(
            () => service.OpenAsync(new SessionId("gone"), SessionAccess.Read));
        _ = await Assert.ThrowsAsync<SessionPersistenceNotFoundException>(
            () => service.OpenAsync(new SessionId("gone"), SessionAccess.Write));
    }

    [Fact]
    public async Task AWriteOpenFailingOnTheLeaseStillReleasesTheInProcessClaim()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var writer = await service.CreateAsync(Header());
        await writer.AppendAsync([TurnStart(0)]);
        await writer.CloseAsync();

        // 另一个"进程"（这里是同进程的第二个锁持有者）先占住内核锁。
        var dir = JsonlPaths.SessionDir(root.Path, "/work", "s");
        var foreign = await JsonlWriteLease.AcquireAsync(dir, new SessionId("s"));
        _ = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
            () => service.OpenAsync(new SessionId("s"), SessionAccess.Write));

        // 锁一放，写打开必须立刻能做——这证明那次失败**没有**留下进程内的占位。
        await foreign.ReleaseAsync();
        var reopened = await service.OpenAsync(new SessionId("s"), SessionAccess.Write);
        await reopened.CloseAsync();
    }

    [Fact]
    public async Task FlushAllDrainsEveryActiveHandle()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var first = await service.CreateAsync(Header("a"));
        var second = await service.CreateAsync(Header("b"));
        await first.FlushAsync();
        await second.FlushAsync();
        first.EnqueueLive(TurnStart(0), _ => { });
        second.EnqueueLive(TurnStart(0), _ => { });

        await service.FlushAllAsync();

        // 服务级屏障把每个活着的写句柄都排空了，不只是最后创建的那个。
        Assert.True(File.Exists(JsonlPaths.LogPath(root.Path, "/work", "a", JsonlCompression.None)));
        Assert.True(File.Exists(JsonlPaths.LogPath(root.Path, "/work", "b", JsonlCompression.None)));
        await first.CloseAsync();
        await second.CloseAsync();
    }

    [Fact]
    public async Task CloseAllClosesEveryOpenHandle()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var first = await service.CreateAsync(Header("a"));
        var second = await service.CreateAsync(Header("b"));
        await first.FlushAsync();
        await second.FlushAsync();

        await service.CloseAllAsync();

        Assert.True(first.IsClosed);
        Assert.True(second.IsClosed);
        Assert.Empty(service.Tracker.OpenHandles);
    }

    [Fact]
    public async Task ATornTailIsServedAsTheCommittedPrefixAndRepairedByTheNextAppend()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path, JsonlCompression.Zstd);
        var writer = await service.CreateAsync(Header());
        await writer.AppendAsync([TurnStart(0)]);
        await writer.CloseAsync();

        // 追加一帧再截掉尾巴，模拟"写到一半崩了"。
        var logPath = JsonlPaths.LogPath(root.Path, "/work", "s", JsonlCompression.Zstd);
        var tail = JsonlZstdCodec.CompressFrame(
            "{\"type\":\"turn/end\",\"seq\":1,\"time\":2,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}\n");
        var full = await File.ReadAllBytesAsync(logPath);
        var torn = new byte[full.Length + tail.Length - 3];
        full.CopyTo(torn, 0);
        tail.AsSpan(0, tail.Length - 3).CopyTo(torn.AsSpan(full.Length));
        await File.WriteAllBytesAsync(logPath, torn);

        var reader = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        var served = await reader.ReadAsync();
        await reader.CloseAsync();
        // 读侧照常交付：撕裂不是损坏。
        Assert.NotEmpty(served.Events);

        // 写打开会把截断点与恢复尾巴接进句柄状态，下一次追加先修再写。
        var writer2 = await service.OpenAsync(new SessionId("s"), SessionAccess.Write);
        await writer2.AppendAsync([TurnStart(2, turn: 2)]);
        await writer2.CloseAsync();

        var verify = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        var events = (await verify.ReadAsync()).Events;
        await verify.CloseAsync();
        Assert.Null(await ReadTornAsync(logPath));
        Assert.Equal([0L, 1L, 2L], events.Select(@event => @event.Seq.Value));
    }

    /// <summary>问一句"这份产物现在还有撕裂尾巴吗"。</summary>
    /// <param name="path">产物路径。</param>
    /// <returns>撕裂点；完整时为 <see langword="null"/>。</returns>
    private static async Task<long?> ReadTornAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        return JsonlZstdFrames.Scan(bytes, maxFrames: 0).TornStart;
    }
}
