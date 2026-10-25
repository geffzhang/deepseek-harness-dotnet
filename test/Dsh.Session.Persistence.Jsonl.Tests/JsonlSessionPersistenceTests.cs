namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 把后端挂成 <c>sessionPersistence</c> 服务（上游 <c>JsonlSessionPersistence</c> 的注册语义）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层的判据只有两条：注册上了、以及经由抽象服务走得通。</b> 后者重要，因为
/// 上层的 `SessionStore` 只认识 <see cref="SessionPersistence"/>——如果实现只在具体类上
/// 对得齐，而抽象层有一处转发写错（比如 `flush` 转成"只刷一个句柄"），
/// 那么所有 367 条具体用例全绿、上层却拿到错的行为。
/// </para>
/// </remarks>
public sealed class JsonlSessionPersistenceTests
{
    private static SessionHeader Header(string id = "s", string cwd = "/work") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = cwd,
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq) => new(1) { Seq = new SessionSeq(seq), Time = 1 };

    [Fact]
    public void RegistersItselfAsTheSessionPersistenceService()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();

        var persistence = new JsonlSessionPersistence(
            ctx,
            new JsonlBackendConfig(root.Path),
            new CatalogGenerationFormatAdapter());

        // 基类的构造函数负责注册：消费者拿到的必须**就是**这一个实例。
        Assert.Same(persistence, ctx.Get<SessionPersistence>(SessionPersistence.ServiceName));
    }

    [Fact]
    public async Task RoundTripsThroughTheAbstractServiceSeam()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();
        _ = new JsonlSessionPersistence(
            ctx,
            new JsonlBackendConfig(root.Path),
            new CatalogGenerationFormatAdapter());
        var persistence = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;

        var writer = await persistence.CreateAsync(Header());
        await writer.AppendAsync([TurnStart(0)]);
        await writer.CloseAsync();

        var reader = await persistence.OpenAsync(new SessionId("s"), SessionAccess.Read);
        Assert.Equal([0L], (await reader.ReadAsync()).Events.Select(@event => @event.Seq.Value));
        await reader.CloseAsync();
    }

    [Fact]
    public async Task FlushIsTheServiceLevelBarrierForEveryHandle()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();
        var persistence = new JsonlSessionPersistence(
            ctx,
            new JsonlBackendConfig(root.Path),
            new CatalogGenerationFormatAdapter());

        // `ISessionHandle` 上没有 `EnqueueLive`（那是 JSONL 句柄自己的活写入口），
        // 所以句柄取自后端；但**被断言的 `FlushAsync` 走的是抽象服务**——那才是这一层的判据。
        var first = await persistence.Backend.Service.CreateAsync(Header("a"));
        var second = await persistence.Backend.Service.CreateAsync(Header("b"));
        var third = await persistence.Backend.Service.CreateAsync(Header("c"));
        await first.FlushAsync();
        await second.FlushAsync();
        await third.FlushAsync();
        first.EnqueueLive(TurnStart(0), _ => { });
        second.EnqueueLive(TurnStart(0), _ => { });
        third.EnqueueLive(TurnStart(0), _ => { });

        // 服务级屏障刷的是**全部**活句柄：只刷一个是最容易写错的那种转发。
        await persistence.FlushAsync();

        foreach (var id in new[] { "a", "b", "c" })
        {
            // **断言事件真的落盘，而不是"文件在"**：文件在 EnqueueLive 之前就已经物化过了，
            // 只查存在的话，"屏障什么都不做"也会绿（这条是变异抓出来的）。
            var reader = await persistence.OpenAsync(new SessionId(id), SessionAccess.Read);
            Assert.Equal([0L], (await reader.ReadAsync()).Events.Select(@event => @event.Seq.Value));
            await reader.CloseAsync();
        }

        await first.CloseAsync();
        await second.CloseAsync();
        await third.CloseAsync();
    }

    [Fact]
    public async Task StatAndListGoThroughTheAbstractService()
    {
        using var root = GenerationTempRoot.Create();
        var ctx = new Context();
        var persistence = new JsonlSessionPersistence(
            ctx,
            new JsonlBackendConfig(root.Path),
            new CatalogGenerationFormatAdapter());
        var writer = await persistence.CreateAsync(Header());
        await writer.AppendAsync([TurnStart(0)]);
        await writer.CloseAsync();

        var snapshot = await persistence.StatAsync(new SessionId("s"));
        Assert.NotNull(snapshot);
        Assert.Equal(SessionPersistenceFormatStatus.Current, snapshot.FormatStatus);

        var listed = Assert.Single(await persistence.ListAsync());
        Assert.Equal("s", listed.Header.Id.Value);
    }
}
