namespace Dsh.Session.Format.V1ToV2.Tests;

using System.Globalization;
using System.Text;
using Dsh.Ai;
using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;

/// <summary>打包规则与 <see cref="AssistantStreamAccumulator"/> 的对照（<c>C131</c> 的还款）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要这条对照：</b> 格式层的打包器是照上游 60 行规则重写的，而 <see cref="Dsh.Ai"/>
/// 里已经有一份等价的实现。重写的那份只被自己的字节断言守着——规则抄错时，断言会跟着错，
/// 于是全绿。这里把同一串 chunk 同时喂两个实现，用一份与两边实现无关的规范化串比对。
/// </para>
/// <para>
/// <b>两边都必须只产出压缩记录</b>：原始 chunk 在累加器那边是 <see cref="RawChunkRecord"/>，
/// 要把它转成 JSON 得先有 <see cref="StreamChunk"/> 的序列化桥——那是类型化事件层的活
/// （同一条 <c>C131</c>）。原始 chunk 的透传由编解码那组逐字节用例守着。
/// </para>
/// </remarks>
public sealed class StreamPackingOracleTests
{
    private static readonly (long Time, StreamChunk Chunk)[] Inputs =
    [
        (1, new TextDeltaChunk(0, "a")),
        (2, new TextDeltaChunk(0, "b")),
        (5, new TextDeltaChunk(0, "c")),
        (6, new ReasoningDeltaChunk(0, "r")),
        (7, new TextDeltaChunk(0, "d")),
        (8, new ToolCallDeltaChunk(0, new ToolCallId("call"), "read", "{")),
        (9, new ToolCallDeltaChunk(0, new ToolCallId("call"), "read", "}")),
        (10, new ToolCallDeltaChunk(1, new ToolCallId("call-2"), "read", "x")),
    ];

    [Fact]
    public void AgreesWithTheTypedAccumulatorOnEveryMergeWindow()
    {
        var accumulator = new AssistantStreamAccumulator();
        foreach (var (time, chunk) in Inputs)
        {
            accumulator.Push(new TimedStreamChunk(time, chunk));
        }

        var typed = accumulator.Snapshot().Select(Canonical).ToList();
        var packed = PackedStream().Items.Select(Canonical).ToList();

        Assert.Equal(typed, packed);
        Assert.Equal(5, packed.Count);
    }

    /// <summary>把同一串 chunk 交给迁移阶段，读回它写出的紧凑流。</summary>
    /// <returns>紧凑记录数组。</returns>
    private static SessionJsonArray PackedStream()
    {
        var (stage, output) = V2.Harness();
        foreach (var (time, chunk) in Inputs)
        {
            stage.TransformEvent(V2.Event("assistant/chunk", IndexOf(time), time, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("step", SessionJsonNumber.Of(1)),
                ("chunk", Chunk(chunk)))), output);
        }

        stage.Finish(output);
        return Assert.IsType<SessionJsonArray>(
            Assert.IsType<SessionJsonObject>(Assert.Single(output.Values).Data).Get("stream"));
    }

    private static long IndexOf(long time) => time - 1;

    private static SessionJsonObject Chunk(StreamChunk chunk) => chunk switch
    {
        TextDeltaChunk text => V2.Obj(
            ("type", new SessionJsonString("text-delta")),
            ("index", SessionJsonNumber.Of(text.Index)),
            ("text", new SessionJsonString(text.Text))),
        ReasoningDeltaChunk reasoning => V2.Obj(
            ("type", new SessionJsonString("reasoning-delta")),
            ("index", SessionJsonNumber.Of(reasoning.Index)),
            ("text", new SessionJsonString(reasoning.Text))),
        ToolCallDeltaChunk tool => tool.Name is null
            ? V2.Obj(
                ("type", new SessionJsonString("tool-call-delta")),
                ("index", SessionJsonNumber.Of(tool.Index)),
                ("id", new SessionJsonString(tool.Id.Value)),
                ("argumentsDelta", new SessionJsonString(tool.ArgumentsDelta)))
            : V2.Obj(
                ("type", new SessionJsonString("tool-call-delta")),
                ("index", SessionJsonNumber.Of(tool.Index)),
                ("id", new SessionJsonString(tool.Id.Value)),
                ("name", new SessionJsonString(tool.Name)),
                ("argumentsDelta", new SessionJsonString(tool.ArgumentsDelta))),
        _ => throw new ArgumentOutOfRangeException(nameof(chunk), chunk, "oracle only covers delta chunks"),
    };

    /// <summary>压缩记录 → 与两侧实现都无关的规范串。</summary>
    /// <param name="record">累加器的记录。</param>
    /// <returns>规范串。</returns>
    private static string Canonical(AssistantStreamRecord record) => record switch
    {
        TextChunksRecord text => Line("text-chunks", text.Time0, text.Index, text.Dt, text.Texts, null, null),
        ReasoningChunksRecord reasoning => Line(
            "reasoning-chunks", reasoning.Time0, reasoning.Index, reasoning.Dt, reasoning.Texts, null, null),
        ToolCallChunksRecord tool => Line(
            "tool-call-chunks", tool.Time0, tool.Index, tool.Dt, tool.Args, tool.Id.Value, tool.Name),
        _ => throw new ArgumentOutOfRangeException(nameof(record), record, "oracle only covers packed runs"),
    };

    /// <summary>紧凑记录（原始 JSON）→ 同一个规范串。</summary>
    /// <param name="record">紧凑记录。</param>
    /// <returns>规范串。</returns>
    private static string Canonical(SessionJsonValue record)
    {
        var pack = Assert.IsType<SessionJsonObject>(record);
        var kind = (pack.Get("type") as SessionJsonString)?.Value
            ?? throw new InvalidOperationException("stream record type missing");
        var gaps = Assert.IsType<SessionJsonArray>(pack.Get("dt")).Items
            .Select(gap => (long)((SessionJsonNumber)gap).Value).ToList();
        var members = Assert.IsType<SessionJsonArray>(pack.Get(kind == "tool-call-chunks" ? "args" : "texts")).Items
            .Select(member => ((SessionJsonString)member).Value).ToList();
        return Line(
            kind,
            (long)((SessionJsonNumber)pack.Get("time0")!).Value,
            (long)((SessionJsonNumber)pack.Get("index")!).Value,
            gaps,
            members,
            (pack.Get("id") as SessionJsonString)?.Value,
            (pack.Get("name") as SessionJsonString)?.Value);
    }

    private static string Line(
        string kind,
        long time0,
        long index,
        IReadOnlyList<long> gaps,
        IReadOnlyList<string> members,
        string? id,
        string? name)
    {
        var text = new StringBuilder(kind)
            .Append('|').Append(time0.ToString(CultureInfo.InvariantCulture))
            .Append('|').Append(index.ToString(CultureInfo.InvariantCulture))
            .Append('|').AppendJoin(',', gaps)
            .Append('|').AppendJoin('\u0001', members)
            .Append('|').Append(id ?? "-")
            .Append('|').Append(name ?? "-");
        return text.ToString();
    }
}
