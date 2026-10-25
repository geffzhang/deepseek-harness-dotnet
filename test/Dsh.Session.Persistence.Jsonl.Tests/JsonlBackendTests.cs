namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 装机（上游 <c>index.ts</c> 的 <c>install(ctx)</c> / <c>apply</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层只有三件事：路由、屏障、拆除。</b> 判据都不在"事件有没有被处理"上——
/// 那是句柄的事——而在"**什么时候**有人拿到它"与"拆除之后还有没有人拿到它"上。
/// </para>
/// <para>
/// <b>拆除顺序是契约的一半：先摘监听、再关句柄。</b> 反过来会有一个窗口：句柄正在关，
/// 监听器还在把新事件塞进它的缓冲。上游靠"生成器 yield 顺序 + 逆序销毁"保证，
/// 本仓把四件事放进同一个 disposer 组（组内逆序）保证同一件事。
/// </para>
/// </remarks>
public sealed class JsonlBackendTests
{
    private static SessionHeader Header(string id = "s", string cwd = "/work") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = cwd,
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq) => new(1) { Seq = new SessionSeq(seq), Time = 1 };

    /// <summary>建一个会话对象（走真的 <c>SessionStore</c>：事件实参就是它发的形状）。</summary>
    private static Session SessionOn(Context ctx, string id) =>
        new SessionStore(ctx).Create(ctx, new SessionId(id));

    private static JsonlBackend Backend(string root) =>
        JsonlBackend.Create(
            new JsonlBackendConfig(root, JsonlCompression.None),
            new CatalogGenerationFormatAdapter());

    [Fact]
    public async Task RoutesPublishedEventsIntoTheActiveWriteHandle()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();
        var backend = JsonlBackend.Apply(ctx, new JsonlBackendConfig(root.Path), new CatalogGenerationFormatAdapter());
        var writer = await backend.Service.CreateAsync(Header());
        await writer.FlushAsync();

        // **断言"字节变多了"。** 句柄在路由之前就已经物化过，所以"文件存在"与"事件条数对"
        // 都能被"路由根本没跑"骗过去——这条路只有字节增长说得清。
        var logPath = JsonlPaths.LogPath(root.Path, "/work", "s", JsonlCompression.None);
        var before = new FileInfo(logPath).Length;
        var session = SessionOn(ctx, "s");

        // **真实形状**：`session/event` 带的是 `{Session, evt}`（`SessionStore` 就是这么发的）。
        // 曾经这里只认一条自造的记录类型，于是装配之后事件**静默地一条都没落盘**，
        // 而用例自己发的正是那条自造记录——全绿。
        ctx.Emit(SessionStore.EventEvent, session, TurnStart(0));
        // 屏障必须用 await 版派发：`Emit` 不管返回值，flush 里的错误会安静地消失。
        await ctx.ParallelAsync(SessionStore.FlushEvent, session);

        Assert.True(new FileInfo(logPath).Length > before);
        await writer.CloseAsync();
    }

    [Fact]
    public async Task IgnoresEventsForASessionWithoutAnActiveWriteHandle()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();
        var backend = JsonlBackend.Apply(ctx, new JsonlBackendConfig(root.Path), new CatalogGenerationFormatAdapter());

        var session = SessionOn(ctx, "nobody");
        // 没有写句柄时路由到"没有人"：不报错，也不落盘。
        ctx.Emit(SessionStore.EventEvent, session, TurnStart(0));
        await ctx.ParallelAsync(SessionStore.FlushEvent, session);

        Assert.Empty(await backend.Service.ListAsync());
    }

    [Fact]
    public async Task DisposalClosesEveryOpenHandleAndStopsRouting()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();
        var backend = JsonlBackend.Create(
            new JsonlBackendConfig(root.Path),
            new CatalogGenerationFormatAdapter());
        var install = backend.Install(ctx);
        var writer = await backend.Service.CreateAsync(Header());
        await writer.FlushAsync();

        // **必须 await**：`Dispose()` 只是启动拆除，关句柄本身是异步的。
        await install.DisposeAsync();

        // 拆除扫描把还开着的句柄关掉（close 自己排空路由缓冲）。
        Assert.True(writer.IsClosed);
        Assert.Empty(backend.Tracker.OpenHandles);
        // 监听器也已经摘掉：再发事件不该抛，也不该有人接。
        ctx.Emit(SessionStore.EventEvent, SessionOn(ctx, "s"), TurnStart(1));
        Assert.True(writer.IsClosed);
    }

    [Fact]
    public async Task DisposalIsIdempotent()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();
        var backend = JsonlBackend.Create(
            new JsonlBackendConfig(root.Path),
            new CatalogGenerationFormatAdapter());
        var install = backend.Install(ctx);
        var writer = await backend.Service.CreateAsync(Header());
        await writer.FlushAsync();

        await install.DisposeAsync();
        await install.DisposeAsync();

        // 第二次拆除不该把"已经关好的"再关一遍，也不该抛。
        Assert.True(writer.IsClosed);
        Assert.Empty(backend.Tracker.OpenHandles);
    }
}
