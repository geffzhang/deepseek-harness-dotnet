namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// `stat` 与它的读头路径（上游 <c>index.ts</c> 的 <c>stat</c> / <c>readGenerationHeader</c> /
/// <c>currentHeader</c> / <c>historicalCorpusRevision</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>`stat` 只读头一行，绝不读正文。</b> 这条判据的观测面不是"快了多少"，而是
/// "一份正文坏掉的历史日志仍然能被列出来"——把事件解码塞进 `stat`，
/// 症状就是"某个会话损坏之后，连它是否存在都查不出来了"。
/// </para>
/// <para>
/// 上游对应 <c>jsonl.spec.ts</c> 的 `reports format metadata from the highest physical generation
/// without body reads`、`refuses a well-shaped newer-version header…`、
/// `refuses a selected generation whose filename and header versions disagree`。
/// </para>
/// </remarks>
public sealed class JsonlStatTests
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

    /// <summary>直接把一份原始头行放进会话目录（模拟历史世代或外来产物）。</summary>
    private static async Task<string> SeedRawAsync(string root, int version, string content, string id = "s")
    {
        var dir = Path.Combine(root, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment(id));
        _ = Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, JsonlNaming.GenerationLogFilename(version, JsonlCompression.None));
        await File.WriteAllTextAsync(path, content);
        return path;
    }

    [Fact]
    public async Task ReportsAbsentForAnUnknownId()
    {
        using var root = GenerationTempRoot.Create();

        Assert.Null(await Service(root.Path).StatAsync(new SessionId("gone")));
    }

    [Fact]
    public async Task ReportsAPendingSessionWithoutTouchingTheDisk()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var handle = await service.CreateAsync(Header());

        var snapshot = await service.StatAsync(new SessionId("s"));

        Assert.NotNull(snapshot);
        Assert.Equal("s", snapshot.Header.Id.Value);
        // 未物化：没有物理产物，所以没有 SizeBytes，也没有格式分类。
        Assert.Null(snapshot.SizeBytes);
        Assert.Null(snapshot.FormatStatus);
        Assert.Empty(Directory.GetFileSystemEntries(root.Path));
        await handle.CloseAsync();
    }

    [Fact]
    public async Task CarriesThePhysicalSizeAndTheCurrentFormatStatus()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var handle = await service.CreateAsync(Header());
        await handle.AppendAsync([TurnStart(0)]);
        await handle.CloseAsync();
        var logPath = JsonlPaths.LogPath(root.Path, "/work", "s", JsonlCompression.None);

        var snapshot = await service.StatAsync(new SessionId("s"));

        Assert.NotNull(snapshot);
        Assert.Equal(SessionPersistenceFormatStatus.Current, snapshot.FormatStatus);
        Assert.Equal(new FileInfo(logPath).Length, snapshot.SizeBytes);
    }

    [Fact]
    public async Task ReadsOnlyTheHeaderSoACorruptBodyStillStats()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        var handle = await service.CreateAsync(Header());
        await handle.AppendAsync([TurnStart(0)]);
        await handle.CloseAsync();
        // 正文坏掉（但头还在）：`stat` 不该因此说不出这个会话存在。
        await File.AppendAllTextAsync(
            JsonlPaths.LogPath(root.Path, "/work", "s", JsonlCompression.None),
            "{not json}\n");

        var snapshot = await service.StatAsync(new SessionId("s"));

        Assert.NotNull(snapshot);
        Assert.Equal(SessionPersistenceFormatStatus.Current, snapshot.FormatStatus);
    }

    [Fact]
    public async Task ReportsNoSnapshotForAMalformedHeaderLine()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedRawAsync(root.Path, 4, "not json at all\n");

        // 头都读不出来 = 这份产物在这个意义上"没有可用的头"，不是"版本不支持"。
        Assert.Null(await Service(root.Path).StatAsync(new SessionId("s")));
    }

    [Fact]
    public async Task RefusesANewerHeaderWithTheUpgradeDirection()
    {
        using var root = GenerationTempRoot.Create();
        var future = await SeedRawAsync(root.Path, 5, "{\"type\":\"session\",\"version\":5,\"id\":\"s\",\"createdAt\":1,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0}\n");

        var failure = await Assert.ThrowsAsync<SessionFormatUnsupportedException>(
            () => Service(root.Path).StatAsync(new SessionId("s")));

        Assert.Contains("upgrade the harness", failure.Message, StringComparison.Ordinal);
        Assert.Contains(future, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesAFilenameVersionThatDisagreesWithTheHeader()
    {
        using var root = GenerationTempRoot.Create();
        // 文件名说 v3，头里说 v4：按文件名选世代这套判据在这一刻失效了，必须拒。
        _ = await SeedRawAsync(
            root.Path,
            3,
            "{\"type\":\"session\",\"version\":4,\"id\":\"s\",\"createdAt\":1,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0}\n");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service(root.Path).StatAsync(new SessionId("s")));

        Assert.Contains("filename identifies v3", failure.Message, StringComparison.Ordinal);
        Assert.Contains("header identifies v4", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesARetiredHeaderField()
    {
        using var root = GenerationTempRoot.Create();
        _ = await SeedRawAsync(
            root.Path,
            4,
            "{\"type\":\"session\",\"version\":4,\"id\":\"s\",\"createdAt\":1,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0,\"sandboxMode\":\"x\"}\n");

        // 退役字段是**政策**拒绝：它得说"去换一份"，而不是被当成坏数据吞掉。
        _ = await Assert.ThrowsAsync<Dsh.Session.Format.SessionFormatException>(
            () => Service(root.Path).StatAsync(new SessionId("s")));
    }

    [Fact]
    public async Task ReportsMigrationRequiredForAnOlderGenerationAndFoldsTheCorpusIntoTheRevision()
    {
        using var root = GenerationTempRoot.Create();
        var service = Service(root.Path);
        _ = await SeedRawAsync(root.Path, 3, "{\"type\":\"session\",\"version\":3,\"id\":\"s\",\"createdAt\":1,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0}\n");
        // 另一个会话的历史世代也在语料里。
        _ = await SeedRawAsync(root.Path, 3, "{\"type\":\"session\",\"version\":3,\"id\":\"other\",\"createdAt\":1,\"cwd\":\"/work\",\"isSeeded\":false,\"delegationDepth\":0}\n", "other");

        var first = await service.StatAsync(new SessionId("s"));

        Assert.NotNull(first);
        Assert.Equal(SessionPersistenceFormatStatus.MigrationRequired, first.FormatStatus);
        // 语料变了 → 修订必须变：打开历史世代可能在任何一份保留源上迁移。
        // 注意"语料"指的是每个会话目录里**被选中的那一代**——给 other 再加一份更旧的
        // v2 并不改变它的选中世代（仍是 v3），所以不构成语料变化；要改的是那份被选中的文件。
        var otherSelected = Path.Combine(
            root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("other"),
            JsonlNaming.GenerationLogFilename(3, JsonlCompression.None));
        await File.AppendAllTextAsync(otherSelected, "\n");
        var second = await service.StatAsync(new SessionId("s"));

        Assert.NotNull(second);
        Assert.NotEqual(first.Revision, second.Revision);
    }
}
