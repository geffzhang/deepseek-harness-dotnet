namespace Dsh.Session.Format.V0ToV1.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>v0→v1 归一化边。</summary>
public sealed class SessionFormatV0ToV1MigrationTests
{
    [Fact]
    public void PromotesTheHeaderVersionOnly()
    {
        var header = ReleasedV0Codecs.V0.DecodeHeader(V0.PhysicalHeader(seed: 2, cwd: "/work"));

        var promoted = SessionFormatV0ToV1Migration.Instance.MigrateHeader(header);

        Assert.Equal(1, promoted.Version);
        Assert.Equal(header.Entries.Select(entry => entry.Key), promoted.Entries.Select(entry => entry.Key));
    }

    [Fact]
    public void RenamesLegacyCompactionEventsAndSynthesizesTheOwnerId()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1))),
            V0.Row("compact/start", 1, V0.Obj(("turn", 1))),
            V0.Row("compact/end", 2, V0.Obj(("turn", 1), ("error", "boom"))));

        Assert.Equal(
            new[] { "turn/start", "compaction/start", "compaction/end" },
            artifact.Events.Select(item => item.Type));
        var start = (SessionJsonObject)artifact.Events[1].Data;
        var end = (SessionJsonObject)artifact.Events[2].Data;
        Assert.Equal("legacy-compaction:s1:1", ((SessionJsonString)start.Get("compactionId")!).Value);
        Assert.Equal("legacy-compaction:s1:1", ((SessionJsonString)end.Get("compactionId")!).Value);
    }

    [Fact]
    public void DropsTheLegacyTurnTrigger()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1), ("trigger", V0.Obj(("kind", "user"))))));

        var data = (SessionJsonObject)artifact.Events[0].Data;
        Assert.Equal(new[] { "turn" }, data.Entries.Select(entry => entry.Key));
    }

    [Fact]
    public void FoldsSteeringMessageIntoAUserMessage()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "steering/message",
                0,
                V0.Obj(
                    ("turn", 1),
                    ("content", V0.Arr(V0.Obj(("type", "text"), ("text", "hi")))),
                    ("source", V0.Obj(("kind", "user"))))));

        var normalized = artifact.Events[0];
        Assert.Equal("user/message", normalized.Type);
        var data = (SessionJsonObject)normalized.Data;
        Assert.Equal(new[] { "content", "source", "id", "role" }, data.Entries.Select(entry => entry.Key));
        Assert.Equal("legacy-message:s1:0", ((SessionJsonString)data.Get("id")!).Value);
        Assert.Equal("user", ((SessionJsonString)data.Get("role")!).Value);
    }

    [Fact]
    public void KeepsTheWrappedPayloadWhenSteeringAlreadyCarriedAMessage()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "steering/message",
                0,
                V0.Obj(
                    ("turn", 1),
                    ("message", V0.Obj(
                        ("id", "m9"),
                        ("role", "user"),
                        ("content", V0.Arr(V0.Obj(("type", "text"), ("text", "hi")))),
                        ("source", V0.Obj(("kind", "user"))))))));

        var data = (SessionJsonObject)artifact.Events[0].Data;
        Assert.Equal("m9", ((SessionJsonString)data.Get("id")!).Value);
    }

    [Fact]
    public void GivesAbortedTurnEndsTheLegacyCause()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("turn/end", 0, V0.Obj(("turn", 1), ("reason", V0.Obj(("kind", "aborted"))))));

        var reason = (SessionJsonObject)((SessionJsonObject)artifact.Events[0].Data).Get("reason")!;
        var cause = (SessionJsonObject)reason.Get("reason")!;
        Assert.Equal("legacy", ((SessionJsonString)cause.Get("kind")!).Value);
    }

    [Fact]
    public void TurnsDisposedIntoAbortedWithADisposedCause()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("turn/end", 0, V0.Obj(("turn", 1), ("reason", V0.Obj(("kind", "disposed"))))));

        var reason = (SessionJsonObject)((SessionJsonObject)artifact.Events[0].Data).Get("reason")!;
        Assert.Equal("aborted", ((SessionJsonString)reason.Get("kind")!).Value);
        Assert.Equal(
            "disposed",
            ((SessionJsonString)((SessionJsonObject)reason.Get("reason")!).Get("kind")!).Value);
    }

    [Fact]
    public void SynthesizesTheFailureCodeForLegacyErrorReasons()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "turn/end",
                0,
                V0.Obj(("turn", 1), ("reason", V0.Obj(("kind", "error"), ("step", 0), ("message", "boom"))))));

        var reason = (SessionJsonObject)((SessionJsonObject)artifact.Events[0].Data).Get("reason")!;
        var error = (SessionJsonObject)reason.Get("error")!;
        Assert.Equal("boom", ((SessionJsonString)error.Get("message")!).Value);
        Assert.Equal("UNKNOWN", ((SessionJsonString)error.Get("code")!).Value);
    }

    [Fact]
    public void DropsTheLegacyMessagePrefixFromRequestHeaders()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "request/header",
                0,
                V0.Obj(
                    ("header", V0.Obj(
                        ("config", V0.Obj(("provider", "deepseek"), ("model", "chat"))),
                        ("messagePrefix", V0.Arr(V0.Obj(("type", "text"), ("text", "x")))))),
                    ("reason", "initial"))));

        var header = (SessionJsonObject)((SessionJsonObject)artifact.Events[0].Data).Get("header")!;
        Assert.Equal(new[] { "config" }, header.Entries.Select(entry => entry.Key));
    }

    [Fact]
    public void RejectsAMalformedMessagePrefix()
    {
        var error = Assert.Throws<SessionFormatException>(() => V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "request/header",
                0,
                V0.Obj(
                    ("header", V0.Obj(
                        ("config", V0.Obj(("provider", "deepseek"), ("model", "chat"))),
                        ("messagePrefix", "nope"))),
                    ("reason", "initial")))));

        Assert.Equal("session \"s1\" contains malformed request/header messagePrefix at seq 0", error.Message);
    }

    [Fact]
    public void ReusesOneSynthesizedRetryIdAcrossTheSamePolicyChain()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1))),
            V0.Row("llm/retry", 1, Retry(1)),
            V0.Row("llm/retry", 2, Retry(2)));

        var first = (SessionJsonObject)artifact.Events[1].Data;
        var second = (SessionJsonObject)artifact.Events[2].Data;
        Assert.Equal("legacy-retry:s1:1", ((SessionJsonString)first.Get("retryId")!).Value);
        Assert.Equal("legacy-retry:s1:1", ((SessionJsonString)second.Get("retryId")!).Value);
    }

    [Fact]
    public void FoldsLegacyAssistantProvenanceIntoTheMessageSource()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "assistant/message",
                0,
                V0.Obj(
                    ("turn", 1),
                    ("step", 1),
                    ("content", V0.Arr(V0.Obj(("type", "text"), ("text", "hi")))),
                    ("provenance", V0.Obj(("provider", "deepseek"), ("model", "chat")))),
                ("surfaceOp", "append")));

        var data = (SessionJsonObject)artifact.Events[0].Data;
        Assert.Equal(new[] { "turn", "step", "message" }, data.Entries.Select(entry => entry.Key));
        var message = (SessionJsonObject)data.Get("message")!;
        Assert.Equal(
            new[] { "id", "role", "content", "source" },
            message.Entries.Select(entry => entry.Key));
        var source = (SessionJsonObject)message.Get("source")!;
        Assert.Equal(
            new[] { "provider", "model", "kind" },
            source.Entries.Select(entry => entry.Key));
        Assert.Equal("model", ((SessionJsonString)source.Get("kind")!).Value);
    }

    [Fact]
    public void SynthesizesTheToolResultMessage()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "tool/result",
                0,
                V0.Obj(
                    ("turn", 1),
                    ("step", 1),
                    ("callId", "c1"),
                    ("content", V0.Arr(V0.Obj(("type", "text"), ("text", "ok")))),
                    ("isError", false)),
                ("surfaceOp", "append")));

        var message = (SessionJsonObject)((SessionJsonObject)artifact.Events[0].Data).Get("message")!;
        Assert.Equal("legacy-message:s1:0", ((SessionJsonString)message.Get("id")!).Value);
        var block = (SessionJsonObject)((SessionJsonArray)message.Get("content")!).Items[0];
        Assert.Equal("tool-result", ((SessionJsonString)block.Get("type")!).Value);
        Assert.Equal("c1", ((SessionJsonString)block.Get("toolCallId")!).Value);
    }

    [Fact]
    public void ReplacementToolResultsCiteTheEarlierMessageIdentity()
    {
        var artifact = V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("user/message", 0, V0.UserData(), ("surfaceOp", "append")),
            V0.Row(
                "tool/result",
                1,
                V0.Obj(
                    ("turn", 1),
                    ("step", 1),
                    ("callId", "c1"),
                    ("content", V0.Arr(V0.Obj(("type", "text"), ("text", "ok")))),
                    ("isError", false)),
                ("surfaceOp", V0.Obj(("op", "replace"), ("start", 0), ("end", 0)))));

        var message = (SessionJsonObject)((SessionJsonObject)artifact.Events[1].Data).Get("message")!;
        Assert.Equal("legacy-message:s1:0", ((SessionJsonString)message.Get("id")!).Value);
    }

    [Fact]
    public void RejectsUnsupportedLegacyEventNames()
    {
        var error = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("request/header-delta", 0, V0.Obj())));

        Assert.Equal(
            "session \"s1\" contains unsupported legacy request/header-delta event at seq 0",
            error.Message);
    }

    [Fact]
    public void RejectsTheFallbackRequestHeaderReason()
    {
        var error = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row(
                "request/header",
                0,
                V0.Obj(
                    ("header", V0.Obj(("config", V0.Obj(("provider", "deepseek"), ("model", "chat"))))),
                    ("reason", "fallback")))));

        Assert.Equal(
            "session \"s1\" contains unsupported request/header reason \"fallback\" at seq 0",
            error.Message);
    }

    [Fact]
    public void RejectsADeliveryMarkerNamingAnotherSession()
    {
        var error = Assert.Throws<SessionFormatException>(() => V0.Migrate(
            V0.PhysicalHeader(),
            V0.Row("turn/start", 0, V0.Obj(("turn", 1))),
            V0.Row(
                "session-log-deepseek/delivery-accepted",
                1,
                V0.Obj(("sessionId", "other"), ("throughSeq", 0)))));

        Assert.Equal("current-generation delivery marker names the wrong Session", error.Message);
    }

    private static SessionJsonObject Retry(long attempt) =>
        V0.Obj(
            ("turn", 1),
            ("step", 1),
            ("provider", "deepseek"),
            ("mode", "normal"),
            ("policyKey", "k"),
            ("retry", attempt),
            ("maxRetries", 9),
            ("delayMs", 10),
            ("failure", V0.Obj(("message", "boom"), ("code", "E"))));
}
