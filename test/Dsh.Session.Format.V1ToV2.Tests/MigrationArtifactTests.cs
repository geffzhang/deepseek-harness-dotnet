namespace Dsh.Session.Format.V1ToV2.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;

/// <summary>v1→v2 整条链的行为（上游 <c>migration.spec.ts</c> 的后十九块）。</summary>
/// <remarks>
/// <b>这里走完整的目录</b>：物理 v1 行 → 解码 → 迁移 → 当前格式校验。所以一条用例红了，
/// 可能是迁移算错，也可能是它产出的东西没过 v2 的校验——两种都算这条边的错，
/// 因为判据就是"读回来的东西自洽"。
/// </remarks>
public sealed class MigrationArtifactTests
{
    private static string Json(SessionJsonValue value) => SessionJsonText.Render(value);

    private static SessionFormatEvent Chunk(long seq, long time, SessionJsonValue chunk) =>
        V2.Event("assistant/chunk", seq, time, V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("step", SessionJsonNumber.Of(1)),
            ("chunk", chunk)));

    private static SessionJsonObject TextDelta(long index, string text) =>
        V2.Obj(
            ("type", new SessionJsonString("text-delta")),
            ("index", SessionJsonNumber.Of(index)),
            ("text", new SessionJsonString(text)));

    private static SessionJsonObject Finish(string kind) =>
        V2.Obj(
            ("type", new SessionJsonString("finish")),
            ("reason", V2.Obj(("kind", new SessionJsonString(kind)))));

    private static SessionJsonObject FinishError(SessionJsonObject failure) =>
        V2.Obj(
            ("type", new SessionJsonString("finish")),
            ("reason", V2.Obj(
                ("kind", new SessionJsonString("error")),
                ("failure", failure))));

    private static SessionJsonObject Failure(string code, string message) =>
        V2.Obj(("code", new SessionJsonString(code)), ("message", new SessionJsonString(message)));

    private static SessionJsonObject TextChunkRun(long time0, long[] gaps, params string[] texts) =>
        V2.Obj(
            ("type", new SessionJsonString("text-chunks")),
            ("time0", SessionJsonNumber.Of(time0)),
            ("index", SessionJsonNumber.Of(0)),
            ("dt", V2.Arr([.. gaps.Select(SessionJsonNumber.Of)])),
            ("texts", V2.Arr([.. texts.Select(text => (SessionJsonValue)new SessionJsonString(text))])));

    private static SessionJsonObject RawChunk(long time, SessionJsonValue chunk) =>
        V2.Obj(
            ("type", new SessionJsonString("chunk")),
            ("time", SessionJsonNumber.Of(time)),
            ("chunk", chunk));

    private static SessionFormatEvent Message(
        long seq,
        long time,
        SessionJsonValue data,
        long[]? sources = null,
        (string Key, SessionJsonValue Value)[]? extra = null)
    {
        var entries = new List<(string Key, SessionJsonValue Value)> { ("surfaceOp", new SessionJsonString("append")) };
        if (sources is not null)
        {
            entries.Add(("sourceEventSeqs", V2.Arr([.. sources.Select(SessionJsonNumber.Of)])));
        }

        if (extra is not null)
        {
            entries.AddRange(extra);
        }

        return V2.Event("assistant/message", seq, time, data, [.. entries]);
    }

    private static SessionJsonObject AssistantData(long turn, long step, SessionJsonValue message, SessionJsonValue? stream = null)
    {
        var entries = new List<(string Key, SessionJsonValue Value)>
        {
            ("turn", SessionJsonNumber.Of(turn)),
            ("step", SessionJsonNumber.Of(step)),
            ("message", message),
        };
        if (stream is not null)
        {
            entries.Add(("stream", stream));
        }

        return V2.Obj([.. entries]);
    }

    private static void AssertEvents(IReadOnlyList<SessionFormatEvent> expected, IReadOnlyList<SessionFormatEvent> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.Equal(Json(expected[index]), Json(actual[index]));
        }
    }

    private static void AssertArtifact(SessionFormatArtifact expected, SessionFormatArtifact actual)
    {
        Assert.True(actual.Header.DeepEquals(expected.Header));
        Assert.Equal(expected.InheritedEventCount, actual.InheritedEventCount);
        AssertEvents(expected.Events, actual.Events);
    }

    [Fact]
    public void EmbedsAnInterleavedSuccessfulStreamAndDenselyRemapsSurvivors()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 110, TextDelta(0, "hello")),
            V2.Event("feedback/record", 3, 111, V2.Obj(("text", new SessionJsonString("interleaved")))),
            Chunk(4, 120, Finish("stop")),
            Message(5, 121, AssistantData(1, 1, V2.Message(), null), [2, 4]),
            V2.Event("step/end", 6, 122, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 7, 123, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
            V2.Event("command/run", 8, 124, V2.Obj(
                ("commandId", new SessionJsonString("command-1")),
                ("name", new SessionJsonString("inspect")),
                ("source", V2.Obj(("kind", new SessionJsonString("user")))))),
            V2.Event("command/done", 9, 125, V2.Obj(
                ("commandId", new SessionJsonString("command-1")),
                ("kind", new SessionJsonString("success")),
                ("sourceEventSeq", SessionJsonNumber.Of(5)))),
        ], V2.V1Header("v1-success"));

        var expected = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("feedback/record", 2, 111, V2.Obj(("text", new SessionJsonString("interleaved")))),
            Message(3, 121, AssistantData(1, 1, V2.Message(), V2.Arr(
                TextChunkRun(110, [], "hello"),
                RawChunk(120, Finish("stop"))))),
            V2.Event("step/end", 4, 122, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 5, 123, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
            V2.Event("command/run", 6, 124, V2.Obj(
                ("commandId", new SessionJsonString("command-1")),
                ("name", new SessionJsonString("inspect")),
                ("source", V2.Obj(("kind", new SessionJsonString("user")))))),
            V2.Event("command/done", 7, 125, V2.Obj(
                ("commandId", new SessionJsonString("command-1")),
                ("kind", new SessionJsonString("success")),
                ("sourceEventSeq", SessionJsonNumber.Of(3)))),
        ], V2.V1Header("v1-success", createdAt: 1).WithVersion(2));

        AssertArtifact(expected, V2.Migrate(source));
    }

    [Fact]
    public void RetainsAFailedNoOutputAttemptWithoutFabricatingASurfaceMessage()
    {
        var failure = Failure("PROVIDER_ERROR", "provider failed");
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 110, TextDelta(0, "partial")),
            Chunk(3, 120, FinishError(failure)),
            V2.Event("step/end", 4, 121, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 5, 122, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(
                    ("kind", new SessionJsonString("error")),
                    ("error", failure))))),
        ], V2.V1Header("v1-failed"));

        var expected = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("assistant/attempt", 2, 120, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("step", SessionJsonNumber.Of(1)),
                ("stream", V2.Arr(
                    TextChunkRun(110, [], "partial"),
                    RawChunk(120, FinishError(failure)))))),
            V2.Event("step/end", 3, 121, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 4, 122, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(
                    ("kind", new SessionJsonString("error")),
                    ("error", failure))))),
        ], V2.V1Header("v1-failed").WithVersion(2));

        AssertArtifact(expected, V2.Migrate(source));
    }

    [Fact]
    public void SeparatesAnUnterminatedFailedPrefixFromARetriedAttemptInTheSameStep()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("request/header", 2, 102, V2.Obj(
                ("header", V2.Obj(("config", V2.Obj(
                    ("provider", new SessionJsonString("mock")),
                    ("model", new SessionJsonString("mock")))))),
                ("reason", new SessionJsonString("initial")))),
            Chunk(3, 110, TextDelta(0, "partial")),
            V2.Event("llm/retry", 4, 120, V2.Obj(
                ("retryId", new SessionJsonString("retry-1")),
                ("turn", SessionJsonNumber.Of(1)),
                ("step", SessionJsonNumber.Of(1)),
                ("provider", new SessionJsonString("mock")),
                ("mode", new SessionJsonString("normal")),
                ("policyKey", new SessionJsonString("default")),
                ("retry", SessionJsonNumber.Of(1)),
                ("maxRetries", SessionJsonNumber.Of(1)),
                ("delayMs", SessionJsonNumber.Of(0)),
                ("failure", Failure("SERVER", "retry")))),
            V2.Event("llm/retry-started", 5, 121, V2.Obj(
                ("retryId", new SessionJsonString("retry-1")),
                ("turn", SessionJsonNumber.Of(1)),
                ("step", SessionJsonNumber.Of(1)),
                ("retry", SessionJsonNumber.Of(1)))),
            Chunk(6, 130, TextDelta(0, "hello")),
            Chunk(7, 140, Finish("stop")),
            Message(8, 141, AssistantData(1, 1, V2.Message(), null), [6, 7]),
            V2.Event("step/end", 9, 142, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 10, 143, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-retry-prefix"));

        var attempts = V2.Migrate(source).Events
            .Where(candidate => candidate.Type.StartsWith("assistant/", StringComparison.Ordinal))
            .ToList();
        AssertEvents(
        [
            V2.Event("assistant/attempt", 3, 110, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("step", SessionJsonNumber.Of(1)),
                ("stream", V2.Arr(TextChunkRun(110, [], "partial"))))),
            Message(6, 141, AssistantData(1, 1, V2.Message(), V2.Arr(
                TextChunkRun(130, [], "hello"),
                RawChunk(140, Finish("stop"))))),
        ], attempts);
    }

    [Fact]
    public void MovesAndTagsTheSeededChildMarkerAfterCollapsingAnInheritedAttempt()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 110, TextDelta(0, "hello")),
            Chunk(3, 120, Finish("stop")),
            Message(4, 121, AssistantData(1, 1, V2.Message(), null), [2, 3]),
            V2.Event("step/end", 5, 122, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 6, 123, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
            V2.Event("session/end-seed", 7, 124, V2.Obj()),
        ], V2.V1Header("v1-seeded", isSeeded: true, parent: true), 7);

        var migrated = V2.Migrate(source);
        Assert.Equal(5, migrated.InheritedEventCount);
        Assert.Equal(
            Json(V2.Event("session/end-seed", 5, 124, V2.Obj(("inherited", SessionJsonBoolean.True)))),
            Json(migrated.Events[5]));
    }

    [Fact]
    public void InsertsTheTaggedMarkerForAnExplicitlyEmptyInheritedSeed()
    {
        var source = V2.Artifact([], V2.V1Header("v1-empty-seed", createdAt: 42, isSeeded: true, parent: true), 0);

        var expected = V2.Artifact(
            [V2.Event("session/end-seed", 0, 42, V2.Obj(("inherited", SessionJsonBoolean.True)))],
            V2.V1Header("v1-empty-seed", createdAt: 42, isSeeded: true, parent: true).WithVersion(2),
            0);

        AssertArtifact(expected, V2.Migrate(source));
    }

    [Fact]
    public void InsertsATaggedMarkerAfterARetainedNonEmptyInheritedPrefix()
    {
        var source = V2.Artifact(
            [V2.Event("feedback/record", 0, 9, V2.Obj(("text", new SessionJsonString("inherited"))))],
            V2.V1Header("v1-retained-seed", isSeeded: true, parent: true),
            1);

        var migrated = V2.Migrate(source);
        Assert.Equal(1, migrated.InheritedEventCount);
        Assert.Equal(2, migrated.Events.Count);
        Assert.Equal("feedback/record", migrated.Events[0].Type);
        Assert.Equal(0, migrated.Events[0].Seq);
        Assert.Equal(
            Json(V2.Event("session/end-seed", 1, 9, V2.Obj(("inherited", SessionJsonBoolean.True)))),
            Json(migrated.Events[1]));
    }

    [Fact]
    public void RefusesAV1MessageWhoseContentDisagreesWithItsCitedStream()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 110, TextDelta(0, "actual")),
            Chunk(3, 120, Finish("stop")),
            Message(4, 121, AssistantData(1, 1, V2.Message(
                V2.Arr(V2.Obj(
                    ("type", new SessionJsonString("text")),
                    ("text", new SessionJsonString("different")))))), [2, 3]),
            V2.Event("step/end", 5, 122, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 6, 123, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-disagreement"));

        Assert.Contains("message content disagrees with its embedded stream",
            Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(source)).Message);
    }

    [Fact]
    public void RefusesAnUndeclaredReferenceIntoTheLastConsumedChunkOfAFailedAttempt()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 100, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 101, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 110, TextDelta(0, "partial")),
            Chunk(3, 120, FinishError(Failure("UNKNOWN", "failed"))),
            V2.Event("step/end", 4, 121, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 5, 122, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(
                    ("kind", new SessionJsonString("error")),
                    ("error", Failure("UNKNOWN", "failed")))))),
            V2.Event("command/run", 6, 123, V2.Obj(
                ("commandId", new SessionJsonString("command-1")),
                ("name", new SessionJsonString("inspect")),
                ("source", V2.Obj(("kind", new SessionJsonString("user")))))),
            V2.Event("command/done", 7, 124, V2.Obj(
                ("commandId", new SessionJsonString("command-1")),
                ("kind", new SessionJsonString("success")),
                ("sourceEventSeq", SessionJsonNumber.Of(3)))),
        ], V2.V1Header("v1-consumed-reference"));

        Assert.Contains("command/done 7 sourceEventSeq targets consumed assistant/chunk 3",
            Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(source)).Message);
    }

    [Fact]
    public void RefusesAnUndeclaredV1EventEvenWhenItsEnvelopeSaysIgnorable()
    {
        var source = V2.Artifact(
            [V2.Event("external/info", 0, 100, V2.Obj(("text", new SessionJsonString("unknown"))),
                ("ignorable", SessionJsonBoolean.True))],
            V2.V1Header("v1-unknown"));

        Assert.Contains(
            "format v1 contains unknown event type \"external/info\" at seq 0",
            Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(source)).Message);
    }

    [Fact]
    public void RetainsALegacyMessageWithAbsentOrEmptySourceEventSeqsAsAnEmptyEmbeddedStream()
    {
        foreach (var sources in new long[]?[] { null, [] })
        {
            var source = V2.Artifact(
            [
                V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
                V2.Event("step/start", 1, 2, V2.Obj(
                    ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
                Message(2, 3, AssistantData(1, 1, V2.Message()), sources),
                V2.Event("step/end", 3, 4, V2.Obj(
                    ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
                V2.Event("turn/end", 4, 5, V2.Obj(
                    ("turn", SessionJsonNumber.Of(1)),
                    ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
            ], V2.V1Header($"v1-legacy-{sources?.Length.ToString() ?? "None"}"));

            var migrated = V2.Migrate(source).Events[2];
            Assert.Equal("assistant/message", migrated.Type);
            Assert.Equal("[]", Json(Assert.IsType<SessionJsonObject>(migrated.Data).Get("stream")!));
            Assert.Equal("append", (migrated.Get("surfaceOp") as SessionJsonString)?.Value);
        }
    }

    [Fact]
    public void RefusesMissingPartialOrReorderedSourceEventReferencesForAPresentV1Attempt()
    {
        static SessionFormatArtifact Build(long[]? sources) => V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 3, TextDelta(0, "hello")),
            Chunk(3, 4, Finish("stop")),
            Message(4, 5, AssistantData(1, 1, V2.Message()), sources),
            V2.Event("step/end", 5, 6, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header($"v1-source-event-references-{sources?.Length.ToString() ?? "None"}"));

        Assert.Contains("does not cite", Assert.ThrowsAny<SessionFormatException>(
            () => V2.Migrate(Build(null))).Message);
        Assert.Contains("complete ordered attempt", Assert.ThrowsAny<SessionFormatException>(
            () => V2.Migrate(Build([2]))).Message);
        Assert.Contains("complete ordered attempt", Assert.ThrowsAny<SessionFormatException>(
            () => V2.Migrate(Build([3, 2]))).Message);
    }

    [Fact]
    public void RejectsAMessageOutsideItsAttemptStepOrCitingAnotherPendingAttempt()
    {
        var afterClose = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 3, TextDelta(0, "hello")),
            Chunk(3, 4, Finish("stop")),
            V2.Event("step/end", 4, 5, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Message(5, 6, AssistantData(1, 1, V2.Message())),
            V2.Event("turn/end", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-final-validation"));

        var otherAttempt = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 3, TextDelta(0, "hello")),
            Chunk(3, 4, Finish("stop")),
            Message(4, 5, AssistantData(1, 2, V2.Message()), [2, 3]),
            V2.Event("step/end", 5, 6, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-final-validation"));

        foreach (var source in new[] { afterClose, otherAttempt })
        {
            Assert.Contains("does not match an open turn and step",
                Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(source)).Message);
        }
    }

    [Fact]
    public void RefusesALineageCutBetweenMembersOfOneInterleavedStream()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 3, TextDelta(0, "hello")),
            V2.Event("session/end-seed", 3, 4, V2.Obj()),
            Chunk(4, 5, Finish("stop")),
            Message(5, 6, AssistantData(1, 1, V2.Message(), null), [2, 4]),
            V2.Event("step/end", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 7, 8, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-split-cut", isSeeded: true, parent: true), 3);

        Assert.Contains("cut 3 splits one Assistant attempt",
            Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(source)).Message);
    }

    [Fact]
    public void RefusesALineageCutBetweenACompleteStreamAndItsCommittedMessage()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 3, TextDelta(0, "hello")),
            Chunk(3, 4, Finish("stop")),
            V2.Event("session/end-seed", 4, 5, V2.Obj()),
            Message(5, 6, AssistantData(1, 1, V2.Message(), null), [2, 3]),
            V2.Event("step/end", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 7, 8, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-message-split-cut", isSeeded: true, parent: true), 4);

        Assert.Contains("cut 4 splits one Assistant attempt",
            Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(source)).Message);
    }

    [Fact]
    public void KeepsReferencedSessionGenerationMetadataFrozen()
    {
        var reference = V2.Obj(
            ("id", new SessionJsonString("reference")),
            ("role", new SessionJsonString("user")),
            ("content", V2.Arr(V2.Obj(
                ("type", new SessionJsonString("text")),
                ("text", new SessionJsonString("question"))))),
            ("source", V2.Obj(
                ("kind", new SessionJsonString("session-reference")),
                ("form", new SessionJsonString("recall")),
                ("version", SessionJsonNumber.Of(1)),
                ("references", V2.Arr(V2.Obj(
                    ("sessionId", new SessionJsonString("source")),
                    ("label", new SessionJsonString("Source")),
                    ("capturedFormatVersion", SessionJsonNumber.Of(1)),
                    ("capturedThroughSeq", SessionJsonNumber.Of(7)),
                    ("compacted", SessionJsonBoolean.False),
                    ("originalMessages", SessionJsonNumber.Of(1)),
                    ("retainedMessages", SessionJsonNumber.Of(1)),
                    ("omittedMessages", SessionJsonNumber.Of(0)),
                    ("omittedBytes", SessionJsonNumber.Of(0)),
                    ("truncated", SessionJsonBoolean.False),
                    ("inputIndex", SessionJsonNumber.Of(0))))))));

        var source = V2.Artifact(
            [V2.Event("user/message", 0, 1, reference, ("surfaceOp", new SessionJsonString("append")))],
            V2.V1Header("v1-reference-generation"));

        var migrated = V2.Migrate(source).Events[0];
        Assert.Equal(Json(reference), Json(migrated.Data));
    }

    [Fact]
    public void RemapsSurfaceCompactionTitleAndOptionalCommandReferencesExplicitly()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("user/message", 1, 2, V2.UserMessage(), ("surfaceOp", new SessionJsonString("append"))),
            V2.Event("user/message", 2, 3, V2.Obj(
                ("id", new SessionJsonString("checkpoint")),
                ("role", new SessionJsonString("user")),
                ("content", V2.Arr(V2.Obj(
                    ("type", new SessionJsonString("text")),
                    ("text", new SessionJsonString("question"))))),
                ("source", V2.Obj(
                    ("kind", new SessionJsonString("plugin")),
                    ("plugin", new SessionJsonString("test"))))),
                ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(1))),
                ("surfaceOp", V2.Obj(
                    ("op", new SessionJsonString("replace")),
                    ("start", SessionJsonNumber.Of(1)),
                    ("end", SessionJsonNumber.Of(1))))),
            V2.Event("step/start", 3, 4, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(4, 5, TextDelta(0, "hello")),
            Chunk(5, 6, Finish("stop")),
            Message(6, 7, AssistantData(1, 1, V2.Message(), null), [4, 5]),
            V2.Event("step/end", 7, 8, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("compaction/prune", 8, 9, V2.Obj(
                ("shadowedRange", V2.Obj(
                    ("start", SessionJsonNumber.Of(2)),
                    ("end", SessionJsonNumber.Of(2)))),
                ("shadowedSeqs", V2.Arr(SessionJsonNumber.Of(2))),
                ("shadowedTokenCount", SessionJsonNumber.Of(1)))),
            V2.Event("session/title", 9, 10, V2.Obj(
                ("title", new SessionJsonString("Question")),
                ("messageSeqs", V2.Arr(SessionJsonNumber.Of(1))),
                ("source", V2.Obj(("kind", new SessionJsonString("fallback")))))),
            V2.Event("session/title-llm-request", 10, 11, V2.Obj(
                ("titleProvider", new SessionJsonString("title-1")),
                ("messageSeqs", V2.Arr(SessionJsonNumber.Of(1))),
                ("route", V2.Obj(
                    ("provider", new SessionJsonString("mock")),
                    ("model", new SessionJsonString("mock")))),
                ("system", new SessionJsonString("title")),
                ("messages", V2.Arr(V2.Obj(
                    ("id", new SessionJsonString("title-request")),
                    ("role", new SessionJsonString("user")),
                    ("content", V2.Arr(V2.Obj(
                        ("type", new SessionJsonString("text")),
                        ("text", new SessionJsonString(
                            "Generate the session title from this JSON array of human messages:\n"
                            + "[{\"seq\":1,\"text\":\"question\"}]"))))),
                    ("source", V2.Obj(
                        ("kind", new SessionJsonString("plugin")),
                        ("plugin", new SessionJsonString("dsh-session-title-llm"))))))),
                ("maxTokens", SessionJsonNumber.Of(20)))),
            V2.Event("command/run", 11, 12, V2.Obj(
                ("commandId", new SessionJsonString("without-source")),
                ("name", new SessionJsonString("inspect")),
                ("source", V2.Obj(("kind", new SessionJsonString("user")))))),
            V2.Event("command/done", 12, 13, V2.Obj(
                ("commandId", new SessionJsonString("without-source")),
                ("kind", new SessionJsonString("success")))),
            V2.Event("command/run", 13, 14, V2.Obj(
                ("commandId", new SessionJsonString("with-source")),
                ("name", new SessionJsonString("inspect")),
                ("source", V2.Obj(("kind", new SessionJsonString("user")))))),
            V2.Event("command/done", 14, 15, V2.Obj(
                ("commandId", new SessionJsonString("with-source")),
                ("kind", new SessionJsonString("success")),
                ("sourceEventSeq", SessionJsonNumber.Of(8)))),
            V2.Event("turn/end", 15, 16, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-reference-map"));

        var migrated = V2.Migrate(source);
        var prune = Assert.Single(migrated.Events, candidate => candidate.Type == "compaction/prune");
        Assert.True(prune.Data.DeepEquals(V2.Obj(
            ("shadowedRange", V2.Obj(
                ("start", SessionJsonNumber.Of(2)),
                ("end", SessionJsonNumber.Of(2)))),
            ("shadowedSeqs", V2.Arr(SessionJsonNumber.Of(2))),
            ("shadowedTokenCount", SessionJsonNumber.Of(1)))));

        foreach (var title in migrated.Events.Where(candidate => candidate.Type.StartsWith("session/title", StringComparison.Ordinal)))
        {
            Assert.True(Assert.IsType<SessionJsonObject>(title.Data).Get("messageSeqs")!.DeepEquals(V2.Arr(SessionJsonNumber.Of(1))));
        }

        var done = migrated.Events.Where(candidate => candidate.Type == "command/done").ToList();
        Assert.Equal(
            Json(V2.Obj(
                ("commandId", new SessionJsonString("without-source")),
                ("kind", new SessionJsonString("success")))),
            Json(done[0].Data));
        Assert.Equal(
            Json(V2.Obj(
                ("commandId", new SessionJsonString("with-source")),
                ("kind", new SessionJsonString("success")),
                ("sourceEventSeq", SessionJsonNumber.Of(6)))),
            Json(done[1].Data));

        Assert.Equal(
            1,
            (long)((SessionJsonNumber)((SessionJsonArray)migrated.Events[2].Get("sourceEventSeqs")!).Items[0]).Value);
        Assert.True(migrated.Events[2].Get("surfaceOp")!.DeepEquals(V2.Obj(
            ("op", new SessionJsonString("replace")),
            ("start", SessionJsonNumber.Of(1)),
            ("end", SessionJsonNumber.Of(1)))));
    }

    [Fact]
    public void PreservesSourceSequenceTextInATitleRequestWhileRemappingItsReferences()
    {
        const string Framed =
            "Generate the session title from this JSON array of human messages:\n[{\"seq\":6,\"text\":\"question\"}]";
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 3, TextDelta(0, "hello")),
            Chunk(3, 4, Finish("stop")),
            Message(4, 5, AssistantData(1, 1, V2.Message(), null), [2, 3]),
            V2.Event("step/end", 5, 6, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("user/message", 6, 7, V2.UserMessage(), ("surfaceOp", new SessionJsonString("append"))),
            V2.Event("session/title-llm-request", 7, 8, V2.Obj(
                ("titleProvider", new SessionJsonString("title-1")),
                ("messageSeqs", V2.Arr(SessionJsonNumber.Of(6))),
                ("route", V2.Obj(
                    ("provider", new SessionJsonString("mock")),
                    ("model", new SessionJsonString("mock")))),
                ("system", new SessionJsonString("title")),
                ("messages", V2.Arr(V2.Obj(
                    ("id", new SessionJsonString("title-request")),
                    ("role", new SessionJsonString("user")),
                    ("content", V2.Arr(V2.Obj(
                        ("type", new SessionJsonString("text")),
                        ("text", new SessionJsonString(Framed))))),
                    ("source", V2.Obj(
                        ("kind", new SessionJsonString("plugin")),
                        ("plugin", new SessionJsonString("dsh-session-title-llm"))))))),
                ("maxTokens", SessionJsonNumber.Of(20)))),
            V2.Event("turn/end", 8, 9, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-title-source-seq"));

        var titleRequest = Assert.Single(
            V2.Migrate(source).Events,
            candidate => candidate.Type == "session/title-llm-request");
        var data = Assert.IsType<SessionJsonObject>(titleRequest.Data);
        Assert.True(data.Get("messageSeqs")!.DeepEquals(V2.Arr(SessionJsonNumber.Of(4))));

        var message = Assert.IsType<SessionJsonObject>(((SessionJsonArray)data.Get("messages")!).Items[0]);
        var block = Assert.IsType<SessionJsonObject>(((SessionJsonArray)message.Get("content")!).Items[0]);
        Assert.Equal(Framed, (block.Get("text") as SessionJsonString)?.Value);
    }

    [Fact]
    public void RemapsCompactionSummariesAndClosesPriorTurnGroupsIndependently()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("user/message", 1, 2, V2.UserMessage(), ("surfaceOp", new SessionJsonString("append"))),
            V2.Event("compaction/start", 2, 3, V2.Obj(
                ("compactionId", new SessionJsonString("c")),
                ("turn", SessionJsonNumber.Of(1)))),
            V2.Event("compaction/summary", 3, 4, V2.Obj(
                ("compactionId", new SessionJsonString("c")),
                ("summary", V2.Arr(V2.Obj(
                    ("type", new SessionJsonString("text")),
                    ("text", new SessionJsonString("summary"))))),
                ("shadowedRange", V2.Obj(
                    ("start", SessionJsonNumber.Of(1)),
                    ("end", SessionJsonNumber.Of(1)))),
                ("shadowedSeqs", V2.Arr(SessionJsonNumber.Of(1))),
                ("shadowedTokenCount", SessionJsonNumber.Of(1)),
                ("provider", new SessionJsonString("mock")),
                ("model", new SessionJsonString("mock")))),
            V2.Event("user/message", 4, 5, V2.Obj(
                ("id", new SessionJsonString("compact")),
                ("role", new SessionJsonString("user")),
                ("content", V2.Arr(V2.Obj(
                    ("type", new SessionJsonString("text")),
                    ("text", new SessionJsonString("question"))))),
                ("source", V2.Obj(
                    ("kind", new SessionJsonString("plugin")),
                    ("plugin", new SessionJsonString("compact")),
                    ("compactionId", new SessionJsonString("c"))))),
                ("sourceEventSeqs", V2.Arr(SessionJsonNumber.Of(1))),
                ("surfaceOp", V2.Obj(
                    ("op", new SessionJsonString("replace")),
                    ("start", SessionJsonNumber.Of(1)),
                    ("end", SessionJsonNumber.Of(1))))),
            V2.Event("compaction/end", 5, 6, V2.Obj(
                ("compactionId", new SessionJsonString("c")),
                ("turn", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
            V2.Event("turn/start", 7, 8, V2.Obj(("turn", SessionJsonNumber.Of(2)))),
            V2.Event("step/start", 8, 9, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("step/end", 9, 10, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 10, 11, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("v1-summary-map"));

        var summary = V2.Migrate(source).Events[3];
        Assert.Equal("compaction/summary", summary.Type);
        Assert.True(Assert.IsType<SessionJsonObject>(summary.Data).Get("shadowedSeqs")!
            .DeepEquals(V2.Arr(SessionJsonNumber.Of(1))));
    }

    [Fact]
    public void KeepsAttemptDelimitersIsolatedAcrossConsecutiveTurns()
    {
        var failure = Failure("UNKNOWN", "failed");
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, 3, FinishError(failure)),
            V2.Event("step/end", 3, 4, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 4, 5, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(
                    ("kind", new SessionJsonString("error")),
                    ("error", failure))))),
            V2.Event("turn/start", 5, 6, V2.Obj(("turn", SessionJsonNumber.Of(2)))),
            V2.Event("step/start", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("assistant/chunk", 7, 8, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)),
                ("step", SessionJsonNumber.Of(1)),
                ("chunk", FinishError(failure)))),
            V2.Event("step/end", 8, 9, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 9, 10, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)),
                ("reason", V2.Obj(
                    ("kind", new SessionJsonString("error")),
                    ("error", failure))))),
        ], V2.V1Header("v1-two-turn-attempts"));

        Assert.Equal(2, V2.Migrate(source).Events.Count(candidate => candidate.Type == "assistant/attempt"));
    }
}
