namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>
/// `C115` 唯一保留的共享面：`BlockEndChunk.Block` 的开放 `ContentBlock`（§376）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据记录的是「缺陷」，不是契约。</b> 上游 `Session.append` 用
/// `snapshotJsonValue` 做无损 JSON 往返，任何可序列化的内容块都与调用方脱钩；
/// 本仓 `SessionEventSnapshot.DetachChunk` 对 `BlockEndChunk` 显式返回同一实例
/// （七个已知子类的字段全是标量或标量记录 ⇒ 共享安全），但 `ContentBlock` 是**开放**
/// 的，插件加一个带 `IReadOnlyList` 的子类，这条共享就变成漏洞。
/// 这里把 `C115.decision` 里那句「潜在漏洞」钉成**可观察后果**，不是给它背书；
/// 将来真修掉这一面时要逐条改判据，别把它们当护栏。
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

    /// <summary>插件块带可变列表时，append 之后改调用方，日志跟着变（缺陷本身）。</summary>
    /// <remarks>
    /// 断言落在**日志**上而不是 `Append` 的返回值上：持久化写的是日志那一份。
    /// `Assert.Same` 钉「同一实例」、`Items` 逐位钉「确实跟着变了」——
    /// 只判后者时「恰好值相等」也可能绿。
    /// </remarks>
    [Fact]
    public void ACustomContentBlockWithAMutableListStillSharesItWithTheLog()
    {
        var items = new List<object?> { "before" };
        var block = new ProbeBlock(items);
        var (session, _, _) = Stage(block);

        items.Add("late");

        var (_, _, chunk) = Logged(session);
        Assert.Same(block, chunk.Block);
        Assert.Equal(
            new object?[] { "before", "late" },
            Assert.IsType<ProbeBlock>(chunk.Block).Items);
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

    /// <summary>不对称的一格：未知 chunk 被 `DetachChunk` 默认分支拒收，未知块却放行。</summary>
    /// <remarks>
    /// 上游对两者都是「无损往返」；本仓 `StreamChunk` 有 fail-closed 门（默认分支抛），
    /// `ContentBlock` 只有**构造后**的静态守清单，运行时不设防。
    /// 否定断言（拒收）配成功路径正对照（放行）才不会把「整条 append 废掉」也判绿。
    /// </remarks>
    [Fact]
    public void AnUnknownChunkIsRejectedWhileAnUnknownBlockIsAccepted()
    {
        var rejecting = NewSession("shared-block-reject");
        Assert.Throws<InvalidOperationException>(() =>
            rejecting.Append(new AssistantAttemptEvent(1, 1,
                new List<AssistantStreamRecord> { new RawChunkRecord(0, new ProbeChunk()) })));

        var accepting = NewSession("shared-block-accept");
        accepting.Append(new AssistantAttemptEvent(1, 1,
            new List<AssistantStreamRecord>
            {
                new RawChunkRecord(0, new BlockEndChunk(0, new ProbeBlock(new List<object?>()))),
            }));

        Assert.IsType<ProbeBlock>(Logged(accepting).Chunk.Block);
    }

    /// <summary>脱钩层确实跑过（记录换新），但只漏了 chunk 与里面的 Block 这一格。</summary>
    /// <remarks>
    /// `Assert.NotSame(record, loggedRecord)` 是这一条的正对照：
    /// 它排除了「整条 `DetachStream` 被跳过」这种也能让前两条全绿的实现。
    /// </remarks>
    [Fact]
    public void TheRecordIsDetachedButTheChunkInsideItIsNot()
    {
        var block = new TextBlock("a");
        var (session, record, chunk) = Stage(block);

        var (_, loggedRecord, loggedChunk) = Logged(session);
        Assert.NotSame(record, loggedRecord);
        Assert.Same(chunk, loggedChunk);
        Assert.Same(block, loggedChunk.Block);
    }
}
