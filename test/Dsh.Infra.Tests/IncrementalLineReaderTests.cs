namespace Dsh.Infra.Tests;

/// <summary>
/// §349 —— <c>E006</c>：增量行切分状态机的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：`Dsh.Infra` 此前没有任何行切分实现，
/// `Dsh.Infra.Tests` 只有 `TimeoutTests.cs`；规划的
/// `tests/Dsh.Infra.Tests/LineReaderTests.cs` 不存在。本片第一次落地。
/// </para>
/// <para>
/// ⚠️ **三条按观察点严格拆开**：T1 只钉完整行的内容逐位、
/// T2 只钉跨 chunk 的**输出时刻**（每步条数）、
/// T3 只钉残留可见且不被输出（条数 + `Pending`）；
/// 每条都配成功路径正对照，避免「整条路径被废掉」也全绿。
/// </para>
/// <para>
/// ⚠️ 上游 `ndJsonStream` 定义不在 dsh 仓内，按 `E006.decision`
/// 的状态机语义落码；字节级 UTF-8 跨 chunk 解码另属 SSE 族（N002）。
/// 「给子进程显式设置行缓冲参数」仍是缺口，不虚报。
/// </para>
/// </remarks>
public sealed class IncrementalLineReaderTests
{
    [Fact]
    public void AChunkWithCompleteLinesYieldsEachLineVerbatim()
    {
        var reader = new IncrementalLineReader();

        // 本条**只钉**内容：两行逐字、不含换行符，且没有残留。
        var lines = reader.Append("one\ntwo\n");

        Assert.Equal(["one", "two"], lines);
        Assert.Empty(reader.Pending);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void ALineSplitAcrossChunksWaitsForTheTerminator()
    {
        var reader = new IncrementalLineReader();

        // 本条**只钉时刻**：每步之后产出几条。CRLF 的 \r 与 \n 被拆到两个 chunk，
        // 第二步绝不能提前吐出半行，也不能多吐一个空行。
        Assert.Empty(reader.Append("he"));
        Assert.Empty(reader.Append("llo\r"));
        Assert.Equal(2, reader.Append("\nworld\n").Count);

        // 正对照：状态机确实走到了完成路径（不是整条被废）。
        Assert.Empty(reader.Pending);
        Assert.Empty(reader.Append("tail"));
        Assert.Single(reader.Append("\n"));
    }

    [Fact]
    public void AnUnterminatedTailIsRetainedButNeverEmitted()
    {
        var reader = new IncrementalLineReader();

        // 本条**只钉**残留：无终止符的片段不算一行，但必须看得见。
        Assert.Empty(reader.Append("tail"));
        Assert.Equal("tail", reader.Pending);

        // 正对照：补上终止符后确实产出，且残留清空 —— 成功路径走过。
        Assert.Single(reader.Append("\n"));
        Assert.Empty(reader.Pending);
    }
}
