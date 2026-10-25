namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>发布阶段拒绝移动（模拟"独占改名失败"）。</summary>
internal sealed class FailingPublishFileSystem : JsonlPhysicalFileSystem
{
    /// <summary>要抛的失败。</summary>
    public Exception? LinkFailure { get; init; }

    /// <inheritdoc />
    public override Task LinkAsync(string existingPath, string newPath) =>
        LinkFailure is null ? base.LinkAsync(existingPath, newPath) : Task.FromException(LinkFailure);
}

/// <summary>
/// 物化与发布（上游 <c>index.ts</c> 的 <c>materialize</c> / <c>materializePosix</c> /
/// <c>materializeWin32</c> / <c>rejectExistingLog</c> / <c>writeSyncedTempFile</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这条路的错误全部发生在"第一次写"那一刻，而那一刻之后磁盘上必须要么什么都没有、
/// 要么是一份完整可读的日志。</b> 半成品（暂存文件留着、目标建了一半）比失败更糟：
/// 下一次打开会把它当成一份真日志。
/// </para>
/// <para>
/// 上游对应 <c>jsonl.spec.ts</c> 的 durability 组（`lazy materialization: create() writes no
/// file until the first append`、`flush materializes an explicitly durable empty session without
/// an event row`）与 edge-cases 组（`create rejects an id already on disk…`）。这里把判据下沉到
/// 物化器本身：句柄与 tracker 不参与。
/// </para>
/// </remarks>
public sealed class JsonlMaterializerTests
{
    private static SessionHeader Header(string id = "s") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = "/work",
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq) => new(1) { Seq = new SessionSeq(seq), Time = 1 };

    private static TurnEndEvent TurnEnd(long seq) =>
        new(1, new CompletedTurnEnd()) { Seq = new SessionSeq(seq), Time = 2 };

    private static (JsonlMaterializer Materializer, JsonlAppendPath Append) Build(
        string root,
        JsonlCompression compression = JsonlCompression.None,
        IJsonlGenerationFileSystem? files = null)
    {
        var fileSystem = files ?? JsonlPhysicalFileSystem.Instance;
        var append = new JsonlAppendPath(new CatalogGenerationFormatAdapter(), fileSystem, root, compression);
        var discovery = new JsonlDiscovery(fileSystem, root, compression);
        return (new JsonlMaterializer(append, discovery, fileSystem, root, compression), append);
    }

    [Fact]
    public async Task PublishesTheHeaderAndFirstBatchAsTwoSeparateFrames()
    {
        using var root = GenerationTempRoot.Create();
        var (materializer, append) = Build(root.Path, JsonlCompression.Zstd);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0), TurnEnd(1)]);

        var bytes = await File.ReadAllBytesAsync(append.LogPathFor(header));
        var frames = JsonlZstdFrames.Scan(bytes, maxFrames: 0);
        // 两帧，不是一帧：读路径靠"第一帧恰好是一条头行"把头和正文分开解码。
        Assert.Equal(2, frames.Frames.Count);
        Assert.Null(frames.TornStart);
        var headerText = System.Text.Encoding.UTF8.GetString(
            JsonlZstdCodec.DecompressFrame(Content(bytes, frames.Frames[0])));
        Assert.Single(headerText.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        var bodyText = System.Text.Encoding.UTF8.GetString(
            JsonlZstdCodec.DecompressFrame(Content(bytes, frames.Frames[1])));
        Assert.Equal(2, bodyText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task CreatesTheProjectAndSessionDirectoriesAndLeavesOnlyTheLog()
    {
        using var root = GenerationTempRoot.Create();
        var (materializer, append) = Build(root.Path);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]);

        var logPath = append.LogPathFor(header);
        Assert.True(File.Exists(logPath));
        // 名字必须是**当前世代**那一个（写入方与读取方各写一遍版本号就会写出一个读不回来的名字）。
        Assert.Equal(
            JsonlNaming.GenerationLogFilename(SessionFormats.Version, JsonlCompression.None),
            Path.GetFileName(logPath));
        // 暂存文件不许留在目录里：留下来的话下一次"目录里有什么"的检查会看见它。
        var only = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(logPath)!));
        Assert.Equal(logPath, only);
    }

    [Fact]
    public async Task PublishesAnExplicitlyFlushedEmptySessionWithOnlyTheHeader()
    {
        using var root = GenerationTempRoot.Create();
        var (materializer, append) = Build(root.Path, JsonlCompression.Zstd);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, []);

        var bytes = await File.ReadAllBytesAsync(append.LogPathFor(header));
        var frames = JsonlZstdFrames.Scan(bytes, maxFrames: 0);
        // 空会话也是一个**独立可解的头帧**：没有它，读侧会认为这份文件不是日志。
        Assert.Single(frames.Frames);
    }

    [Fact]
    public async Task RefusesToPublishOverAnExistingGeneration()
    {
        using var root = GenerationTempRoot.Create();
        var (materializer, append) = Build(root.Path);
        var header = Header();
        var logPath = append.LogPathFor(header);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        await File.WriteAllTextAsync(logPath, "existing\n");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]));

        // 已经有一代时正确动作是**打开它**，不是覆盖它——覆盖等于把别人写过的事件全丢掉。
        Assert.Contains("a log already exists on disk", failure.Message, StringComparison.Ordinal);
        Assert.Equal("existing\n", await File.ReadAllTextAsync(logPath));
    }

    [Fact]
    public async Task RefusesAnOppositeEncodingArtifactBeforePublishing()
    {
        using var root = GenerationTempRoot.Create();
        var (materializer, append) = Build(root.Path, JsonlCompression.None);
        var header = Header();
        var dir = Path.GetDirectoryName(append.LogPathFor(header))!;
        _ = Directory.CreateDirectory(dir);
        var foreign = Path.Combine(dir, JsonlNaming.GenerationLogFilename(3, JsonlCompression.Zstd));
        await File.WriteAllTextAsync(foreign, "zstd");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]));

        Assert.Contains(foreign, failure.Message, StringComparison.Ordinal);
        // 拒绝必须在写之前：磁盘上不能出现一份没人认领的当前世代产物。
        Assert.False(File.Exists(append.LogPathFor(header)));
        // ⚠️ 这条用例**分不清**是两处检查里的哪一处拒的：物化器在开头拒绝一次，
        // `RejectExistingLog` 里的解析器也会拒绝一次（它同样会抛反向编码）。
        // 把开头那次去掉，这条仍然绿——试过。所以它是**行为**的判据，不是"顺序"的判据；
        // 顺序那半（别先建目录再拒绝）在反向产物必然位于会话目录内时不可观察，
        // 见 `05-roadmap.md` §46 三。
    }

    [Fact]
    public async Task RemovesTheStagingFileWhenPublicationFails()
    {
        using var root = GenerationTempRoot.Create();
        var refused = new IOException("move refused");
        var failing = new FailingPublishFileSystem { LinkFailure = refused };
        var (materializer, append) = Build(root.Path, files: failing);
        var header = Header();

        var failure = await Assert.ThrowsAsync<IOException>(
            () => materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]));

        Assert.Same(refused, failure);
        // 失败之后目录里什么都不该剩：半成品会被下一次打开当成一份真日志。
        var dir = Path.GetDirectoryName(append.LogPathFor(header))!;
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public async Task MaterializesUnderTheProjectDirectoryDerivedFromTheCwd()
    {
        using var root = GenerationTempRoot.Create();
        var (materializer, append) = Build(root.Path);
        var header = Header() with { Cwd = "/work/alpha" };

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, []);

        var logPath = append.LogPathFor(header);
        Assert.Equal(
            JsonlPaths.ProjectKey("/work/alpha"),
            Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(logPath)!)!));
        Assert.Equal("s", Path.GetFileName(Path.GetDirectoryName(logPath)!));
    }

    private static ReadOnlySpan<byte> Content(byte[] bytes, JsonlZstdFrameRange frame) =>
        bytes.AsSpan(frame.Start, frame.End - frame.Start);
}
