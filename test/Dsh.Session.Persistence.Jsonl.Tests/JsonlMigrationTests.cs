namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 历史世代的迁移准备（上游 <c>index.ts</c> 的 <c>requireStoredLog</c> 历史分支 +
/// <c>prepareStoredMigration</c> / <c>publishStoredMigration</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>核心判据是"读能吃不发布、写必须先发布"。</b> 读打开拿到的可以是准备好的历史世代
/// （磁盘上仍是旧世代）；写打开必须先把后继发布出去，否则写句柄会对着一个"已经不存在"的世代追加。
/// </para>
/// <para>
/// 上游对应 <c>jsonl.spec.ts</c> 的 `serves a migrated v0 read without publishing at the service
/// durability barrier`、`opens the migrated successor for append while retaining the historical
/// source`、`refuses a well-shaped newer-version header at read open with the upgrade direction`。
/// </para>
/// </remarks>
public sealed class JsonlMigrationTests
{
    private static SessionHeader Header(string id = "s", string cwd = "/work") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = cwd,
        IsSeeded = false,
    };

    private static JsonlSessionService Service(string root, JsonlCompression compression = JsonlCompression.None) =>
        new(JsonlPhysicalFileSystem.Instance, root, compression, new CatalogGenerationFormatAdapter());

    /// <summary>放一份 v3 的历史世代（两条事件）。</summary>
    private static async Task<string> SeedV3Async(string root, string id = "s")
    {
        var dir = Path.Combine(root, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment(id));
        _ = Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, JsonlNaming.GenerationLogFilename(3, JsonlCompression.None));
        await File.WriteAllTextAsync(
            path,
            "{\"type\":\"session\",\"version\":3,\"id\":\"" + id + "\",\"createdAt\":1700000000000,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0}\n"
            + "{\"type\":\"turn/start\",\"seq\":0,\"time\":1,\"data\":{\"turn\":1}}\n"
            + "{\"type\":\"turn/end\",\"seq\":1,\"time\":2,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}\n");
        return path;
    }

    [Fact]
    public async Task ReadsAHistoricalGenerationWithoutPublishingASuccessor()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedV3Async(root.Path);
        var service = Service(root.Path);

        var reader = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        var read = await reader.ReadAsync();
        await reader.CloseAsync();

        Assert.Equal([0L, 1L], read.Events.Select(@event => @event.Seq.Value));
        // **读不发布**：磁盘上仍然只有那一份 v3。
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("s"));
        var only = Assert.Single(Directory.GetFiles(dir));
        Assert.EndsWith(JsonlNaming.GenerationLogFilename(3, JsonlCompression.None), only, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PublishesTheSuccessorBeforeGrantingWriteAccess()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedV3Async(root.Path);
        var service = Service(root.Path);

        var writer = await service.OpenAsync(new SessionId("s"), SessionAccess.Write);

        // 授予写权时后继必须已经在磁盘上：否则这个句柄会对着一个"已经不存在"的世代追加。
        var current = JsonlPaths.LogPath(root.Path, "/work", "s", JsonlCompression.None);
        Assert.True(File.Exists(current));
        var appended = new TurnStartEvent(2) { Seq = new SessionSeq(2), Time = 3 };
        await writer.AppendAsync([appended]);
        await writer.CloseAsync();

        var reader = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        Assert.Equal([0L, 1L, 2L], (await reader.ReadAsync()).Events.Select(@event => @event.Seq.Value));
        await reader.CloseAsync();
        // 历史源**保留**（不删）：它是将来诊断"这一代从哪儿迁来的"唯一证据。
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("s"));
        Assert.Contains(dir, Directory.GetDirectories(root.Path, "*", SearchOption.AllDirectories));
        Assert.Equal(2, Directory.GetFiles(dir).Length);
    }

    [Fact]
    public async Task RefusesANewerGenerationWhenOpeningForWrite()
    {
        using var root = GenerationTempRoot.Create();
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("s"));
        _ = Directory.CreateDirectory(dir);
        var future = Path.Combine(dir, JsonlNaming.GenerationLogFilename(5, JsonlCompression.None));
        await File.WriteAllTextAsync(
            future,
            "{\"type\":\"session\",\"version\":5,\"id\":\"s\",\"createdAt\":1,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0}\n");
        var service = Service(root.Path);

        var failure = await Assert.ThrowsAsync<SessionFormatUnsupportedException>(
            () => service.OpenAsync(new SessionId("s"), SessionAccess.Write));

        Assert.Contains("upgrade the harness", failure.Message, StringComparison.Ordinal);
        Assert.Contains(future, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellingOneWaiterLeavesTheSharedWorkUsable()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedV3Async(root.Path);
        var service = Service(root.Path);
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        // 取消只影响这次等待：它不该掐掉共享的那份准备，也不该让槽位卡死。
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.OpenAsync(new SessionId("s"), SessionAccess.Read, aborted.Token));

        var reader = await service.OpenAsync(new SessionId("s"), SessionAccess.Read);
        Assert.Equal([0L, 1L], (await reader.ReadAsync()).Events.Select(@event => @event.Seq.Value));
        await reader.CloseAsync();
    }

    [Fact]
    public async Task ConcurrentReadersShareOnePreparation()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedV3Async(root.Path);
        var service = Service(root.Path);

        var both = await Task.WhenAll(
            service.OpenAsync(new SessionId("s"), SessionAccess.Read),
            service.OpenAsync(new SessionId("s"), SessionAccess.Read));
        foreach (var handle in both)
        {
            Assert.Equal([0L, 1L], (await handle.ReadAsync()).Events.Select(@event => @event.Seq.Value));
            await handle.CloseAsync();
        }

        // 两份都读得出来，而且谁都没有发布后继（读不发布）。
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("s"));
        Assert.Single(Directory.GetFiles(dir));
    }
}
