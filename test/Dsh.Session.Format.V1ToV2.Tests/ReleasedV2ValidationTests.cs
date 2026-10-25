namespace Dsh.Session.Format.V1ToV2.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;

/// <summary>已发布 v2 的头、信封与关系校验（上游 <c>validation.spec.ts</c>）。</summary>
public sealed class ReleasedV2ValidationTests
{
    private static SessionJsonObject TextBlock() =>
        V2.Obj(("type", new SessionJsonString("text")), ("text", new SessionJsonString("hello")));

    private static SessionJsonObject Usage() =>
        V2.Obj(("inputTokens", SessionJsonNumber.Of(3)), ("outputTokens", SessionJsonNumber.Of(2)));

    private static SessionJsonObject ReplayState() =>
        V2.Obj(
            ("response", V2.Obj(("id", new SessionJsonString("response")))),
            ("blocks", V2.Arr(new SessionJsonString("text-meta"))));

    private static SessionJsonObject UserData(string id = "user") =>
        V2.Obj(
            ("id", new SessionJsonString(id)),
            ("role", new SessionJsonString("user")),
            ("content", V2.Arr(TextBlock())),
            ("source", V2.Obj(("kind", new SessionJsonString("user")))));

    private static SessionJsonObject AssistantData(
        SessionJsonValue? content = null,
        SessionJsonValue? stream = null,
        SessionJsonValue? usage = null,
        SessionJsonValue? replayState = null,
        bool interrupted = false,
        bool omitUsage = false,
        bool omitReplay = false) =>
        V2.AssistantData(
            content ?? V2.Arr(TextBlock()),
            stream ?? DefaultStream(),
            omitUsage ? null : usage ?? Usage(),
            omitReplay ? null : replayState ?? ReplayState(),
            interrupted);

