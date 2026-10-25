namespace Dsh.Session.Format.V0ToV1.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>物理头与物理行的解码（`C130` 的第一批判据）。</summary>
public sealed class ReleasedV0CodecTests
{
    [Fact]
    public void DecodesPhysicalHeaderIntoLogicalKeyOrder()
    {
        var header = ReleasedV0Codecs.V0.DecodeHeader(V0.PhysicalHeader(seed: 3, cwd: "/work", subagent: true));

        // 键序是契约：它会一路走到下一次写出的字节。isSeeded 落在 cwd 之后、origin 之前。
        Assert.Equal(
            new[] { "version", "id", "createdAt", "cwd", "isSeeded", "origin", "delegationDepth" },
            header.Entries.Select(entry => entry.Key));
        Assert.Equal(0, header.Version);
        Assert.Equal("s1", header.Id);
        Assert.Equal(7, header.CreatedAt);
        Assert.True(header.IsSeeded);
        Assert.Equal("/work", header.Cwd.Or(null!));
        Assert.Equal("subagent", header.Origin.Or(null!));
    }

    [Fact]
    public void TreatsMissingSeedLengthAsUnseeded()
    {
        var artifact = V0.Decode(ReleasedV0Codecs.V0, V0.PhysicalHeader());

        Assert.False(artifact.Header.IsSeeded);
        Assert.Equal(0, artifact.InheritedEventCount);
    }

