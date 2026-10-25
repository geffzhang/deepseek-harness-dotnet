namespace Dsh.Session.Format.V0ToV1.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>跨事件关系状态机。</summary>
public sealed class ReleasedV0RelationshipsTests
{
    [Fact]
    public void RejectsASecondTurnStartWhileOneIsOpen()
    {
        var artifact = Artifact(
            Event("turn/start", 0, V0.Obj(("turn", 1))),
            Event("turn/start", 1, V0.Obj(("turn", 2))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact));
        Assert.Equal("turn/start 2 does not open expected turn 1", error.Message);
    }

    [Fact]
    public void RejectsATurnEndWithoutAnOpenTurn()
    {
        var artifact = Artifact(
            Event("turn/start", 0, V0.Obj(("turn", 1))),
            Event("turn/end", 1, V0.Obj(("turn", 2), ("reason", V0.Obj(("kind", "completed"))))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact));
        Assert.Equal("turn/end 2 has no matching open turn", error.Message);
    }

    [Fact]
    public void RejectsATurnEndThatLeavesAnAdvertisedToolCallUnresolved()
    {
        var artifact = Artifact(
            Event("turn/start", 0, V0.Obj(("turn", 1))),
            Event("step/start", 1, V0.Obj(("turn", 1), ("step", 1))),
            Event("assistant/message", 2, AssistantWithToolCall("c1"), ("surfaceOp", "append")),
            Event("turn/end", 3, V0.Obj(("turn", 1), ("reason", V0.Obj(("kind", "completed"))))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact));
        Assert.Equal("turn/end leaves unresolved tool call c1", error.Message);
    }

