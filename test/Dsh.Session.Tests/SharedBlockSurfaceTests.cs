namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>
/// `C115` 最后的共享面已在 §752 收口：`BlockEndChunk.Block` 只认七种已知块，插件块 fail-closed。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 【§752 翻案】</b> 旧版这组判据记录的是「缺陷」，现在改为钉修复后的契约：
/// `BlockEndChunk` 本身换新实例，已知块（字段全是标量或标量记录）可共享，
/// 插件加的未知块在 append 期 fail-closed，不再让可变容器进日志后跟着调用方变。
/// </para>
/// <para>
/// <b>⚠️ 与既有判据的判重（按观察点不按字段名）。</b>
/// `SessionEventSnapshotTests.EveryContentBlockSubtypeIsOneTheLogShares` 是**静态守清单**：
/// 生产程序集里多一个具体子类就红。`MutatingTheCallersStreamRecordsAfterAppendDoesNotChangeTheLog`
/// 判的是紧凑记录与 `FinishChunk` 信封脱钩。`MutatingTheCallersContentListAfterAppendDoesNotChangeTheLog`
/// 判的是消息内容列表。全仓没有一条把「`BlockEndChunk.Block` 与调用方共享」、
/// 「未知 `StreamChunk` 有 fail-closed 门而未知 `ContentBlock` 没有」这两格钉成真入口后果。
/// </para>
/// <para>
/// <b>期望值按 §317 的探针实测写形状</b>（`same=True items=before,late`），
/// 不照抄上游的消息序列；四条各自配正对照，缺了正对照「把整条脱钩废掉」也会全绿。
/// </para>
/// </remarks>
public sealed class SharedBlockSurfaceTests
{
    /// <summary>插件视角的一个带可变容器的内容块（不在生产程序集里，守清单扫不到）。</summary>
    private sealed record ProbeBlock(List<object?> Items) : ContentBlock
    {
        public override string Type => "probe";
    }

    /// <summary>插件视角的一个未知 chunk（用于钉 `DetachChunk` 的 fail-closed 门）。</summary>
    private sealed record ProbeChunk : StreamChunk
    {
        public override string Type => "probe-chunk";
    }

    private static Session NewSession(string id) => Session.Create(new SessionId(id));

    /// <summary>从 `Session.Append` 真入口提交一条带 `BlockEndChunk` 的助手尝试事件。</summary>
    private static (Session Session, RawChunkRecord Record, BlockEndChunk Chunk) Stage(ContentBlock block)
    {
        var session = NewSession("shared-block-surface");
        var chunk = new BlockEndChunk(0, block);
        var record = new RawChunkRecord(0, chunk);
        session.Append(new AssistantAttemptEvent(1, 1, new List<AssistantStreamRecord> { record }));
        return (session, record, chunk);
    }

    private static (AssistantAttemptEvent Event, RawChunkRecord Record, BlockEndChunk Chunk) Logged(Session session)
    {
        var evt = Assert.IsType<AssistantAttemptEvent>(session.SnapshotEvents()[^1]);
        var record = Assert.IsType<RawChunkRecord>(evt.Stream[0]);
        var chunk = Assert.IsType<BlockEndChunk>(record.Chunk);
        return (evt, record, chunk);
    }

    /// <summary>插件块带可变列表时，append 直接拒收，不会把共享容器写进日志。</summary>
    [Fact]
    public void ACustomContentBlockWithAMutableListIsRejectedAtAppend()
    {
        var block = new ProbeBlock(new List<object?> { "before" });

        var failure = Assert.Throws<InvalidOperationException>(() => Stage(block));

        Assert.Contains("ProbeBlock", failure.Message, StringComparison.Ordinal);
        Assert.Contains("has no detach rule", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>正对照：已知标量子类同样共享，但字段全是标量 ⇒ 改不动，日志不变。</summary>
    /// <remarks>少了这一条，「一律不共享」或「一律共享」都可能把 T1 蒙混过去。</remarks>
    [Fact]
    public void AKnownScalarBlockIsSharedButCannotBeMutated()
    {
        var block = new TextBlock("a");
        var (session, _, _) = Stage(block);

        var (_, _, chunk) = Logged(session);
        Assert.Same(block, chunk.Block);
        Assert.Equal("a", Assert.IsType<TextBlock>(chunk.Block).Text);
    }

    /// <summary>未知 chunk 与未知块都在 append 期 fail-closed；已知块仍正常放行。</summary>
    /// <remarks>否定断言配成功路径正对照，避免「整条 append 废掉」也判绿。</remarks>
    [Fact]
    public void UnknownChunksAndUnknownBlocksAreBothRejected()
    {
        var rejectingChunk = NewSession("shared-block-reject-chunk");
        Assert.Throws<InvalidOperationException>(() =>
            rejectingChunk.Append(new AssistantAttemptEvent(1, 1,
                new List<AssistantStreamRecord> { new RawChunkRecord(0, new ProbeChunk()) })));

        var rejectingBlock = NewSession("shared-block-reject-block");
        Assert.Throws<InvalidOperationException>(() =>
            rejectingBlock.Append(new AssistantAttemptEvent(1, 1,
                new List<AssistantStreamRecord>
                {
                    new RawChunkRecord(0, new BlockEndChunk(0, new ProbeBlock(new List<object?>()))),
                })));

        var accepting = Stage(new TextBlock("ok"));
        Assert.Equal("ok", Assert.IsType<TextBlock>(Logged(accepting.Session).Chunk.Block).Text);
    }

    /// <summary>记录与里面的 chunk 都换新；已知块因不可变可安全共享。</summary>
    /// <remarks>
    /// `Assert.NotSame(record, loggedRecord)` 排除「整条 `DetachStream` 被跳过」；
    /// `Assert.NotSame(chunk, loggedChunk)` 钉住 §752 修复的那一格。
    /// </remarks>
    [Fact]
    public void TheRecordAndTheChunkInsideItAreBothDetached()
    {
        var block = new TextBlock("a");
        var (session, record, chunk) = Stage(block);

        var (_, loggedRecord, loggedChunk) = Logged(session);
        Assert.NotSame(record, loggedRecord);
        Assert.NotSame(chunk, loggedChunk);
        Assert.Same(block, loggedChunk.Block);
    }
}
