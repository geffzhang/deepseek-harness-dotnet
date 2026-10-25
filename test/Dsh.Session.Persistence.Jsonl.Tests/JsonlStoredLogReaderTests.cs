namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 读侧（上游 <c>index.ts</c> 的 <c>readStoredLog</c> / <c>decodeStoredLog</c> /
/// <c>readZstdPrefix</c> / <c>resolveCurrentLog</c> / 根编码检查）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是第一次能"写完再读回来"。</b> 写侧三件（追加 / 发现 / 物化）已就位，
/// 所以这里的用例用**本仓自己的写出方**造产物，而不是手写夹具——手写的夹具会掩盖
/// "写出去的和读回来的是不是同一份"这个最要紧的问题。
/// </para>
/// <para>
/// 上游对应 <c>jsonl.spec.ts</c> 的 immutable-generations 组与 durability 组：
/// `round-trip is byte-identical including nested Assistant stream records`、
/// `a torn crash tail is served as the committed prefix and repaired only by the write path`、
/// `a handle read retries once when the file revision changes during the read`、
/// `refuses a well-shaped newer-version header at read open with the upgrade direction`。
/// </para>
/// </remarks>
public sealed class JsonlStoredLogReaderTests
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

    private static (JsonlStoredLogReader Reader, JsonlAppendPath Append, JsonlMaterializer Materializer) Build(
        string root,
        JsonlCompression compression)
    {
        var files = JsonlPhysicalFileSystem.Instance;
        var append = new JsonlAppendPath(new CatalogGenerationFormatAdapter(), files, root, compression);
        var discovery = new JsonlDiscovery(files, root, compression);
        var materializer = new JsonlMaterializer(append, discovery, files, root, compression);
        var reader = new JsonlStoredLogReader(files, discovery, root, compression);
        return (reader, append, materializer);
    }

    [Fact]
    public async Task RoundTripsAMaterializedAndExtendedLog()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, append, materializer) = Build(root.Path, JsonlCompression.None);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0), TurnEnd(1)]);
        await append.AppendLinesAsync(header, [TurnStart(2, turn: 2)]);

        var stored = await reader.ReadStoredLogAsync(append.LogPathFor(header), header.Id);

        Assert.Equal([0L, 1L, 2L], stored.Events.Select(@event => @event.Seq.Value));
        Assert.Null(stored.TornTruncateTo);
        Assert.Empty(stored.RecoveredTail);
        Assert.Equal("s", stored.Meta.Id.Value);
        Assert.Equal("/work", stored.Meta.Cwd);
    }

    [Fact]
    public async Task RoundTripsAZstdLogAcrossIndependentFrames()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, append, materializer) = Build(root.Path, JsonlCompression.Zstd);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]);
        await append.AppendLinesAsync(header, [TurnEnd(1)]);
        await append.AppendLinesAsync(header, [TurnStart(2, turn: 2)]);

        var stored = await reader.ReadStoredLogAsync(append.LogPathFor(header), header.Id);

        // 三帧拼成一份日志：每批一帧，读回来必须是同一串序号。
        Assert.Equal([0L, 1L, 2L], stored.Events.Select(@event => @event.Seq.Value));
        Assert.Null(stored.TornTruncateTo);
    }

    [Fact]
    public async Task AcceptsAnEmptySessionAndReportsAnEmptyEventList()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, append, materializer) = Build(root.Path, JsonlCompression.None);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, []);

        var stored = await reader.ReadStoredLogAsync(append.LogPathFor(header), header.Id);

        Assert.Empty(stored.Events);
        Assert.Null(stored.TornTruncateTo);
    }

    [Fact]
    public async Task RejectsAForeignHeaderIdAsCorruption()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, append, materializer) = Build(root.Path, JsonlCompression.None);
        var header = Header("stored");

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, []);

        var failure = await Assert.ThrowsAsync<SessionPersistenceCorruptionException>(
            () => reader.ReadStoredLogAsync(append.LogPathFor(header), new SessionId("requested")));

        Assert.Contains("does not match header id", failure.Message, StringComparison.Ordinal);
        Assert.Contains(append.LogPathFor(header), failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsACorruptBodyAsCorruptionNotAsUnsupported()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, append, materializer) = Build(root.Path, JsonlCompression.None);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]);
        // 坏行必须落在一条**已提交的** turn/end 之前才算损坏：落在回合边界之后的是
        // "没落定的尾巴"，读侧会当成撕裂尾巴容忍（见下一条用例）。
        await File.AppendAllTextAsync(
            append.LogPathFor(header),
            "{\"type\":\"this/row\",\"seq\":1,\"time\":2,\"data\":\"not json for the codec\",\"oops\": }\n"
            + "{\"type\":\"turn/end\",\"seq\":2,\"time\":3,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}\n");

        // 读不懂的字节是**损坏**，不是"去升级"：两者给用户的行动完全不同。
        var failure = await Assert.ThrowsAsync<SessionPersistenceCorruptionException>(
            () => reader.ReadStoredLogAsync(append.LogPathFor(header), header.Id));

        Assert.Contains("stored log is corrupt", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolvesTheCurrentGenerationPath()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, append, materializer) = Build(root.Path, JsonlCompression.None);
        var header = Header();

        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, []);

        Assert.Equal(append.LogPathFor(header), await reader.ResolveCurrentLogAsync(header.Id));
    }

    [Fact]
    public async Task ReturnsNullWhileOnlyAnOlderGenerationExists()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, _, _) = Build(root.Path, JsonlCompression.None);
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("s"));
        _ = Directory.CreateDirectory(dir);
        // 只写一份更旧的历史世代：读侧不负责发布后继，所以"当前世代"确实不存在。
        await File.WriteAllTextAsync(
            Path.Combine(dir, JsonlNaming.GenerationLogFilename(3, JsonlCompression.None)),
            "{\"type\":\"session\"}\n");

        Assert.Null(await reader.ResolveCurrentLogAsync(new SessionId("s")));
    }

    [Fact]
    public async Task RefusesANewerGenerationWithTheUpgradeDirection()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, _, _) = Build(root.Path, JsonlCompression.None);
        var dir = Path.Combine(root.Path, JsonlPaths.ProjectKey("/work"), JsonlPaths.EncodeSegment("s"));
        _ = Directory.CreateDirectory(dir);
        var future = Path.Combine(dir, JsonlNaming.GenerationLogFilename(5, JsonlCompression.None));
        await File.WriteAllTextAsync(future, "{\"type\":\"session\"}\n");

        var failure = await Assert.ThrowsAsync<SessionFormatUnsupportedException>(
            () => reader.ResolveCurrentLogAsync(new SessionId("s")));

        // 方向是契约：更新的一侧必须说"去升级"，而且要点名那份文件。
        Assert.Contains("upgrade the harness", failure.Message, StringComparison.Ordinal);
        Assert.Contains(future, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsARootThatHoldsTheOppositeEncoding()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, _, _) = Build(root.Path, JsonlCompression.None);
        var dir = Path.Combine(root.Path, "proj", "s");
        _ = Directory.CreateDirectory(dir);
        var foreign = Path.Combine(dir, JsonlNaming.GenerationLogFilename(4, JsonlCompression.Zstd));
        await File.WriteAllTextAsync(foreign, "zstd");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.EnsureRootEncodingAsync());

        Assert.Contains(foreign, failure.Message, StringComparison.Ordinal);
        Assert.Contains("configured for compression \"none\"", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsATornTailWithoutCallingItCorruption()
    {
        using var root = GenerationTempRoot.Create();
        var (reader, append, materializer) = Build(root.Path, JsonlCompression.Zstd);
        var header = Header();
        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]);
        var logPath = append.LogPathFor(header);

        // 造一次"追加写到一半就崩了"：最后一帧被截掉尾巴。
        var tail = JsonlZstdCodec.CompressFrame("{\"type\":\"turn/end\",\"seq\":1,\"time\":2,\"data\":{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}}\n");
        var full = await File.ReadAllBytesAsync(logPath);
        var bytes = new byte[full.Length + tail.Length - 3];
        full.CopyTo(bytes, 0);
        tail.AsSpan(0, tail.Length - 3).CopyTo(bytes.AsSpan(full.Length));
        await File.WriteAllBytesAsync(logPath, bytes);

        var stored = await reader.ReadStoredLogAsync(logPath, header.Id);

        // 撕裂**不是**损坏：可信到哪里、救回什么，两件事一起交出去；动手修不是读的事。
        Assert.NotNull(stored.TornTruncateTo);
        Assert.Equal(full.Length, stored.TornTruncateTo!.Value);
        // **救回来的事件同时也是"已发出的事件"**：字节虽然撕裂，但那几条记录是真的发出去了，
        // 所以它们进 Events；RecoveredTail 说的是"写路径必须把它们重写一遍"（因为物理字节不可信）。
        Assert.Equal([0L, 1L], stored.Events.Select(@event => @event.Seq.Value));
        Assert.Equal([1L], stored.RecoveredTail.Select(@event => @event.Seq.Value));
    }
}
