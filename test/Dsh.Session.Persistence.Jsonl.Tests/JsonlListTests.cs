namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// `list`（上游 <c>index.ts</c> 的 <c>list</c> / <c>listArtifacts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>`list` 的判据是"有没有空窗"与"一份坏产物会不会毁掉整张表"。</b> 前者是
/// "刚建出来的会话能不能立刻列到"（待物化表要在扫盘之前快照）；后者是
/// "一份读不懂的产物只该自己消失，不该让别人也列不出来"。
/// </para>
/// <para>
/// 上游对应 <c>jsonl.spec.ts</c> 的 `list discovers sessions across multiple project
/// directories`、`lists a pending id once when an artifact for the same id appears beneath it`、
/// `list skips empty and non-header session logs (metadata-only read)`、
/// `open and list reject one id materialized in multiple project directories`。
/// </para>
/// </remarks>
public sealed class JsonlListTests
{
    private static SessionHeader Header(string id = "s", string cwd = "/work") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = cwd,
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq) => new(1) { Seq = new SessionSeq(seq), Time = 1 };

    private static JsonlSessionService Service(string root, JsonlCompression compression = JsonlCompression.None) =>
        new(JsonlPhysicalFileSystem.Instance, root, compression, new CatalogGenerationFormatAdapter());

    private static Task<string> SeedRawAsync(string root, int version, string id, string cwd = "/work")
    {
        var dir = Path.Combine(root, JsonlPaths.ProjectKey(cwd), JsonlPaths.EncodeSegment(id));
        _ = Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, JsonlNaming.GenerationLogFilename(version, JsonlCompression.None));
        return File.WriteAllTextAsync(
                path,
                $"{{\"type\":\"session\",\"version\":{version},\"id\":\"{id}\",\"createdAt\":1,\"cwd\":\"{cwd}\",\"isSeeded\":false,\"delegationDepth\":0}}\n")
            .ContinueWith(_ => path, TaskScheduler.Default);
    }

    [Fact]
    public async Task ListsNothingWhenTheRootIsAbsent()
    {
        using var root = GenerationTempRoot.Create();

        // 根目录还没建是正常状态：还没有任何会话物化过。
        Assert.Empty(await Service(Path.Combine(root.Path, "not-yet")).ListAsync());
    }

    [Fact]
    public async Task ListsACreatedSessionBeforeItMaterializes()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var handle = await service.CreateAsync(Header());

        var listed = await service.ListAsync();

        var snapshot = Assert.Single(listed);
        Assert.Equal("s", snapshot.Header.Id.Value);
        // 待物化：没有物理产物，所以既没有大小也没有格式分类。
        Assert.Null(snapshot.SizeBytes);
        Assert.Null(snapshot.FormatStatus);
        await handle.CloseAsync();
    }

    [Fact]
    public async Task ListsAMaterializedSessionWithItsPhysicalSize()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var handle = await service.CreateAsync(Header());
        await handle.AppendAsync([TurnStart(0)]);
        await handle.CloseAsync();
        var logPath = JsonlPaths.LogPath(root.Path, "/work", "s", JsonlCompression.None);

        var snapshot = Assert.Single(await service.ListAsync());

        Assert.Equal(SessionPersistenceFormatStatus.Current, snapshot.FormatStatus);
        Assert.Equal(new FileInfo(logPath).Length, snapshot.SizeBytes);
    }

    [Fact]
    public async Task ListsAPendingIdOnlyOnceWhenAnArtifactForItAppearsBeneathIt()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var handle = await service.CreateAsync(Header());
        // 把"第一次追加正好落在扫描中间"这个竞态**确定性地**摆出来：
        // 待物化条目还在，而产物已经躺在磁盘上了。
        _ = await SeedRawAsync(root.Path, SessionFormats.Version, "s");

        var listed = await service.ListAsync();

        // 同一个会话只能出现一次：否则上层会看到两个"同一个 id"的会话。
        Assert.Single(listed);
        await handle.CloseAsync();
    }

    [Fact]
    public async Task DiscoversSessionsAcrossMultipleProjectDirectories()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var first = await service.CreateAsync(Header("a", "/work/alpha"));
        var second = await service.CreateAsync(Header("b", "/work/beta"));
        await first.AppendAsync([TurnStart(0)]);
        await second.AppendAsync([TurnStart(0)]);
        await first.CloseAsync();
        await second.CloseAsync();

        var listed = await service.ListAsync();

        Assert.Equal(["a", "b"], listed.Select(snapshot => snapshot.Header.Id.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SkipsACorruptArtifactInsteadOfFailingTheWholeListing()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var good = await service.CreateAsync(Header("good"));
        await good.AppendAsync([TurnStart(0)]);
        await good.CloseAsync();
        // 一份头连 JSON 都不是的产物：它自己消失，但别人照旧列得出来。
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("broken"));
        _ = Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(
            Path.Combine(dir, JsonlNaming.GenerationLogFilename(SessionFormats.Version, JsonlCompression.None)),
            "not json at all\n");

        var listed = await service.ListAsync();

        var only = Assert.Single(listed);
        Assert.Equal("good", only.Header.Id.Value);
    }

    [Fact]
    public async Task RejectsOneIdMaterializedInTwoProjectDirectories()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedRawAsync(root.Path, SessionFormats.Version, "dup", "/work/alpha");
        _ = await SeedRawAsync(root.Path, SessionFormats.Version, "dup", "/work/beta");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Service(root.Path).ListAsync());

        // 同一个 id 落在两个项目里："列哪一份"没有正确答案，随便列一份会让上层以为只存在一个。
        Assert.Contains("appears in multiple project directories", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsMigrationRequiredForAHistoricalArtifact()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedRawAsync(root.Path, 3, "old");

        var snapshot = Assert.Single(await Service(root.Path).ListAsync());

        Assert.Equal("old", snapshot.Header.Id.Value);
        Assert.Equal(SessionPersistenceFormatStatus.MigrationRequired, snapshot.FormatStatus);
        // 历史世代的身份折了语料指纹，所以它一定比"只有文件修订"更长。
        Assert.NotNull(snapshot.SizeBytes);
    }

    [Fact]
    public async Task SkipsAnUnreadableFutureArtifactInsteadOfFailingTheListing()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var good = await service.CreateAsync(Header("good"));
        await good.AppendAsync([TurnStart(0)]);
        await good.CloseAsync();
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("future"));
        _ = Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(
            Path.Combine(dir, JsonlNaming.GenerationLogFilename(5, JsonlCompression.None)),
            "{\"type\":\"session\",\"version\":5,\"id\":\"future\",\"createdAt\":1,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0}\n");

        var listed = await Service(root.Path).ListAsync();

        // 列表是"这个根目录里有什么"；"那一份去升级"由**打开**它的人承担，不该毁掉整张表。
        var only = Assert.Single(listed);
        Assert.Equal("good", only.Header.Id.Value);
    }
}