    [Fact]
    public void AcceptsTheExactToolNotStartedRepair()
    {
        var artifact = RepairArtifact(ToolNotStartedText);

        ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact);
        Assert.Equal(6, artifact.Events.Count);
    }

    [Fact]
    public void RejectsARepairWhoseTextIsNotVerbatim()
    {
        var artifact = RepairArtifact("The tool call was interrupted.");

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact));
        Assert.Equal("tool/result c1 is not the exact TOOL_NOT_STARTED repair", error.Message);
    }

    [Fact]
    public void RejectsARetryThatSkipsAnAttempt()
    {
        var artifact = Artifact(
            Event("turn/start", 0, V0.Obj(("turn", 1))),
            Event("step/start", 1, V0.Obj(("turn", 1), ("step", 1))),
            Event("request/header", 2, V0.Obj(
                ("header", V0.Obj(("config", V0.Obj(("provider", "deepseek"), ("model", "chat"))))),
                ("reason", "initial"))),
            Event("llm/retry", 3, Retry(2)));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact));
        Assert.Equal("llm/retry must use retry 1", error.Message);
    }

    [Fact]
    public void RejectsARetryWhoseProviderDisagreesWithTheOpenRequest()
    {
        var artifact = Artifact(
            Event("turn/start", 0, V0.Obj(("turn", 1))),
            Event("step/start", 1, V0.Obj(("turn", 1), ("step", 1))),
            Event("request/header", 2, V0.Obj(
                ("header", V0.Obj(("config", V0.Obj(("provider", "deepseek"), ("model", "chat"))))),
                ("reason", "initial"))),
            Event("llm/retry", 3, Retry(1)));

        // provider 与打开的 request/header 不一致，所以这里先换一个 provider 再断言。
        var swapped = Artifact(
            Event("turn/start", 0, V0.Obj(("turn", 1))),
            Event("step/start", 1, V0.Obj(("turn", 1), ("step", 1))),
            Event("request/header", 2, V0.Obj(
                ("header", V0.Obj(("config", V0.Obj(("provider", "deepseek"), ("model", "chat"))))),
                ("reason", "initial"))),
            Event("llm/retry", 3, Retry(1, provider: "openai")));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(swapped));
        Assert.Equal("llm/retry provider does not match the open request/header", error.Message);
        ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact);
    }

    [Fact]
    public void RejectsACompactionSummaryWithoutAnOwner()
    {
        var artifact = Artifact(
            Event("compaction/summary", 0, V0.Obj(
                ("compactionId", "c1"),
                ("summary", V0.Arr()),
                ("shadowedRange", V0.Obj(("start", 0), ("end", 0))),
                ("shadowedSeqs", V0.Arr()),
                ("shadowedTokenCount", 0),
                ("provider", "deepseek"),
                ("model", "chat"))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact));
        Assert.Equal("compaction/summary has no matching compaction/start", error.Message);
    }

    [Fact]
    public void RejectsASurfaceReplacementThatOmitsAShadowedNode()
    {
        var artifact = Artifact(
            Event("user/message", 0, V0.UserData(), ("surfaceOp", "append")),
            Event("user/message", 1, V0.UserData("second"), ("surfaceOp", "append")),
            Event(
                "assistant/message",
                2,
                AssistantWithToolCall("c1"),
                ("surfaceOp", V0.Obj(("op", "replace"), ("start", 0), ("end", 1))),
                ("sourceEventSeqs", V0.Arr(0))));

        var error = Assert.Throws<SessionFormatException>(
            () => ReleasedV0Relationships.AssertReleasedArtifactRelationships(artifact));
        Assert.Equal(
            "assistant/message replacement sourceEventSeqs omit a shadowed surface node",
            error.Message);
    }

    private const string ToolNotStartedText =
        "The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed.";

    private static SessionFormatArtifact RepairArtifact(string text) => Artifact(
        Event("turn/start", 0, V0.Obj(("turn", 1))),
        Event("step/start", 1, V0.Obj(("turn", 1), ("step", 1))),
        Event("assistant/message", 2, AssistantWithToolCall("c1"), ("surfaceOp", "append")),
        Event(
            "tool/result",
            3,
            V0.Obj(
                ("turn", 1),
                ("step", 1),
                ("message", V0.Obj(
                    ("id", "interrupted-tool-result-c1-3"),
                    ("role", "user"),
                    ("content", V0.Arr(V0.Obj(
                        ("type", "tool-result"),
                        ("toolCallId", "c1"),
                        ("content", V0.Arr(V0.Obj(("type", "text"), ("text", text)))),
                        ("isError", true)))),
                    ("source", V0.Obj(("kind", "tool"), ("callId", "c1"))))),
                ("error", V0.Obj(("name", "ToolNotStartedError"), ("code", "TOOL_NOT_STARTED")))),
            ("surfaceOp", "append")),
        Event("step/end", 4, V0.Obj(("turn", 1), ("step", 1))),
        Event("turn/end", 5, V0.Obj(("turn", 1), ("reason", V0.Obj(("kind", "completed"))))));

    private static SessionJsonObject AssistantWithToolCall(string callId) =>
        V0.Obj(
            ("turn", 1),
            ("step", 1),
            ("message", V0.Obj(
                ("id", "m1"),
                ("role", "assistant"),
                ("content", V0.Arr(V0.Obj(
                    ("type", "tool-call"),
                    ("id", callId),
                    ("name", "read"),
                    ("arguments", "{}")))),
                ("source", V0.Obj(("kind", "model"), ("provider", "deepseek"), ("model", "chat"))))));

    private static SessionJsonObject Retry(long attempt, string provider = "deepseek") =>
        V0.Obj(
            ("retryId", "r1"),
            ("turn", 1),
                ("step", 1),
            ("provider", provider),
            ("mode", "normal"),
            ("policyKey", "k"),
            ("retry", attempt),
            ("maxRetries", 9),
            ("delayMs", 10),
            ("failure", V0.Obj(("message", "boom"), ("code", "E"))));

    private static SessionFormatArtifact Artifact(params SessionFormatEvent[] events) =>
        new(Header(), 0, events);

    private static SessionFormatEvent Event(
        string type,
        long seq,
        SessionJsonValue data,
        params (string Key, SessionJsonValue Value)[] extra) =>
        new(V0.Row(type, seq, data, extra).Entries);

    private static SessionFormatHeader Header() =>
        new(V0.Obj(
            ("version", 0),
            ("id", "s1"),
            ("createdAt", 1),
            ("isSeeded", false),
            ("delegationDepth", 0)).Entries);
}
