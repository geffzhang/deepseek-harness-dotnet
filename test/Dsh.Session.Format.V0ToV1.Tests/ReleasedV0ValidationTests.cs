namespace Dsh.Session.Format.V0ToV1.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>坐标、载荷与清单校验。</summary>
public sealed class ReleasedV0ValidationTests
{
    [Fact]
    public void FreezesTheReleasedEventInventory()
    {
        // 上游那 51 条是"v0 那天到底写过什么"的唯一记录；多一条少一条都会让
        // "v0 日志能不能被今天读出来"这件事悄悄变形。
        Assert.Equal(51, ReleasedV0EventDispositions.All.Count);
        Assert.Equal(51, ReleasedV0EventDispositions.Types.Count);
        Assert.Equal(
            ReleasedV0EventDispositions.All.Keys.Order(StringComparer.Ordinal),
            ReleasedV0EventDispositions.Types);
    }

    [Fact]
    public void RejectsAnEventPayloadMissingARequiredMember()
    {
        var @event = Event("turn/start", 0, V0.Obj(("nope", 1)));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedEventPayload(@event, 1));
        Assert.Equal("turn/start 0 data has unexpected member \"nope\"", error.Message);
    }

    [Fact]
    public void RejectsAnEventPayloadMissingARequiredMemberAfterTheWhitelist()
    {
        var @event = Event("turn/start", 0, V0.Obj());

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedEventPayload(@event, 1));
        Assert.Equal("turn/start 0 data lacks required member \"turn\"", error.Message);
    }

    [Fact]
    public void AcceptsAWellFormedAlwaysModeRetry()
    {
        ReleasedV0Validation.AssertReleasedEventPayload(
            Event("llm/retry", 3, ((SessionJsonObject)V0.Obj(
                ("retryId", "r1"),
                ("turn", 1),
                ("step", 1),
                ("provider", "deepseek"),
                ("mode", "always"),
                ("policyKey", "k"),
                ("retry", 1),
                ("delayMs", 100),
                ("failure", V0.Obj(("message", "boom"), ("code", "E")))))),
            1);
    }

    [Fact]
    public void RejectsRetryCountAboveTheNormalModeBudget()
    {
        var @event = Event("llm/retry", 3, ((SessionJsonObject)V0.Obj(
            ("retryId", "r1"),
            ("turn", 1),
            ("step", 1),
            ("provider", "deepseek"),
            ("mode", "normal"),
            ("policyKey", "k"),
            ("retry", 2),
            ("maxRetries", 1),
            ("delayMs", 100),
            ("failure", V0.Obj(("message", "boom"), ("code", "E"))))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedEventPayload(@event, 1));
        Assert.Equal("llm/retry 3 retry exceeds maxRetries", error.Message);
    }

    [Fact]
    public void RejectsMaxRetriesInAlwaysMode()
    {
        var @event = Event("llm/retry", 3, ((SessionJsonObject)V0.Obj(
            ("retryId", "r1"),
            ("turn", 1),
            ("step", 1),
            ("provider", "deepseek"),
            ("mode", "always"),
            ("policyKey", "k"),
            ("retry", 1),
            ("maxRetries", 3),
            ("delayMs", 100),
            ("failure", V0.Obj(("message", "boom"), ("code", "E"))))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedEventPayload(@event, 1));
        Assert.Equal("llm/retry 3 always mode must omit maxRetries", error.Message);
    }

    [Fact]
    public void RejectsRetryDelayBeyondTheTimerRange()
    {
        var @event = Event("llm/retry", 3, ((SessionJsonObject)V0.Obj(
            ("retryId", "r1"),
            ("turn", 1),
            ("step", 1),
            ("provider", "deepseek"),
            ("mode", "always"),
            ("policyKey", "k"),
            ("retry", 1),
            ("delayMs", 3_000_000_000L),
            ("failure", V0.Obj(("message", "boom"), ("code", "E"))))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedEventPayload(@event, 1));
        Assert.Equal("llm/retry 3 delayMs exceeds the timer range", error.Message);
    }

    [Fact]
    public void RejectsAnOlderSubagentDescriptorUnderTheV0Generation()
    {
        var @event = Event(
            "subagent/descriptor",
            0,
            V0.Obj(("mode", "one-shot"), ("version", 2), ("provider", "deepseek")));

        var error = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => ReleasedV0Validation.AssertReleasedEventPayload(@event, 0));
        Assert.Equal("subagent/descriptor 0 uses unsupported descriptor version 2", error.Message);
    }

    [Fact]
    public void RejectsIgnorableThatIsNotTrue()
    {
        var artifact = new SessionFormatArtifact(
            Header(),
            0,
            [new SessionFormatEvent(V0.Row("turn/start", 0, V0.Obj(("turn", 1)), ("ignorable", false)).Entries)]);

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedArtifactCoordinates(artifact, allowLegacySteering: false, Known));
        Assert.Equal("Session event 0 ignorable must be true when present", error.Message);
    }

    [Fact]
    public void RejectsAnUnknownHistoricalEventTypeUnderTheV0Vocabulary()
    {
        var artifact = new SessionFormatArtifact(
            Header(),
            0,
            [new SessionFormatEvent(V0.Row("weird/thing", 0, V0.Obj()).Entries)]);

        var error = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => ReleasedV0Validation.AssertReleasedArtifactCoordinates(artifact, allowLegacySteering: true));
        Assert.Equal(
            "format v0 contains unknown historical event type \"weird/thing\" at seq 0; migration refuses unknown historical events even when ignorable",
            error.Message);
    }

    [Fact]
    public void RejectsANonDenseSeq()
    {
        var artifact = new SessionFormatArtifact(
            Header(),
            0,
            [new SessionFormatEvent(V0.Row("turn/start", 1, V0.Obj(("turn", 1))).Entries)]);

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedArtifactCoordinates(artifact, allowLegacySteering: false, Known));
        Assert.Equal("Session event 0 has non-dense seq 1", error.Message);
    }

    [Fact]
    public void RejectsInheritedCountWithoutASeed()
    {
        var artifact = new SessionFormatArtifact(
            Header(),
            1,
            [new SessionFormatEvent(V0.Row("turn/start", 0, V0.Obj(("turn", 1))).Entries)]);

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedArtifactCoordinates(artifact, allowLegacySteering: false, Known));
        Assert.Equal("unseeded Session inheritedEventCount must be 0", error.Message);
    }

    [Fact]
    public void RejectsASurfaceReplacementThatReachesForward()
    {
        var record = V0.Row(
            "user/message",
            2,
            V0.UserData(),
            ("surfaceOp", V0.Obj(("op", "replace"), ("start", 1), ("end", 5))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedSurfaceMetadata(record, 2, "user/message", allowEmptyAssistantSources: true));
        Assert.Equal("user/message 2 has an invalid surface replacement", error.Message);
    }

    [Fact]
    public void RejectsAssistantChunkReferencesWhenTheGenerationForbidsThem()
    {
        var record = V0.Row(
            "assistant/message",
            2,
            V0.Obj(("turn", 1), ("step", 1), ("message", V0.Obj())),
            ("sourceEventSeqs", V0.Arr(0)));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedSurfaceMetadata(record, 2, "assistant/message", allowEmptyAssistantSources: false));
        Assert.Equal("assistant/message 2 retains obsolete chunk references", error.Message);
    }

    [Fact]
    public void RejectsARepeatedSurfaceReference()
    {
        var record = V0.Row(
            "user/message",
            2,
            V0.UserData(),
            ("sourceEventSeqs", V0.Arr(0, 0)),
            ("surfaceOp", "append"));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Validation.AssertReleasedSurfaceMetadata(record, 2, "user/message", allowEmptyAssistantSources: true));
        Assert.Equal("user/message 2 sourceEventSeqs must be unique earlier seqs", error.Message);
    }

    private static readonly System.Collections.Frozen.FrozenSet<string> Known =
        System.Collections.Frozen.FrozenSet.ToFrozenSet(ReleasedV0EventDispositions.All.Keys, StringComparer.Ordinal);

    private static SessionFormatEvent Event(string type, long seq, SessionJsonValue data) =>
        new(V0.Row(type, seq, data).Entries);

    private static SessionFormatHeader Header() =>
        new(V0.Obj(
            ("version", 0),
            ("id", "s1"),
            ("createdAt", 1),
            ("isSeeded", false),
            ("delegationDepth", 0)).Entries);
}