    private static SessionJsonArray DefaultStream() =>
        V2.Arr(
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(3)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("hello")))),
            V2.Obj(
                ("type", new SessionJsonString("chunk")),
                ("time", SessionJsonNumber.Of(4)),
                ("chunk", V2.Obj(("type", new SessionJsonString("usage")), ("usage", Usage())))),
            V2.Obj(
                ("type", new SessionJsonString("chunk")),
                ("time", SessionJsonNumber.Of(5)),
                ("chunk", V2.Obj(
                    ("type", new SessionJsonString("finish")),
                    ("reason", V2.Obj(("kind", new SessionJsonString("stop")))),
                    ("replayState", ReplayState())))));

    private static SessionJsonObject ToolResultData(bool includeMeta)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("turn", SessionJsonNumber.Of(1)),
            new("step", SessionJsonNumber.Of(1)),
            new("message", V2.Obj(
                ("id", new SessionJsonString("tool")),
                ("role", new SessionJsonString("user")),
                ("content", V2.Arr(V2.Obj(
                    ("type", new SessionJsonString("tool-result")),
                    ("toolCallId", new SessionJsonString("call")),
                    ("content", V2.Arr(TextBlock())),
                    ("isError", SessionJsonBoolean.False)))),
                ("source", V2.Obj(
                    ("kind", new SessionJsonString("tool")),
                    ("callId", new SessionJsonString("call")))))),
        };
        if (includeMeta)
        {
            entries.Add(new("meta", V2.Obj(("durable", SessionJsonBoolean.True))));
        }

        return new SessionJsonObject(entries);
    }

    private static SessionFormatArtifact Artifact(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? header = null,
        long inheritedEventCount = 0) =>
        new(header ?? V2Header(), inheritedEventCount, events);

    private static SessionFormatHeader V2Header(string id = "validation", bool isSeeded = false) =>
        new(
        [
            new("version", SessionJsonNumber.Of(2)),
            new("id", new SessionJsonString(id)),
            new("createdAt", SessionJsonNumber.Of(1)),
            new("isSeeded", SessionJsonBoolean.Of(isSeeded)),
            new("delegationDepth", SessionJsonNumber.Of(0)),
        ]);

    private static SessionFormatArtifact AssistantLifecycle(string type, SessionJsonValue data) =>
        Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            type == "assistant/message"
                ? V2.Event(type, 2, 3, data, ("surfaceOp", new SessionJsonString("append")))
                : V2.Event(type, 2, 3, data),
            V2.Event("step/end", 3, 4, V2.Obj(("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 4, 5, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ]);

    [Fact]
    public void AcceptsMinimalAndCompleteLogicalHeaders()
    {
        V2TestValidation.AssertReleasedV2Header(V2Header());
        V2TestValidation.AssertReleasedV2Header(new SessionFormatHeader(
        [
            new("version", SessionJsonNumber.Of(2)),
            new("id", new SessionJsonString("validation")),
            new("createdAt", SessionJsonNumber.Of(1)),
            new("cwd", new SessionJsonString("/work")),
            new("parentSession", new SessionJsonString("parent")),
            new("isSeeded", SessionJsonBoolean.False),
            new("origin", new SessionJsonString("subagent")),
            new("delegationDepth", SessionJsonNumber.Of(0)),
            new("agentPreset", new SessionJsonString("default")),
        ]));
    }

    [Fact]
    public void RejectsExactLogicalHeaderDrift()
    {
        var minimal = new SessionJsonObject(V2Header().Entries);
        var cases = new (SessionJsonValue Header, string Expected)[]
        {
            (SessionJsonNull.Instance, "must be an object"),
            (V2.Arr(), "must be an object"),
            (new SessionJsonString("header"), "must be an object"),
            (new SessionJsonObject([.. minimal.Entries.Where(entry => entry.Key != "id")]), "lacks required field id"),
            (minimal.With("extra", SessionJsonBoolean.True), "unexpected field extra"),
            (minimal.With("version", SessionJsonNumber.Of(1)), "expected format v2"),
            (minimal.With("id", SessionJsonNumber.Of(1)), "id must be a string"),
            (minimal.With("createdAt", SessionJsonNumber.Of(-1)), "createdAt"),
            (minimal.With("delegationDepth", SessionJsonNumber.Of(-1)), "delegationDepth"),
            (minimal.With("isSeeded", SessionJsonNumber.Of(1)), "isSeeded must be boolean"),
            (minimal.With("cwd", SessionJsonNumber.Of(1)), "cwd must be absolute"),
            (minimal.With("cwd", new SessionJsonString("relative")), "cwd must be absolute"),
            (minimal.With("parentSession", SessionJsonNumber.Of(1)), "parentSession must be a string"),
            (minimal.With("agentPreset", SessionJsonNumber.Of(1)), "agentPreset must be a string"),
            (minimal.With("origin", new SessionJsonString("parent")), "origin must be \"subagent\""),
        };

        foreach (var (header, expected) in cases)
        {
            Assert.Contains(expected, Assert.ThrowsAny<SessionFormatException>(
                () => V2TestValidation.AssertReleasedV2Header(header)).Message);
        }
    }

    [Fact]
    public void AcceptsEmptyArtifactsAndOrdinaryLogEventsWithATrueIgnorableMarker()
    {
        V2TestValidation.AssertReleasedV2Artifact(Artifact([]));
        V2TestValidation.AssertReleasedV2Artifact(Artifact(
        [
            V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("feedback"))),
                ("ignorable", SessionJsonBoolean.True)),
        ]));
    }

    [Fact]
    public void PreservesTheReferencedSessionGenerationAcrossContainingLogMigration()
    {
        SessionFormatArtifact Containing(long capturedFormatVersion) => Artifact(
        [
            V2.Event(
                "user/message",
                0,
                1,
                V2.Obj(
                    ("id", new SessionJsonString("reference")),
                    ("role", new SessionJsonString("user")),
                    ("content", V2.Arr(TextBlock())),
                    ("source", V2.Obj(
                        ("kind", new SessionJsonString("session-reference")),
                        ("form", new SessionJsonString("recall")),
                        ("version", SessionJsonNumber.Of(1)),
                        ("references", V2.Arr(V2.Obj(
                            ("sessionId", new SessionJsonString("source")),
                            ("label", new SessionJsonString("Source")),
                            ("capturedFormatVersion", SessionJsonNumber.Of(capturedFormatVersion)),
                            ("capturedThroughSeq", SessionJsonNumber.Of(0)),
                            ("compacted", SessionJsonBoolean.False),
                            ("originalMessages", SessionJsonNumber.Of(1)),
                            ("retainedMessages", SessionJsonNumber.Of(1)),
                            ("omittedMessages", SessionJsonNumber.Of(0)),
                            ("omittedBytes", SessionJsonNumber.Of(0)),
                            ("truncated", SessionJsonBoolean.False),
                            ("inputIndex", SessionJsonNumber.Of(0)))))))),
                ("surfaceOp", new SessionJsonString("append"))),
        ]);

        V2TestValidation.AssertReleasedV2Artifact(Containing(1));
        V2TestValidation.AssertReleasedV2Artifact(Containing(2));
        Assert.Contains("capturedFormatVersion", Assert.ThrowsAny<SessionFormatException>(
            () => V2TestValidation.AssertReleasedV2Artifact(Containing(0))).Message);
        Assert.Contains("capturedFormatVersion", Assert.ThrowsAny<SessionFormatException>(
            () => V2TestValidation.AssertReleasedV2Artifact(Containing(3))).Message);
    }

    [Fact]
    public void RejectsExactEventOrPayloadDrift()
    {
        var cases = new (SessionFormatArtifact Artifact, string Expected)[]
        {
            (Artifact([], inheritedEventCount: 1), "exceeds its events"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("x"))))],
                inheritedEventCount: 1), "unseeded"),
            (Artifact([V2.Event("external/unknown", 0, 1, V2.Obj(),
                ("ignorable", SessionJsonBoolean.True))]), "unknown event type"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("x"))),
                ("surfaceOp", new SessionJsonString("append")))]), "unexpected field surfaceOp"),
            (Artifact([V2.Event("user/message", 0, 1, UserData(),
                ("surfaceOp", new SessionJsonString("append")), ("extra", SessionJsonBoolean.True))]), "unexpected field extra"),
            (Artifact([V2.Event("feedback/record", 1, 2, V2.Obj(("text", new SessionJsonString("x"))))]), "not dense"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("x"))),
                ("ignorable", SessionJsonBoolean.False))]), "ignorable must be true"),
            (Artifact([V2.Event("feedback/record", 0, 1, SessionJsonNull.Instance)]), "data must be an object"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj())]), "lacks required field text"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj(
                ("text", new SessionJsonString("x")), ("extra", SessionJsonBoolean.True)))]), "unexpected field extra"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString(string.Empty))))]),
                "non-empty string"),
        };

        foreach (var (artifact, expected) in cases)
        {
            Assert.Contains(expected, Assert.ThrowsAny<SessionFormatException>(
                () => V2TestValidation.AssertReleasedV2Artifact(artifact)).Message);
        }
    }

    [Fact]
    public void RejectsProductionArtifactDriftBeforePayloadRestoration()
    {
        var known = ReleasedV2EventDispositions.Types.ToHashSet(StringComparer.Ordinal);
        var cases = new (SessionFormatArtifact Artifact, string Expected)[]
        {
            (Artifact([], inheritedEventCount: 1), "exceeds its events"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("x"))))],
                inheritedEventCount: 1), "unseeded"),
            (Artifact([V2.Event("feedback/record", 1, 2, V2.Obj(("text", new SessionJsonString("x"))))]), "not dense"),
            (Artifact([V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("x"))),
                ("ignorable", SessionJsonBoolean.False))]), "ignorable must be true"),
        };

        foreach (var (artifact, expected) in cases)
        {
            Assert.Contains(expected, Assert.ThrowsAny<SessionFormatException>(
                () => ReleasedV2Validation.RestoreReleasedV2Artifact(artifact, known)).Message);
        }
    }

    [Fact]
    public void ValidatesPresentAndAbsentOpaquePayloadMembersBeforeRelationshipChecks()
    {
        foreach (var includeMeta in new[] { false, true })
        {
            var artifact = Artifact(
            [
                V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
                V2.Event("step/start", 1, 2, V2.Obj(("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
                V2.Event("tool/result", 2, 3, ToolResultData(includeMeta), ("surfaceOp", new SessionJsonString("append"))),
            ]);
            Assert.Contains("no advertised tool lifecycle", Assert.ThrowsAny<SessionFormatException>(
                () => V2TestValidation.AssertReleasedV2Artifact(artifact)).Message);
        }
    }

    [Fact]
    public void AcceptsSuccessfulInterruptedLegacyEmptyAndFailedAttemptStreams()
    {
        V2TestValidation.AssertReleasedV2Artifact(AssistantLifecycle("assistant/message", AssistantData()));
        V2TestValidation.AssertReleasedV2Artifact(AssistantLifecycle("assistant/message", AssistantData(interrupted: true)));
        V2TestValidation.AssertReleasedV2Artifact(AssistantLifecycle(
            "assistant/message",
            AssistantData(content: V2.Arr(), stream: V2.Arr(), omitUsage: true, omitReplay: true)));
        V2TestValidation.AssertReleasedV2Artifact(AssistantLifecycle("assistant/attempt", V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("step", SessionJsonNumber.Of(1)),
            ("stream", V2.Arr(V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(3)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr(SessionJsonNumber.Of(1))),
                ("texts", V2.Arr(new SessionJsonString("a"), new SessionJsonString("b")))))))));
    }

    [Fact]
    public void RejectsInvalidEmbeddedStreamOrProjection()
    {
        var cases = new (SessionFormatArtifact Artifact, string Expected)[]
        {
            (AssistantLifecycle("assistant/attempt", V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)), ("stream", SessionJsonNull.Instance))),
                "invalid embedded stream"),
            (AssistantLifecycle("assistant/attempt", V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("step", SessionJsonNumber.Of(1)),
                ("stream", V2.Arr(V2.Obj(("type", new SessionJsonString("future"))))))),
                "invalid embedded stream"),
            (AssistantLifecycle("assistant/attempt", V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("step", SessionJsonNumber.Of(1)),
                ("stream", V2.Arr(V2.Obj(
                    ("type", new SessionJsonString("chunk")),
                    ("time", SessionJsonNumber.Of(3)),
                    ("chunk", V2.Obj(("type", new SessionJsonString("future"))))))))),
                "invalid embedded stream"),
            (AssistantLifecycle("assistant/attempt", V2.Obj(
                ("turn", SessionJsonNumber.Of(-1)), ("step", SessionJsonNumber.Of(1)), ("stream", V2.Arr()))), "turn"),
            (AssistantLifecycle("assistant/attempt", V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(-1)), ("stream", V2.Arr()))), "step"),
            (AssistantLifecycle("assistant/message", AssistantData(
                content: V2.Arr(V2.Obj(("type", new SessionJsonString("text")), ("text", new SessionJsonString("different")))))),
                "content disagrees"),
            (AssistantLifecycle("assistant/message", AssistantData(
                usage: V2.Obj(("inputTokens", SessionJsonNumber.Of(9)), ("outputTokens", SessionJsonNumber.Of(2))))),
                "usage disagrees"),
            (AssistantLifecycle("assistant/message", AssistantData(
                replayState: V2.Obj(
                    ("response", V2.Obj(("id", new SessionJsonString("different")))),
                    ("blocks", V2.Arr(new SessionJsonString("text-meta")))))),
                "replay state disagrees"),
        };

        foreach (var (artifact, expected) in cases)
        {
            Assert.Contains(expected, Assert.ThrowsAny<SessionFormatException>(
                () => V2TestValidation.AssertReleasedV2Artifact(artifact)).Message);
        }
    }

    [Fact]
    public void AcceptsTaggedSeededLineageAndAnOrdinaryUnseededMarker()
    {
        V2TestValidation.AssertReleasedV2Artifact(Artifact(
            [V2.Event("session/end-seed", 0, 1, V2.Obj(("inherited", SessionJsonBoolean.True)))],
            V2Header("seeded", isSeeded: true)));
        V2TestValidation.AssertReleasedV2Artifact(Artifact(
            [V2.Event("session/end-seed", 0, 1, V2.Obj())]));
    }

    [Fact]
    public void RejectsSeedLineageDisagreement()
    {
        var tagged = V2.Event("session/end-seed", 0, 1, V2.Obj(("inherited", SessionJsonBoolean.True)));
        var cases = new (SessionFormatArtifact Artifact, string Expected)[]
        {
            (Artifact([tagged], V2Header("seeded", isSeeded: true), inheritedEventCount: 1), "seeded header disagrees"),
            (Artifact([], V2Header("seeded", isSeeded: true)), "seeded header disagrees"),
            (Artifact([tagged]), "unseeded"),
            (Artifact([V2.Event("session/end-seed", 0, 1, V2.Obj(("inherited", SessionJsonBoolean.False)))]),
                "inherited must be true"),
        };

        foreach (var (artifact, expected) in cases)
        {
            Assert.Contains(expected, Assert.ThrowsAny<SessionFormatException>(
                () => V2TestValidation.AssertReleasedV2Artifact(artifact)).Message);
        }
    }

    [Fact]
    public void RejectsProductionSeedLineageDisagreement()
    {
        var known = ReleasedV2EventDispositions.Types.ToHashSet(StringComparer.Ordinal);
        Assert.Contains("seeded header disagrees", Assert.ThrowsAny<SessionFormatException>(
            () => ReleasedV2Validation.RestoreReleasedV2Artifact(
                Artifact([], V2Header("seeded", isSeeded: true)),
                known)).Message);
        Assert.Contains("unseeded", Assert.ThrowsAny<SessionFormatException>(
            () => ReleasedV2Validation.RestoreReleasedV2Artifact(
                Artifact([V2.Event("session/end-seed", 0, 1, V2.Obj(("inherited", SessionJsonBoolean.True)))]),
                known)).Message);
    }

    [Fact]
    public void AcceptsAppendAndExactReplacementSurfaceOperations()
    {
        V2TestValidation.AssertReleasedV2Artifact(Artifact(
            [V2.Event("user/message", 0, 1, UserData("one"), ("surfaceOp", new SessionJsonString("append")))]));
        V2TestValidation.AssertReleasedV2Artifact(Artifact(
        [
            V2.Event("user/message", 0, 1, UserData("one"), ("surfaceOp", new SessionJsonString("append"))),
            V2.Event(
                "user/message",
                1,
                2,
                UserData("two"),
                ("surfaceOp", V2.Obj(
                    ("op", new SessionJsonString("replace")),
                    ("start", SessionJsonNumber.Of(0)),
                    ("end", SessionJsonNumber.Of(0)))),
                ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(0)))),
        ]));
    }

    [Fact]
    public void RejectsInvalidSurfaceMetadataOrRelationships()
    {
        var feedback = V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("x"))));
        SessionFormatArtifact Surface(SessionFormatValueBuilder build) => Artifact([feedback, build(feedback)]);

        var cases = new (SessionFormatArtifact Artifact, string Expected)[]
        {
            (Artifact(
            [
                V2.Event("user/message", 0, 1, UserData(), ("surfaceOp", new SessionJsonString("append"))),
                V2.Event(
                    "assistant/message",
                    1,
                    2,
                    AssistantData(content: V2.Arr(), stream: V2.Arr(), omitUsage: true, omitReplay: true),
                    ("surfaceOp", new SessionJsonString("append")),
                    ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(0)))),
            ]), "obsolete chunk references"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", new SessionJsonString("append")),
                ("sourceEventSeqs", SessionJsonNumber.Of(0)))), "must be an array"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", new SessionJsonString("append")),
                ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(-1))))), "sourceEventSeqs member"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", new SessionJsonString("append")),
                ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(1))))), "unique earlier seqs"),
            (Artifact(
            [
                feedback,
                V2.Event("feedback/record", 1, 2, V2.Obj(("text", new SessionJsonString("y")))),
                V2.Event("user/message", 2, 3, UserData(), ("surfaceOp", new SessionJsonString("append")),
                    ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(0), SessionJsonNumber.Of(0)))),
            ]), "unique earlier seqs"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", new SessionJsonString("append")),
                ("sourceEventSeqs", V2.Arr()))), "must be non-empty"),
            (Artifact([V2.Event("user/message", 0, 1, UserData())]), "requires a surfaceOp"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", SessionJsonBoolean.True))),
                "surfaceOp must be a JSON object"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("replace")), ("start", SessionJsonNumber.Of(0)))))), "lacks required member \"end\""),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("replace")),
                ("start", SessionJsonNumber.Of(0)),
                ("end", SessionJsonNumber.Of(0)),
                ("extra", SessionJsonBoolean.True))))), "unexpected member \"extra\""),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("append")),
                ("start", SessionJsonNumber.Of(0)),
                ("end", SessionJsonNumber.Of(0)))))), "surfaceOp must replace"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("replace")),
                ("start", SessionJsonNumber.Of(-1)),
                ("end", SessionJsonNumber.Of(0)))))), "surface start"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("replace")),
                ("start", SessionJsonNumber.Of(0)),
                ("end", SessionJsonNumber.Of(-1)))))), "surface end"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("replace")),
                ("start", SessionJsonNumber.Of(1)),
                ("end", SessionJsonNumber.Of(0)))))), "invalid surface replacement"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("replace")),
                ("start", SessionJsonNumber.Of(0)),
                ("end", SessionJsonNumber.Of(1)))))), "invalid surface replacement"),
            (Surface(_ => V2.Event("user/message", 1, 2, UserData(), ("surfaceOp", V2.Obj(
                ("op", new SessionJsonString("replace")),
                ("start", SessionJsonNumber.Of(0)),
                ("end", SessionJsonNumber.Of(0)))), ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(0))))),
                "range is not on the current surface"),
        };

        foreach (var (artifact, expected) in cases)
        {
            Assert.Contains(expected, Assert.ThrowsAny<SessionFormatException>(
                () => V2TestValidation.AssertReleasedV2Artifact(artifact)).Message);
        }
    }

    [Fact]
    public void ReportsCrossEventRelationshipErrorsAfterExactLocalValidation()
    {
        Assert.Contains("no matching open turn", Assert.ThrowsAny<SessionFormatException>(
            () => V2TestValidation.AssertReleasedV2Artifact(Artifact(
            [
                V2.Event("turn/end", 0, 1, V2.Obj(
                    ("turn", SessionJsonNumber.Of(1)),
                    ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
            ]))).Message);
        Assert.Contains("throughSeq", Assert.ThrowsAny<SessionFormatException>(
            () => V2TestValidation.AssertReleasedV2Artifact(Artifact(
            [
                V2.Event("session-log-deepseek/delivery-accepted", 0, 1, V2.Obj(
                    ("sessionId", new SessionJsonString("other")),
                    ("throughSeq", SessionJsonNumber.Of(0)),
                    ("sessionFormatVersion", SessionJsonNumber.Of(2)))),
            ]))).Message);
    }

    [Fact]
    public void ReturnsTheSameValidatedArtifactAndPreservesSafeVocabularyExtensions()
    {
        var known = ReleasedV2EventDispositions.Types.ToHashSet(StringComparer.Ordinal);
        var empty = Artifact([]);
        Assert.Same(empty, ReleasedV2Validation.RestoreReleasedV2Artifact(empty, known));

        var ignorableExtension = Artifact(
            [V2.Event("external/ignorable", 0, 1, V2.Obj(("retained", SessionJsonBoolean.True)),
                ("ignorable", SessionJsonBoolean.True))]);
        Assert.Same(ignorableExtension, ReleasedV2Validation.RestoreReleasedV2Artifact(ignorableExtension, known));

        var installed = Artifact([V2.Event("external/installed", 0, 1, V2.Obj(("retained", SessionJsonBoolean.True)))]);
        var installedKnown = ReleasedV2EventDispositions.Types.Append("external/installed").ToHashSet(StringComparer.Ordinal);
        Assert.Same(installed, ReleasedV2Validation.RestoreReleasedV2Artifact(installed, installedKnown));

        var extendedPayload = Artifact([V2.Event("turn/start", 0, 1, V2.Obj(
            ("turn", SessionJsonNumber.Of(1)), ("postReleaseMember", SessionJsonBoolean.True)))]);
        Assert.Same(extendedPayload, ReleasedV2Validation.RestoreReleasedV2Artifact(extendedPayload, known));

        Assert.Contains("unknown event type", Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => ReleasedV2Validation.RestoreReleasedV2Artifact(
                Artifact([V2.Event("external/unknown", 0, 1, V2.Obj())]),
                known)).Message);
    }

    /// <summary>把"第二条事件"构造成"第一条之后的样子"，省掉重复写 <c>feedback</c>。</summary>
    /// <param name="first">第一条事件（目前未用，留给需要它序号的场景）。</param>
    /// <returns>第二条事件。</returns>
    private delegate SessionFormatEvent SessionFormatValueBuilder(SessionFormatEvent first);
}