    [Fact]
    public void ReportsSeedLengthAsTheInheritedCut()
    {
        var artifact = V0.Decode(
            ReleasedV0Codecs.V0,
            V0.PhysicalHeader(seed: 2),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1))),
            V0.Row("session/end-seed", 1, V0.Obj()),
            V0.Row("turn/start", 2, V0.Obj(("turn", 2))));

        Assert.True(artifact.Header.IsSeeded);
        Assert.Equal(2, artifact.InheritedEventCount);
        Assert.Equal(3, artifact.Events.Count);
    }

    [Fact]
    public void RejectsHeaderWithoutThePhysicalSessionType()
    {
        var header = V0.Obj(
            ("type", "snapshot"),
            ("version", 0),
            ("id", "s1"),
            ("createdAt", 1),
            ("delegationDepth", 0));

        var error = Assert.Throws<SessionFormatException>(() => ReleasedV0Codecs.V0.DecodeHeader(header));
        Assert.Equal("expected released v0 physical Session header", error.Message);
    }

    [Fact]
    public void RejectsUnexpectedPhysicalHeaderMember()
    {
        var header = V0.Obj(
            ("type", "session"),
            ("version", 0),
            ("id", "s1"),
            ("createdAt", 1),
            ("delegationDepth", 0),
            ("foo", 1));

        var error = Assert.Throws<SessionFormatException>(() => ReleasedV0Codecs.V0.DecodeHeader(header));
        Assert.Equal("released v0 physical header has unexpected member \"foo\"", error.Message);
    }

    [Fact]
    public void RejectsOriginOtherThanSubagent()
    {
        var header = V0.Obj(
            ("type", "session"),
            ("version", 0),
            ("id", "s1"),
            ("createdAt", 1),
            ("delegationDepth", 0),
            ("origin", "spawn"));

        var error = Assert.Throws<SessionFormatException>(() => ReleasedV0Codecs.V0.DecodeHeader(header));
        Assert.Equal("released v0 header origin must be \"subagent\"", error.Message);
    }

    [Fact]
    public void RejectsRelativeCwdAfterThePhysicalShapeIsAccepted()
    {
        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Codecs.V0.DecodeHeader(V0.PhysicalHeader(cwd: "work")));
        Assert.Equal("format v0 header cwd must be absolute", error.Message);
    }

    [Fact]
    public void ExpandsTextChunksWithAccumulatedMemberTimes()
    {
        var packed = V0.Obj(
            ("type", "text-chunks"),
            ("seq0", 0),
            ("time0", 100),
            ("data", V0.Obj(
                ("turn", 1),
                ("step", 1),
                ("index", 0),
                ("dt", V0.Arr(5, 7)),
                ("texts", V0.Arr("a", "b", "c")))));

        var artifact = V0.Decode(ReleasedV0Codecs.V0, V0.PhysicalHeader(), packed);

        Assert.Equal(3, artifact.Events.Count);
        Assert.Equal(new long[] { 0, 1, 2 }, artifact.Events.Select(item => item.Seq));
        Assert.Equal(new long[] { 100, 105, 112 }, artifact.Events.Select(item => item.Time));
        Assert.All(artifact.Events, item => Assert.Equal("assistant/chunk", item.Type));
        var chunk = (SessionJsonObject)((SessionJsonObject)artifact.Events[2].Data).Get("chunk")!;
        Assert.Equal("text-delta", ((SessionJsonString)chunk.Get("type")!).Value);
        Assert.Equal("c", ((SessionJsonString)chunk.Get("text")!).Value);
    }

    [Fact]
    public void ExpandsToolCallChunksWithoutDroppingTheOptionalName()
    {
        var packed = V0.Obj(
            ("type", "tool-call-chunks"),
            ("seq0", 0),
            ("time0", 10),
            ("data", V0.Obj(
                ("turn", 1),
                ("step", 2),
                ("index", 3),
                ("id", "call-1"),
                ("name", "read"),
                ("dt", V0.Arr(4)),
                ("args", V0.Arr("{\"a\"", ":1}")))));

        var artifact = V0.Decode(ReleasedV0Codecs.V0, V0.PhysicalHeader(), packed);

        var chunk = (SessionJsonObject)((SessionJsonObject)artifact.Events[1].Data).Get("chunk")!;
        Assert.Equal("tool-call-delta", ((SessionJsonString)chunk.Get("type")!).Value);
        Assert.Equal("call-1", ((SessionJsonString)chunk.Get("id")!).Value);
        Assert.Equal("read", ((SessionJsonString)chunk.Get("name")!).Value);
        Assert.Equal(":1}", ((SessionJsonString)chunk.Get("argumentsDelta")!).Value);
        Assert.Equal(14, artifact.Events[1].Time);
    }

    [Fact]
    public void RejectsPackedPayloadWhoseGapCountDisagrees()
    {
        var packed = V0.Obj(
            ("type", "text-chunks"),
            ("seq0", 0),
            ("time0", 0),
            ("data", V0.Obj(
                ("turn", 1),
                ("step", 1),
                ("index", 0),
                ("dt", V0.Arr(1)),
                ("texts", V0.Arr("a", "b", "c")))));

        var error = Assert.Throws<SessionFormatException>(
            () => V0.Decode(ReleasedV0Codecs.V0, V0.PhysicalHeader(), packed));
        Assert.Equal("released text-chunks row 0 dt length must match its payload", error.Message);
    }

    [Fact]
    public void RejectsEmptyPackedPayload()
    {
        var packed = V0.Obj(
            ("type", "text-chunks"),
            ("seq0", 0),
            ("time0", 0),
            ("data", V0.Obj(
                ("turn", 1),
                ("step", 1),
                ("index", 0),
                ("dt", V0.Arr()),
                ("texts", V0.Arr()))));

        var error = Assert.Throws<SessionFormatException>(
            () => V0.Decode(ReleasedV0Codecs.V0, V0.PhysicalHeader(), packed));
        Assert.Equal(
            "released text-chunks row 0 payload must be a non-empty string array",
            error.Message);
    }

    [Fact]
    public void RejectsSeqGapInStrictMode()
    {
        var error = Assert.Throws<SessionFormatException>(() => V0.Decode(
            ReleasedV0Codecs.V0,
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1))),
            V0.Row("turn/start", 2, V0.Obj(("turn", 2)))));

        Assert.Equal("released Session row 1 has seq gap (expected 1, got 2)", error.Message);
    }

    [Fact]
    public void RecoverableModeKeepsTheFirstIssueAndSurfacesItAtTheTurnBoundary()
    {
        var brokenPacked = V0.Obj(
            ("type", "text-chunks"),
            ("seq0", 0),
            ("time0", 0),
            ("data", V0.Obj(
                ("turn", 1),
                ("step", 1),
                ("index", 0),
                ("dt", V0.Arr()),
                ("texts", V0.Arr()))));

        var error = Assert.Throws<SessionFormatException>(() => V0.Decode(
            ReleasedV0Codecs.V0,
            V0.PhysicalHeader(),
            SessionFormatRecovery.Recoverable,
            brokenPacked,
            V0.Row("turn/end", 0, V0.Obj(("turn", 1), ("reason", V0.Obj(("kind", "completed")))))));

        Assert.Equal(
            "released text-chunks row 0 payload must be a non-empty string array",
            error.Message);
    }

    [Fact]
    public void RejectsInheritedCutAboveTheDecodedEventCount()
    {
        var error = Assert.Throws<SessionFormatException>(() => V0.Decode(
            ReleasedV0Codecs.V0,
            V0.PhysicalHeader(seed: 2),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1)))));

        Assert.Equal("Session inheritedEventCount exceeds its event count", error.Message);
    }

    [Fact]
    public void ExpandsSourceEventSeqRangesIntoDenseMembers()
    {
        var artifact = V0.Decode(
            ReleasedV0Codecs.V0,
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1))),
            V0.Row("step/start", 1, V0.Obj(("turn", 1), ("step", 1))),
            V0.Row("assistant/chunk", 2, V0.Obj(("turn", 1), ("step", 1), ("chunk", V0.Obj(("type", "usage"))))),
            V0.Row("assistant/chunk", 3, V0.Obj(("turn", 1), ("step", 1), ("chunk", V0.Obj(("type", "usage"))))),
            V0.Row(
                "user/message",
                4,
                V0.UserData(),
                ("sourceEventSeqs", V0.Arr(0, V0.Arr(2, 3))),
                ("surfaceOp", "append")));

        var sources = (SessionJsonArray)artifact.Events[4].Get("sourceEventSeqs")!;
        Assert.Equal(new double[] { 0, 2, 3 }, sources.Items.Cast<SessionJsonNumber>().Select(item => item.Value));
    }

    [Fact]
    public void RejectsDescendingSourceEventSeqRanges()
    {
        // 区间展开出来的成员必须严格递增。这里刻意让总长恰好等于事件自身的 seq——
        // 否则"太长"这条检查会先触发，测到的就不是排序那条了。
        var error = Assert.Throws<SessionFormatException>(() => V0.Decode(
            ReleasedV0Codecs.V0,
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1))),
            V0.Row("step/start", 1, V0.Obj(("turn", 1), ("step", 1))),
            V0.Row("assistant/chunk", 2, V0.Obj(("turn", 1), ("step", 1), ("chunk", V0.Obj(("type", "usage"))))),
            V0.Row(
                "assistant/chunk",
                3,
                V0.Obj(("turn", 1), ("step", 1), ("chunk", V0.Obj(("type", "usage")))),
                ("sourceEventSeqs", V0.Arr(V0.Arr(2, 3), 1)))));

        Assert.Equal("sourceEventSeqs ranges must be strictly increasing", error.Message);
    }

    [Fact]
    public void RejectsSourceEventSeqRangeBeyondItsOwnEventSeq()
    {
        var error = Assert.Throws<SessionFormatException>(() => V0.Decode(
            ReleasedV0Codecs.V0,
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1)), ("sourceEventSeqs", V0.Arr(V0.Arr(0, 9))))));

        Assert.Equal("sourceEventSeqs range exceeds its event seq", error.Message);
    }
}
