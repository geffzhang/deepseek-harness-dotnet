namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Text;
using Dsh.Cosmokit;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;

/// <summary>增量行扫描器 —— 上游 <c>format.ts</c> 380–538 行的对等物。</summary>
/// <remarks>
/// <para>
/// 这一层的判据几乎全是"游标停在哪里"，而且**停错了不会崩**：多提交一个字节只是让下一次
/// 追加从半行中间开始，症状是"重启之后多出一条解析不了的事件"。所以这里的断言大多是
/// 逐个字节对 <c>CommittedBytes</c> / <c>EventCount</c>，而不是"最终事件条数对不对"。
/// </para>
/// <para>
/// 另一半是**可恢复模式那条古怪的语法**：坏行之后一律不解码，等 <c>turn/end</c> 再抛
/// **第一条**错误。三条用例分别钉住它的三个面（只报第一条、之后的行不再计数、
/// 但结构拒绝仍要先抛）。
/// </para>
/// </remarks>
public sealed class JsonlLogScannerTests
{
    /// <summary>两个完整回合的四行日志。</summary>
    private static string[] TwoTurns() =>
    [
        Row("turn/start", 0, "{\"turn\":1}"),
        Row("turn/end", 1, "{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}"),
        Row("turn/start", 2, "{\"turn\":2}"),
        Row("turn/end", 3, "{\"turn\":2,\"reason\":{\"kind\":\"completed\"}}"),
    ];

    [Fact]
    public void ACompleteLogScansEveryRow()
    {
        var log = Log(TwoTurns());

        var scan = JsonlLogScanner.Scan(log);

        Assert.Equal(4, scan.Events.Count);
        Assert.Equal([0L, 1L, 2L, 3L], scan.Events.Select(@event => @event.Seq));
        Assert.Equal(0L, scan.InheritedEventCount.Value);
        Assert.Equal(log.Length, scan.CommittedBytes);
        Assert.Equal("s", scan.Meta.Id.Value);
    }

    /// <summary>撕裂尾巴：末尾没有换行的那一段不许被解码，也不许算进可追加偏移。</summary>
    [Fact]
    public void ATornTailIsIgnored()
    {
        var complete = Log(TwoTurns());
        var torn = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(complete) + "{\"type\":\"turn/star");

        var scan = JsonlLogScanner.Scan(torn);

