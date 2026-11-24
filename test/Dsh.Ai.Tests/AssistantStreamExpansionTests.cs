namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary>
/// 紧凑流记录展开的判据（§620）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它为什么重要：</b>回放要按"当时每秒吐出什么"重放，而会话日志只存紧凑记录
/// （第一个成员的时间 + 相邻间隔）。展开是唯一能把时间轴还原回来的地方。
/// </para>
/// <para>
/// <b>这组判据的重心在时间戳累加</b>：漏掉累加不会报错，只会让所有 chunk 挤在同一时刻——
/// "首字节延迟"这类判据会静默失效。
/// </para>
/// </remarks>
public sealed class AssistantStreamExpansionTests
{
    [Fact]
    public void RawChunksKeepTheirOwnTime()
    {
        var chunks = AssistantStreamExpansion.Expand(
        [
            new RawChunkRecord(5, new TextDeltaChunk(0, "a")),
            new RawChunkRecord(9, new TextDeltaChunk(0, "b")),
        ]);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(5, chunks[0].Time);
        Assert.Equal(9, chunks[1].Time);
        Assert.Equal("text-delta", chunks[0].Chunk.Type);
    }

    [Fact]
    public void TextRunAccumulatesIntervals()
    {
        // ⚠️ **本片最要紧的一条。** 时间戳是累加出来的：t0, t0+dt0, t0+dt0+dt1…
        //    不累加的话三条会全部落在 Time0 上，而那种错误**不会抛异常**。
        var chunks = AssistantStreamExpansion.Expand(
        [
            new TextChunksRecord(100, 0, [10, 20], ["a", "b", "c"]),
        ]);

        Assert.Equal(3, chunks.Count);
        Assert.Equal(100, chunks[0].Time);
        Assert.Equal(110, chunks[1].Time);
        Assert.Equal(130, chunks[2].Time);
        Assert.Equal("a", Assert.IsType<TextDeltaChunk>(chunks[0].Chunk).Text);
        Assert.Equal("c", Assert.IsType<TextDeltaChunk>(chunks[2].Chunk).Text);
    }

    [Fact]
    public void ReasoningRunBecomesReasoningDeltas()
    {
        var chunks = AssistantStreamExpansion.Expand(
        [
            new ReasoningChunksRecord(0, 1, [], ["think"]),
        ]);

        var delta = Assert.IsType<ReasoningDeltaChunk>(Assert.Single(chunks).Chunk);
        Assert.Equal("reasoning-delta", delta.Type);
        Assert.Equal(1, delta.Index);
        Assert.Equal("think", delta.Text);
    }

    [Fact]
    public void ToolCallRunCarriesIdAndArguments()
    {
        var id = new ToolCallId("call-1");
        var chunks = AssistantStreamExpansion.Expand(
        [
            new ToolCallChunksRecord(0, 2, [7], id, "read_file", ["{\"pa", "th\":\"a\"}"]),
        ]);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(0, chunks[0].Time);
        Assert.Equal(7, chunks[1].Time);

        var first = Assert.IsType<ToolCallDeltaChunk>(chunks[0].Chunk);
        Assert.Equal(id, first.Id);
        Assert.Equal("read_file", first.Name);
        Assert.Equal("{\"pa", first.ArgumentsDelta);
        Assert.Equal("th\":\"a\"}", Assert.IsType<ToolCallDeltaChunk>(chunks[1].Chunk).ArgumentsDelta);
    }

    [Fact]
    public void AnAbsentToolNameStaysNull()
    {
        // ⚠️ 上游写的是 `Object.hasOwn(record, 'name') ? { name } : {}` ——
        //    键缺席与键在但为 null 是两件事。本仓用 null 表达缺席，**不伪造空串**：
        //    空串会被下游当成"名字是空"，而缺席表示"这一条不带名字"。
        var chunks = AssistantStreamExpansion.Expand(
        [
            new ToolCallChunksRecord(0, 0, [], new ToolCallId("c"), null, ["{}"]),
        ]);

        Assert.Null(Assert.IsType<ToolCallDeltaChunk>(Assert.Single(chunks).Chunk).Name);
    }

    [Fact]
    public void MixedRecordsKeepSourceOrder()
    {
        var chunks = AssistantStreamExpansion.Expand(
        [
            new ReasoningChunksRecord(0, 0, [], ["r"]),
            new TextChunksRecord(10, 1, [], ["t"]),
            new RawChunkRecord(20, new ReasoningDeltaChunk(0, "tail")),
        ]);

        Assert.Equal(3, chunks.Count);
        Assert.Equal("reasoning-delta", chunks[0].Chunk.Type);
        Assert.Equal("text-delta", chunks[1].Chunk.Type);
        Assert.Equal("tail", Assert.IsType<ReasoningDeltaChunk>(chunks[2].Chunk).Text);
    }

    [Fact]
    public void EachRunRestartsItsOwnClock()
    {
        // ⚠️ 时间是**每条记录自己**的，不是全局累加：第二条记录的 Time0 是绝对时刻。
        //    把它做成跨记录累加会让第二段流的时间戳整体偏移。
        var chunks = AssistantStreamExpansion.Expand(
        [
            new TextChunksRecord(100, 0, [10], ["a", "b"]),
            new TextChunksRecord(500, 0, [10], ["c", "d"]),
        ]);

        Assert.Equal([100L, 110L, 500L, 510L], chunks.Select(c => c.Time).ToArray());
    }

    [Fact]
    public void AnEmptyStreamYieldsNothing()
    {
        Assert.Empty(AssistantStreamExpansion.Expand([]));
    }

    [Fact]
    public void AMismatchedIntervalCountIsRejected()
    {
        // ⚠️ 3 个成员必须配 2 个间隔。配不上说明记录坏了——继续展开只会产出错位的时间戳，
        //    而那比直接报错难查得多。
        var broken = new TextChunksRecord(0, 0, [1, 2, 3], ["a", "b"]);

        Assert.Throws<InvalidOperationException>(() => AssistantStreamExpansion.Expand([broken]));
    }

    [Fact]
    public void NullStreamIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => AssistantStreamExpansion.Expand(null!));
    }
}
