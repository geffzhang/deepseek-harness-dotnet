namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Cosmokit;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;

/// <summary>可以按次注入写入/截断失败的物理文件系统。</summary>
/// <remarks>
/// <para>
/// <b>回滚这条判据必须能确定性地触发。</b> 上游的 spec 用 mock 让 <c>writeFile</c> 抛；
/// 本仓让这个子类包一层句柄：先真写一半字节再抛，于是"文件里躺着半批、光标没动"这个
/// 危险状态是**真的**，而不是嘴上说的。
/// </para>
/// <para>
/// 故意只包 <c>a</c>（追加）这一个模式：回滚自己要走 <c>r+</c>，让回滚也用被注入的实现
/// 会把"回滚失败"和"追加失败"混成同一个开关。
/// </para>
/// </remarks>
internal sealed class FailingAppendFileSystem : JsonlPhysicalFileSystem
{
    /// <summary>下一个追加句柄在写入时抛什么。</summary>
    public Exception? WriteFailure { get; init; }

    /// <summary>下一个追加句柄在 flush 时抛什么（此时字节已经在文件里了）。</summary>
    public Exception? SyncFailure { get; init; }

    /// <summary>为真时回滚用的 <c>r+</c> 句柄拒绝截断。</summary>
    public bool TruncateFails { get; init; }

    /// <inheritdoc />
    public override async Task<IJsonlGenerationFileHandle> OpenAsync(string path, string flags, int? mode = null)
    {
        var inner = await base.OpenAsync(path, flags, mode).ConfigureAwait(false);
        if (flags == "a")
        {
            return new FailingHandle(inner, WriteFailure, SyncFailure);
        }

        if (flags == "r+" && TruncateFails)
        {
            return new FailingHandle(inner, null, null, truncateFails: true);
        }

        return inner;
    }

    private sealed class FailingHandle(
        IJsonlGenerationFileHandle inner,
        Exception? writeFailure,
        Exception? syncFailure,
        bool truncateFails = false) : IJsonlGenerationFileHandle
    {
        public async Task WriteAsync(ReadOnlyMemory<byte> bytes)
        {
            if (writeFailure is not null || syncFailure is not null)
            {
                // 先真写一半：回滚要面对的正是"文件里已有半批字节"这个状态。
                var half = bytes[..(bytes.Length / 2)];
                await inner.WriteAsync(half).ConfigureAwait(false);
                if (writeFailure is not null)
                {
                    throw writeFailure;
                }

                return;
            }

            await inner.WriteAsync(bytes).ConfigureAwait(false);
        }

        public Task SyncAsync() => syncFailure is not null ? Task.FromException(syncFailure) : inner.SyncAsync();

        public Task CloseAsync() => inner.CloseAsync();

        public Task<long> SizeAsync() => inner.SizeAsync();

        public Task TruncateAsync(long size) =>
            truncateFails
                ? Task.FromException(new IOException("truncate refused"))
                : inner.TruncateAsync(size);
    }
}