        Assert.Equal(4, scan.Events.Count);
        Assert.Equal(complete.Length, scan.CommittedBytes);
    }

    /// <summary>跨写片段的行必须拼回来 —— 而且拼的时候要复制（调用方可以复用缓冲）。</summary>
    [Fact]
    public void ALingSplitAcrossWritesIsReassembled()
    {
        var log = Log(TwoTurns());
        var scanner = new JsonlLogScanner(HeaderRecord());

        foreach (var chunk in log[HeaderRecord().Length..].Chunk(1))
        {
            scanner.Write(chunk);
        }

        var scan = scanner.Finish();

        Assert.Equal(4, scan.Events.Count);
        Assert.Equal(log.Length, scan.CommittedBytes);
    }

    /// <summary>两个游标不同步：尾巴进来时 <c>InputBytes</c> 前进而 <c>CommittedBytes</c> 不动。</summary>
    [Fact]
    public void TheTwoCursorsAdvanceIndependently()
    {
        var rows = TwoTurns();
        var body = Encoding.UTF8.GetBytes(string.Join("\n", rows) + "\n");
        var scanner = new JsonlLogScanner(HeaderRecord());
        var headerBytes = HeaderRecord().Length;

        // 头刚吃完：两个游标都在头的末尾。
        Assert.Equal(new JsonlLogCheckpoint(headerBytes, headerBytes, SessionLogOffset.Zero), scanner.Checkpoint());

        // 一整个回合（两行）：都推进。
        var firstTurnBytes = Encoding.UTF8.GetByteCount(rows[0]) + 1 + Encoding.UTF8.GetByteCount(rows[1]) + 1;
        scanner.Write(body[..firstTurnBytes]);
        Assert.Equal(
            new JsonlLogCheckpoint(headerBytes + firstTurnBytes, headerBytes + firstTurnBytes, new SessionLogOffset(2)),
            scanner.Checkpoint());

        // 半行：只有 InputBytes 动。
        var halfRows = body[firstTurnBytes..];
        var half = Encoding.UTF8.GetByteCount(rows[2]) / 2;
        scanner.Write(halfRows[..half]);
        Assert.Equal(
            new JsonlLogCheckpoint(headerBytes + firstTurnBytes + half, headerBytes + firstTurnBytes, new SessionLogOffset(2)),
            scanner.Checkpoint());
    }

    /// <summary>可恢复模式：坏行之后 <c>Finishing</c> 不抛，但那条错误会拦住后面的一切。</summary>
    [Fact]
    public void RecoveryStopsTheContiguousPrefixAtTheFirstBadRow()
    {
        // 坏行之后**不能**再出现 turn/end：那会把已记的那条错误重新抛出来（下一条用例）。
        var rows = TwoTurns();
        var log = Log([rows[0], "{oops", rows[2]]);

        var scan = JsonlLogScanner.Scan(log);

        // 只有坏行之前那一行进来了。
        Assert.Single(scan.Events);
        Assert.Equal(
            Encoding.UTF8.GetByteCount(rows[0]) + 1 + HeaderRecord().Length,
            scan.CommittedBytes);
    }

    /// <summary>可恢复模式：读到 <c>turn/end</c> 就把**第一条**错误抛出来。</summary>
    [Fact]
    public void TheFirstIssueIsRaisedWhenTheTurnEnds()
    {
        var rows = TwoTurns();
        var log = Log([rows[0], "{oops", "{also bad", rows[1]]);

        var error = Assert.Throws<SessionFormatException>(() => JsonlLogScanner.Scan(log));

        Assert.Equal("corrupt session log: unparsable committed event at line 2", error.Message);
    }

    /// <summary>抑制器只覆盖它自己那一段：坏行之后没有 <c>turn/end</c>，就静默截断。</summary>
    [Fact]
    public void RecoveryWithoutATurnEndSilentlyTruncates()
    {
        var rows = TwoTurns();
        var log = Log([rows[0], "not json at all"]);

        var scan = JsonlLogScanner.Scan(log);

        Assert.Single(scan.Events);
    }

    /// <summary>结构拒绝跑在抑制器**前面**：退役类型在可恢复模式下依然当场抛。</summary>
    [Fact]
    public void AStructuralRefusalStillThrowsAfterAnIssue()
    {
        var rows = TwoTurns();
        var log = Log([rows[0], "{oops", "{\"type\":\"tool/code-dispatch\",\"seq\":2,\"time\":3,\"data\":{}}"]);

        var error = Assert.Throws<SessionFormatUnsupportedException>(() => JsonlLogScanner.Scan(log));

        Assert.Equal("format v4 rejects retired event type tool/code-dispatch", error.Message);
    }

    /// <summary>
    /// <b>`C150` 的落地点。</b> 迁移层的"不支持"必须翻成持久化层的"不支持"，
    /// 否则调用方的 <c>catch (SessionFormatUnsupportedException)</c> 漏掉它，
    /// "去升级"会被报成"日志损坏"。
    /// </summary>
    [Fact]
    public void ARetiredEventTypeIsTranslatedIntoThePersistenceRefusal()
    {
        var log = Log(["{\"type\":\"tool/code-dispatch-start\",\"seq\":0,\"time\":1,\"data\":{}}"]);

        var error = Assert.Throws<SessionFormatUnsupportedException>(() => JsonlLogScanner.Scan(log));

        Assert.Equal("format v4 rejects retired event type tool/code-dispatch-start", error.Message);
        Assert.Null(error.Location);
    }

    [Fact]
    public void StrictModeThrowsTheFirstUnparsableRowImmediately()
    {
        var rows = TwoTurns();
        var scanner = new JsonlLogScanner(HeaderRecord(), SessionFormatRecovery.Strict);

        var error = Assert.Throws<SessionFormatException>(() => scanner.Write(Encoding.UTF8.GetBytes(rows[0] + "\n{oops\n")));

        Assert.Equal("corrupt session log: unparsable committed event at line 2", error.Message);
    }

    [Fact]
    public void StrictModeWrapsADecodeFailure()
    {
        var scanner = new JsonlLogScanner(HeaderRecord(), SessionFormatRecovery.Strict);

        var error = Assert.Throws<SessionFormatException>(
            // seq 必须从零开始连续：物理形状全对，但第 0 行就写成了 5。
            () => scanner.Write(Encoding.UTF8.GetBytes(
                "{\"type\":\"turn/start\",\"seq\":5,\"time\":6,\"data\":{\"turn\":1}}\n")));

        Assert.StartsWith("corrupt session log: invalid committed event at line 1: ", error.Message, StringComparison.Ordinal);
        Assert.NotNull(error.InnerException);
    }

    [Fact]
    public void WritingAfterFinishingIsRejected()
    {
        var scanner = new JsonlLogScanner(HeaderRecord());
        scanner.Write(Encoding.UTF8.GetBytes(string.Join("\n", TwoTurns()) + "\n"));
        scanner.Finish();

        Assert.Equal(
            "cannot write to a finished session log scanner",
            Assert.Throws<InvalidOperationException>(() => scanner.Write([0x0A])).Message);
    }

    [Fact]
    public void ScanNeedsAHeaderNewline() =>
        Assert.Equal(
            "empty or header-less session log",
            Assert.Throws<SessionFormatException>(
                () => JsonlLogScanner.Scan(Encoding.UTF8.GetBytes("{\"type\":\"session\"}"))).Message);

    /// <summary>关系校验在 <c>Finish</c> 上跑：能解码但关系不成立的一份日志仍然要被拒。</summary>
    [Fact]
    public void FinishingRunsTheRelationshipChecks()
    {
        var log = Log([Row("turn/end", 0, "{\"turn\":1,\"reason\":{\"kind\":\"completed\"}}")]);

        var error = Assert.Throws<SessionFormatException>(() => JsonlLogScanner.Scan(log));

        Assert.Equal("turn/end does not match the open turn with no open step", error.Message);
    }

    [Fact]
    public void TheIncrementalPathMatchesTheWholeBufferPath()
    {
        var log = Log(TwoTurns());
        var bulk = JsonlLogScanner.Scan(log);

        var scanner = new JsonlLogScanner(HeaderRecord());
        foreach (var chunk in log[HeaderRecord().Length..].Chunk(3))
        {
            scanner.Write(chunk);
        }

        var incremental = scanner.Finish();

        Assert.Equal(bulk.Events.Count, incremental.Events.Count);
        Assert.Equal(bulk.CommittedBytes, incremental.CommittedBytes);
        Assert.Equal(bulk.InheritedEventCount, incremental.InheritedEventCount);
    }

    /// <summary>一行事件（不含换行），用编码器产出，保证形状永远是当前代合法的。</summary>
    private static string Row(string type, long seq, string data) =>
        SessionJsonText.Render(ReleasedV4SessionFormatCodec.Instance.EncodeEvent(
            new SessionFormatEvent(
            [
                new("type", new SessionJsonString(type)),
                new("seq", SessionJsonNumber.Of(seq)),
                new("time", SessionJsonNumber.Of(seq + 1)),
                new("data", SessionJsonText.Parse(data)),
            ])));

    private static SessionHeader Header() =>
        new() { Id = new SessionId("s"), CreatedAt = 1, IsSeeded = false };

    private static byte[] HeaderRecord() =>
        Encoding.UTF8.GetBytes(SessionJsonText.Render(JsonlHeaderLine.ToHeaderLine(Header(), Optional<long>.Unset)) + "\n");

    private static byte[] Log(IEnumerable<string> rows)
    {
        var header = HeaderRecord();
        var body = Encoding.UTF8.GetBytes(string.Join("\n", rows) + "\n");
        return [.. header, .. body];
    }
}
