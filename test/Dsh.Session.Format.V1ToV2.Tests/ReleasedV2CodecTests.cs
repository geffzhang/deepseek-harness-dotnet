namespace Dsh.Session.Format.V1ToV2.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;

/// <summary>v2 物理编解码器（上游 <c>codec.spec.ts</c>）。</summary>
public sealed class ReleasedV2CodecTests
{
    private static SessionFormatEvent Feedback(long seq) =>
        V2.Event("feedback/record", seq, seq + 1, V2.Obj(("text", new SessionJsonString($"feedback-{seq}"))));

    private static SessionFormatEvent UserMessage(long seq, params long[] sources)
    {
        (string, SessionJsonValue)[] extra = sources.Length == 0
            ? [("surfaceOp", new SessionJsonString("append"))]
            : [("surfaceOp", new SessionJsonString("append")), ("sourceEventSeqs", V2.Arr([.. sources.Select(SessionJsonNumber.Of)]))];
        return V2.Event("user/message", seq, seq + 1, V2.UserMessage($"user-{seq}"), extra);
    }

    private static SessionFormatEvent TurnEnd(long seq, long time) =>
        V2.Event("turn/end", seq, time, V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("reason", V2.Obj(("kind", new SessionJsonString("completed"))))));

    private static SessionFormatArtifact Decode(
        SessionJsonValue header,
        SessionFormatRecovery recovery,
        params SessionJsonValue[] rows)
    {
        var decoder = ReleasedV2SessionFormatCodec.Instance.CreateDecoder(header, recovery);
        var collector = new SessionFormatEventCollector();
        foreach (var row in rows)
        {
            decoder.DecodeRow(row, collector);
        }

        return new SessionFormatArtifact(decoder.Header, decoder.Finish(collector), collector.Values);
    }

    private static SessionFormatArtifact Decode(SessionJsonValue header, params SessionJsonValue[] rows) =>
        Decode(header, SessionFormatRecovery.Strict, rows);

    [Fact]
    public void RoundTripsMinimalAndCompleteHeaderImages()
    {
        var minimal = V2.PhysicalV2Header();
        Assert.Equal(2, ReleasedV2SessionFormatCodec.Instance.Version);

        var decodedMinimal = ReleasedV2SessionFormatCodec.Instance.DecodeHeader(minimal);
        Assert.Equal(2, decodedMinimal.Version);
        Assert.Equal("codec", decodedMinimal.Id);
        Assert.Equal(1, decodedMinimal.CreatedAt);
        Assert.False(decodedMinimal.IsSeeded);
        Assert.Equal(0, decodedMinimal.DelegationDepth);
        Assert.Equal(5, decodedMinimal.Count);

        var full = V2.PhysicalV2Header(
            cwd: "/work",
            parentSession: "parent",
            origin: "subagent",
            agentPreset: "default");
        var decodedFull = ReleasedV2SessionFormatCodec.Instance.DecodeHeader(full);
        Assert.Equal("/work", decodedFull.Cwd.Value);
        Assert.Equal("parent", decodedFull.ParentSession.Value);
        Assert.Equal("subagent", decodedFull.Origin.Value);
        Assert.Equal("default", decodedFull.AgentPreset.Value);

        // 键序是契约：它一路走到下次写出的字节里。
        Assert.Equal(
            "{\"version\":2,\"id\":\"codec\",\"createdAt\":1,\"cwd\":\"/work\",\"parentSession\":\"parent\","
            + "\"isSeeded\":false,\"origin\":\"subagent\",\"delegationDepth\":0,\"agentPreset\":\"default\"}",
            SessionJsonText.Render(decodedFull));

        var encodedMinimal = ReleasedV2SessionFormatCodec.Instance.EncodeHeader(decodedMinimal, 0);
        Assert.True(encodedMinimal.DeepEquals(minimal));
        Assert.Equal(
            "{\"type\":\"session\",\"version\":2,\"id\":\"codec\",\"createdAt\":1,\"isSeeded\":false,\"delegationDepth\":0}",
            SessionJsonText.Render(encodedMinimal));

        var encodedFull = ReleasedV2SessionFormatCodec.Instance.EncodeHeader(decodedFull, 0);
        Assert.True(encodedFull.DeepEquals(full));

        var failure = Assert.Throws<SessionFormatException>(
            () => ReleasedV2SessionFormatCodec.Instance.EncodeHeader(decodedMinimal, 1));
        Assert.Contains("unseeded", failure.Message);
        Assert.Contains("inherited events", failure.Message);
    }

    [Fact]
    public void RejectsMalformedPhysicalHeaderShapes()
    {
        var minimal = V2.PhysicalV2Header();
        var notObjects = new SessionJsonValue[] { SessionJsonNull.Instance, V2.Arr(), new SessionJsonString("session") };
        foreach (var candidate in notObjects)
        {
            Assert.Contains(
                "must be an object",
                Assert.Throws<SessionFormatException>(
                    () => ReleasedV2SessionFormatCodec.Instance.DecodeHeader(candidate)).Message);
        }

        Assert.Contains(
            "lacks id",
            Assert.Throws<SessionFormatException>(
                () => ReleasedV2SessionFormatCodec.Instance.DecodeHeader(Remove(minimal, "id"))).Message);
    }

    [Fact]
    public void RejectsPhysicalHeaderFieldDrift()
    {
        var minimal = V2.PhysicalV2Header();
        var cases = new (SessionJsonValue Header, string Expected)[]
        {
            (With(minimal, "seedLength", SessionJsonNumber.Of(0)), "unexpected field seedLength"),
            (With(minimal, "type", new SessionJsonString("other")), "expected released v2"),
            (With(minimal, "version", SessionJsonNumber.Of(1)), "expected released v2"),
            (With(minimal, "id", SessionJsonNumber.Of(1)), "id must be a string"),
            (With(minimal, "createdAt", SessionJsonNumber.Of(-1)), "createdAt"),
            (With(minimal, "delegationDepth", SessionJsonNumber.Of(-1)), "delegationDepth"),
            (With(minimal, "isSeeded", SessionJsonNumber.Of(0)), "isSeeded must be boolean"),
            (With(minimal, "cwd", SessionJsonNumber.Of(1)), "cwd must be a string"),
            (With(minimal, "cwd", new SessionJsonString("relative")), "cwd must be absolute"),
            (With(minimal, "parentSession", SessionJsonNumber.Of(1)), "parentSession must be a string"),
            (With(minimal, "agentPreset", SessionJsonNumber.Of(1)), "agentPreset must be a string"),
            (With(minimal, "origin", new SessionJsonString("user")), "origin must be \"subagent\""),
        };

        foreach (var (header, expected) in cases)
        {
            Assert.Contains(
                expected,
                Assert.Throws<SessionFormatException>(
                    () => ReleasedV2SessionFormatCodec.Instance.DecodeHeader(header)).Message);
        }
    }

    [Fact]
    public void CompactsScalarPairAndLongRunSourceEventReferences()
    {
        var source = V2.Artifact(
            [Feedback(0), UserMessage(1, 0), UserMessage(2, 0, 1), UserMessage(3, 0, 1, 2)],
            header: V2Header());

        var stored = source.Events
            .Select(@event => ReleasedV2SessionFormatCodec.Instance.EncodeEvent(@event))
            .ToArray();

        Assert.Null(stored[0].Get("sourceEventSeqs"));
        Assert.True(stored[1].Get("sourceEventSeqs")!.DeepEquals(V2.Arr(SessionJsonNumber.Of(0))));
        Assert.True(stored[2].Get("sourceEventSeqs")!.DeepEquals(V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(1))));
        Assert.True(stored[3].Get("sourceEventSeqs")!.DeepEquals(
            V2.Arr(V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(2)))));

        var decoded = Decode(V2.PhysicalV2Header(), stored);
        for (var index = 0; index < source.Events.Count; index++)
        {
            Assert.True(source.Events[index].DeepEquals(decoded.Events[index]));
        }
    }

    [Fact]
    public void KeepsNonMonotonicSourceEventReferencesScalarOnly()
    {
        long[] sourceEventSeqs = [4, 5, 1, 2, 3];
        var source = V2.Artifact(
            [
                Feedback(0), Feedback(1), Feedback(2), Feedback(3), Feedback(4), Feedback(5),
                UserMessage(6, sourceEventSeqs),
            ],
            header: V2Header());

        var stored = ReleasedV2SessionFormatCodec.Instance.EncodeEvent(source.Events[6]).Get("sourceEventSeqs");
        Assert.True(stored!.DeepEquals(V2.Arr([.. sourceEventSeqs.Select(SessionJsonNumber.Of)])));

        var decoded = Decode(
            V2.PhysicalV2Header(),
            [.. source.Events.Select(ReleasedV2SessionFormatCodec.Instance.EncodeEvent)]);
        Assert.True(decoded.Events[6].Get("sourceEventSeqs")!.DeepEquals(stored));
    }

    [Fact]
    public void KeepsPhysicalCodecVocabularyNeutral()
    {
        var source = new SessionFormatEvent[]
        {
            V2.Event("external/required", 0, 1, V2.Obj(("retained", SessionJsonBoolean.True))),
            V2.Event("external/ignorable", 1, 2, V2.Obj(("retained", SessionJsonBoolean.True)),
                ("ignorable", SessionJsonBoolean.True)),
            V2.Event("turn/start", 2, 3, V2.Obj(("turn", SessionJsonNumber.Of(1)),
                ("postReleaseMember", SessionJsonBoolean.True))),
        };

        var decoded = Decode(
            V2.PhysicalV2Header(),
            [.. source.Select(ReleasedV2SessionFormatCodec.Instance.EncodeEvent)]);
        for (var index = 0; index < source.Length; index++)
        {
            Assert.True(source[index].DeepEquals(decoded.Events[index]));
        }
    }

    [Fact]
    public void ExpandsMixedStoredRangesAndKeepsDescendingScalars()
    {
        var stored = new SessionJsonValue[]
        {
            Feedback(0),
            Feedback(1),
            Feedback(2),
            Feedback(3),
            Feedback(4),
            V2.Event(
                "user/message",
                5,
                6,
                V2.UserMessage(),
                ("surfaceOp", new SessionJsonString("append")),
                ("sourceEventSeqs", V2.Arr(V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(2)), SessionJsonNumber.Of(4)))),
        };

        var decoded = Decode(V2.PhysicalV2Header(), stored);
        Assert.Equal(6, decoded.Events.Count);
        Assert.True(decoded.Events[5].Get("sourceEventSeqs")!.DeepEquals(
            V2.Arr(
                SessionJsonNumber.Of(0),
                SessionJsonNumber.Of(1),
                SessionJsonNumber.Of(2),
                SessionJsonNumber.Of(4))));

        var descending = Decode(
            V2.PhysicalV2Header(),
            Feedback(0),
            Feedback(1),
            V2.Event(
                "user/message",
                2,
                3,
                V2.UserMessage(),
                ("surfaceOp", new SessionJsonString("append")),
                ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(1), SessionJsonNumber.Of(0)))));
        Assert.True(descending.Events[2].Get("sourceEventSeqs")!.DeepEquals(
            V2.Arr(SessionJsonNumber.Of(1), SessionJsonNumber.Of(0))));
    }

    [Fact]
    public void RejectsMalformedStoredSourceEventRanges()
    {
        var cases = new (SessionJsonValue Sources, string Expected)[]
        {
            (new SessionJsonString("bad"), "must be an array"),
            (V2.Arr(SessionJsonNumber.Of(-1)), "sourceEventSeqs member"),
            (V2.Arr(V2.Arr(SessionJsonNumber.Of(0))), "must be a [start, end] pair"),
            (V2.Arr(V2.Arr(SessionJsonNumber.Of(-1), SessionJsonNumber.Of(0))), "range start"),
            (V2.Arr(V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(-1))), "range end"),
            (V2.Arr(V2.Arr(SessionJsonNumber.Of(2), SessionJsonNumber.Of(1))), "range exceeds"),
            (V2.Arr(V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(4))), "range exceeds"),
            (V2.Arr(
                SessionJsonNumber.Of(0),
                SessionJsonNumber.Of(1),
                SessionJsonNumber.Of(2),
                V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(1))), "range exceeds"),
            (V2.Arr(SessionJsonNumber.Of(4)), "unique earlier"),
            (V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(0)), "unique earlier"),
            (V2.Arr(V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(1)), SessionJsonNumber.Of(1)), "unique earlier"),
            (V2.Arr(SessionJsonNumber.Of(3), V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(2))), "strictly increasing"),
        };

        foreach (var (sources, expected) in cases)
        {
            var rows = new SessionJsonValue[]
            {
                Feedback(0), Feedback(1), Feedback(2), Feedback(3),
                V2.Event(
                    "user/message",
                    4,
                    5,
                    V2.UserMessage(),
                    ("surfaceOp", new SessionJsonString("append")),
                    ("sourceEventSeqs", sources)),
            };
            Assert.Contains(expected, Assert.Throws<SessionFormatException>(
                () => Decode(V2.PhysicalV2Header(), rows)).Message);
        }
    }

    [Fact]
    public void ContainsRowFailuresInARecoverableTail()
    {
        Assert.Single(Decode(
            V2.PhysicalV2Header(),
            SessionFormatRecovery.Recoverable,
            Feedback(0),
            SessionJsonNull.Instance).Events);
        Assert.Single(Decode(
            V2.PhysicalV2Header(),
            SessionFormatRecovery.Recoverable,
            Feedback(0),
            V2.Arr()).Events);
        Assert.Empty(Decode(
            V2.PhysicalV2Header(),
            SessionFormatRecovery.Recoverable,
            SessionJsonNull.Instance,
            V2.Arr(),
            Feedback(0)).Events);
    }

    [Fact]
    public void RefusesMalformedStrictRowsStrictGapsAndTerminalRecoverableTails()
    {
        Assert.Contains(
            "row 0",
            Assert.Throws<SessionFormatException>(
                () => Decode(V2.PhysicalV2Header(), SessionJsonNull.Instance)).Message);
        Assert.Contains(
            "seq gap",
            Assert.Throws<SessionFormatException>(
                () => Decode(V2.PhysicalV2Header(), Feedback(1))).Message);
        Assert.Contains(
            "seq gap",
            Assert.Throws<SessionFormatException>(
                () => Decode(V2.PhysicalV2Header(), SessionFormatRecovery.Recoverable, TurnEnd(1, 1))).Message);
        Assert.Contains(
            "row 0",
            Assert.Throws<SessionFormatException>(
                () => Decode(V2.PhysicalV2Header(), SessionFormatRecovery.Recoverable, SessionJsonNull.Instance, TurnEnd(0, 1))).Message);
        Assert.Contains(
            "unexpected field extra",
            Assert.Throws<SessionFormatException>(() => Decode(
                V2.PhysicalV2Header(),
                V2.Event(
                    "feedback/record",
                    0,
                    1,
                    V2.Obj(("text", new SessionJsonString("x"))),
                    ("extra", SessionJsonBoolean.True)))).Message);
        Assert.Contains(
            "lacks required field data",
            Assert.Throws<SessionFormatException>(() => Decode(
                V2.PhysicalV2Header(),
                V2.Obj(
                    ("type", new SessionJsonString("feedback/record")),
                    ("seq", SessionJsonNumber.Of(0)),
                    ("time", SessionJsonNumber.Of(1))))).Message);
        Assert.Contains(
            "type must be a string",
            Assert.Throws<SessionFormatException>(() => Decode(
                V2.PhysicalV2Header(),
                V2.Obj(
                    ("type", SessionJsonNumber.Of(1)),
                    ("seq", SessionJsonNumber.Of(0)),
                    ("time", SessionJsonNumber.Of(1)),
                    ("data", V2.Obj())))).Message);
        Assert.Contains(
            "ignorable must be true",
            Assert.Throws<SessionFormatException>(() => Decode(
                V2.PhysicalV2Header(),
                V2.Event(
                    "feedback/record",
                    0,
                    1,
                    V2.Obj(("text", new SessionJsonString("x"))),
                    ("ignorable", SessionJsonBoolean.False)))).Message);
    }

    [Fact]
    public void KeepsPrefixBeforeRecoverableNonTerminalGap()
    {
        var decoded = Decode(
            V2.PhysicalV2Header(),
            SessionFormatRecovery.Recoverable,
            Feedback(0),
            Feedback(3),
            Feedback(1));
        Assert.Single(decoded.Events);
        Assert.True(decoded.Events[0].DeepEquals(Feedback(0)));
    }

    [Fact]
    public void DerivesTheLastTaggedSeedMarkerAndRejectsLineageDisagreements()
    {
        var seeded = V2.PhysicalV2Header(id: "seeded", isSeeded: true);
        var markers = new SessionJsonValue[]
        {
            V2.Event("session/end-seed", 0, 1, V2.Obj(("inherited", SessionJsonBoolean.True))),
            V2.Event("session/end-seed", 1, 2, V2.Obj()),
            V2.Event("session/end-seed", 2, 3, V2.Obj(("inherited", SessionJsonBoolean.True))),
        };

        Assert.Equal(2, Decode(seeded, markers).InheritedEventCount);
        Assert.Equal(0, Decode(seeded, markers[0]).InheritedEventCount);
        Assert.Contains(
            "lacks an inherited end-seed marker",
            Assert.Throws<SessionFormatException>(() => Decode(seeded)).Message);
        Assert.Contains(
            "unseeded Session contains an inherited end-seed marker",
            Assert.Throws<SessionFormatException>(() => Decode(V2.PhysicalV2Header(), markers[0])).Message);
        Assert.Contains(
            "must be an object",
            Assert.Throws<SessionFormatException>(
                () => Decode(seeded, V2.Event("session/end-seed", 0, 1, SessionJsonNull.Instance))).Message);
    }

    private static SessionFormatHeader V2Header() =>
        new(
        [
            new("version", SessionJsonNumber.Of(2)),
            new("id", new SessionJsonString("codec")),
            new("createdAt", SessionJsonNumber.Of(1)),
            new("isSeeded", SessionJsonBoolean.False),
            new("delegationDepth", SessionJsonNumber.Of(0)),
        ]);

    private static SessionJsonObject Remove(SessionJsonObject source, string key) =>
        new([.. source.Entries.Where(entry => entry.Key != key)]);

    private static SessionJsonObject With(SessionJsonObject source, string key, SessionJsonValue value) =>
        source.With(key, value);
}