/// <summary>
/// 往已物化日志追加的那条路（上游 <c>index.ts</c> 的 <c>appendLines</c> / <c>repair</c> /
/// <c>encodeMaterialization</c> / <c>encodeEventBatch</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组的判据几乎全是"磁盘上的字节"。</b> 追加路径的每个错误都不会以异常形式
/// 出现在用户面前，而是变成"日志里有重复序号"或"日志比记忆里短"，所以断言必须落在
/// 文件内容与帧边界上，不能只断言"没抛"。
/// </para>
/// <para>
/// 上游对应的用例在 <c>jsonl.spec.ts</c> 的 durability 组：
/// <c>a failed appendLines truncates partial bytes so a retry has no seq gap</c>、
/// <c>reports both the append failure and a failed rollback</c>、
/// <c>a torn crash tail is served as the committed prefix and repaired only by the write path</c>。
/// 那几条走的是装配好的后端；这里把它们下沉到追加路径本身，句柄的光标不参与。
/// </para>
/// </remarks>
public sealed class JsonlAppendPathTests
{
    private static SessionHeader Header(string id = "s") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = "/work",
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq, long turn = 1) =>
        new(turn) { Seq = new SessionSeq(seq), Time = 1 };

    private static TurnEndEvent TurnEnd(long seq, long turn = 1) =>
        new(turn, new CompletedTurnEnd()) { Seq = new SessionSeq(seq), Time = 2 };

    private static JsonlAppendPath Path(GenerationTempRoot root, JsonlCompression compression = JsonlCompression.None) =>
        new(new CatalogGenerationFormatAdapter(), JsonlPhysicalFileSystem.Instance, root.Path, compression);

    /// <summary>建出会话目录并返回那份日志的路径（物化由测试自己摆）。</summary>
    private static async Task<string> SeedLogAsync(JsonlAppendPath path, SessionHeader header, byte[] content)
    {
        var logPath = path.LogPathFor(header);
        _ = Directory.CreateDirectory(System.IO.Path.GetDirectoryName(logPath)!);
        await File.WriteAllBytesAsync(logPath, content);
        return logPath;
    }

    [Fact]
    public async Task AppendsOneLinePerEventToARawLog()
    {
        using var root = GenerationTempRoot.Create();
        var path = Path(root);
        var header = Header();
        var seed = path.EncodeMaterialization(header, SessionLogOffset.Zero, []);
        var logPath = await SeedLogAsync(path, header, seed);

        await path.AppendLinesAsync(header, [TurnStart(0), TurnEnd(1)]);

        var text = await File.ReadAllTextAsync(logPath);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length); // 头 + 两条事件
        Assert.EndsWith("\n", text);
        Assert.Contains("\"turn/start\"", lines[1], StringComparison.Ordinal);
        Assert.Contains("\"turn/end\"", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppendsOneIndependentZstdFramePerBatch()
    {
        using var root = GenerationTempRoot.Create();
        var path = Path(root, JsonlCompression.Zstd);
        var header = Header();
        var seed = path.EncodeMaterialization(header, SessionLogOffset.Zero, [TurnStart(0)]);
        var logPath = await SeedLogAsync(path, header, seed);

        await path.AppendLinesAsync(header, [TurnEnd(1)]);

        // 三个帧：头、物化那批、追加那批。每批一帧是刻意——撕裂的判定粒度就是帧。
        var bytes = await File.ReadAllBytesAsync(logPath);
        var frames = JsonlZstdFrames.Scan(bytes, maxFrames: 0);
        Assert.Equal(3, frames.Frames.Count);
        Assert.Null(frames.TornStart);
        Assert.Equal(bytes.Length, frames.Frames[^1].End);
        Assert.Equal("\"turn/start\"", TypeOfFrame(bytes, frames.Frames[1]));
        Assert.Equal("\"turn/end\"", TypeOfFrame(bytes, frames.Frames[2]));
    }

    [Fact]
    public void KeepsTheHeaderAndBodyInSeparateFramesWhenMaterializing()
    {
        using var root = GenerationTempRoot.Create();
        var path = Path(root, JsonlCompression.Zstd);
        var header = Header();

        var content = path.EncodeMaterialization(header, SessionLogOffset.Zero, [TurnStart(0), TurnEnd(1)]);

        var frames = JsonlZstdFrames.Scan(content, maxFrames: 0);
        Assert.Equal(2, frames.Frames.Count);
        // 头必须**恰好**占一帧：读路径靠它把头和正文分开解码。
        var headerText = System.Text.Encoding.UTF8.GetString(JsonlZstdCodec.DecompressFrame(Frame(content, frames.Frames[0])));
        Assert.EndsWith("\n", headerText, StringComparison.Ordinal);
        Assert.Single(headerText.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("\"type\":\"session\"", headerText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppendsToTheSameCurrentGenerationFileThatMaterializationWrote()
    {
        using var root = GenerationTempRoot.Create();
        var path = Path(root, JsonlCompression.Zstd);
        var header = Header();
        var logPath = await SeedLogAsync(path, header, path.EncodeMaterialization(header, SessionLogOffset.Zero, []));
        var before = new FileInfo(logPath).Length;

        await path.AppendLinesAsync(header, [TurnStart(0)]);

        // 追加必须落在物化写的那一个文件上。落错名字的症状不是崩溃，而是
        // "写成功了、下次读到的还是旧的"——两个名字各自长得都像一份合法日志。
        var dir = System.IO.Path.GetDirectoryName(logPath)!;
        var file = Assert.Single(Directory.GetFiles(dir));
        Assert.Equal(logPath, file);
        Assert.EndsWith(".jsonl.zstd", file, StringComparison.Ordinal);
        Assert.True(new FileInfo(logPath).Length > before);
    }

    [Fact]
    public void ValidatesTheInheritedCutWithoutWritingItIntoTheHeaderLine()
    {
        using var root = GenerationTempRoot.Create();
        var path = Path(root);
        var seeded = Header() with { IsSeeded = true };

        var withCut = path.HeaderLine(seeded, new SessionLogOffset(7));
        var withoutCut = path.HeaderLine(seeded, SessionLogOffset.Zero);

        // **切点不进头行**（上游 encodeHeader 只拿它做校验，从来不写进 entries）。
        // 这一点反直觉，值得钉住：切点的真源是正文最后那条带标记的 session/end-seed，
        // 想从头行里找它的人会找错方向。两行一模一样就是这条事实的观测面。
        Assert.Equal(withoutCut, withCut);
        // 但校验是真的：未 seeded 的头带非零切点自相矛盾，必须当场拒。
        // 注意它**走不到** `HeaderLine` 那层——那里对非 seeded 一律传"缺席"（与上游同一写法），
        // 所以这条拒绝只能从头行自己的入口触发。
        _ = Assert.Throws<SessionFormatException>(
            () => JsonlHeaderLine.ToHeaderLine(Header(), Optional<long>.Of(7)));
    }

    [Fact]
    public async Task RollsBackPartialBytesSoARetryHasNoSeqGap()
    {
        using var root = GenerationTempRoot.Create();
        var header = Header();
        var seedPath = Path(root);
        var logPath = await SeedLogAsync(seedPath, header, seedPath.EncodeMaterialization(header, SessionLogOffset.Zero, []));
        var before = new FileInfo(logPath).Length;
        var refused = new IOException("disk refused mid-write");
        var path = new JsonlAppendPath(
            new CatalogGenerationFormatAdapter(),
            new FailingAppendFileSystem { WriteFailure = refused },
            root.Path,
            JsonlCompression.None);

        var failure = await Assert.ThrowsAsync<IOException>(() => path.AppendLinesAsync(header, [TurnStart(0), TurnEnd(1)]));

        // 抛出的是**同一个实例**（上游 `rejects.toBe(failure)`）。
        Assert.Same(refused, failure);
        // 关键判据：半批字节必须被截掉，否则重试会把同一序号再写一遍。
        Assert.Equal(before, new FileInfo(logPath).Length);

        await seedPath.AppendLinesAsync(header, [TurnStart(0), TurnEnd(1)]);
        var lines = (await File.ReadAllTextAsync(logPath)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Single(lines, line => line.Contains("\"turn/start\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReportsBothTheAppendFailureAndAFailedRollback()
    {
        using var root = GenerationTempRoot.Create();
        var header = Header();
        var seedPath = Path(root);
        _ = await SeedLogAsync(seedPath, header, seedPath.EncodeMaterialization(header, SessionLogOffset.Zero, []));
        var refused = new IOException("disk refused mid-write");
        var path = new JsonlAppendPath(
            new CatalogGenerationFormatAdapter(),
            new FailingAppendFileSystem { WriteFailure = refused, TruncateFails = true },
            root.Path,
            JsonlCompression.None);

        var failure = await Assert.ThrowsAsync<AggregateException>(() => path.AppendLinesAsync(header, [TurnStart(0)]));

        // 两个都要报出来：只报追加失败会让"日志现在半新半旧"这件事消失。
        Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.Same(refused, failure.InnerExceptions[0]);
        Assert.Contains("truncate refused", failure.InnerExceptions[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RepairsATornTailByTruncatingAndSyncing()
    {
        using var root = GenerationTempRoot.Create();
        var header = Header();
        var path = Path(root);
        var seed = path.EncodeMaterialization(header, SessionLogOffset.Zero, []);
        var logPath = await SeedLogAsync(path, header, [.. seed, .. "{\"type\":\"turn/st"u8]);
        var committed = (long)seed.Length;

        await path.RepairAsync(header, committed);

        var bytes = await File.ReadAllBytesAsync(logPath);
        Assert.Equal(committed, bytes.Length);
        Assert.Equal(seed, bytes);
    }

    [Fact]
    public async Task SurfacesTheAppendFailureWhenTheLogIsMissing()
    {
        using var root = GenerationTempRoot.Create();
        var path = Path(root);

        // 没有物化过就追加：这是"状态机被绕过"，必须当场炸，而不是建一份没有头的日志。
        var failure = await Assert.ThrowsAsync<JsonlFileSystemException>(
            () => path.AppendLinesAsync(Header(), [TurnStart(0)]));

        Assert.Equal("ENOENT", failure.Code);
    }

    private static string TypeOfFrame(byte[] content, JsonlZstdFrameRange frame) =>
        FrameType(System.Text.Encoding.UTF8.GetString(JsonlZstdCodec.DecompressFrame(Frame(content, frame))));

    private static string FrameType(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0];
        var value = SessionJsonText.Parse(line);
        return ((SessionJsonObject)value!).Get("type")!.ToString()!;
    }

    private static ReadOnlySpan<byte> Frame(byte[] content, JsonlZstdFrameRange frame) =>
        content.AsSpan(frame.Start, frame.End - frame.Start);
}
