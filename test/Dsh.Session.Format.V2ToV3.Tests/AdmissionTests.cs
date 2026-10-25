namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>v3 的准入、反馈载荷、工具结果恢复与坐标重映射（上游 <c>admission.spec.ts</c>）。</summary>
public sealed class AdmissionTests
{
    private static IReadOnlyList<SessionFormatEvent> Opening() =>
    [
        V3.Event("turn/start", 0, 1, V3.Obj(("turn", V3.Num(1)))),
        V3.Event("step/start", 1, 2, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
    ];

    private static SessionJsonObject UserMessage(string id = "user") =>
        V3.Obj(
            ("id", V3.Str(id)),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Text("input"))),
            ("source", V3.Obj(("kind", V3.Str("user")))));

    private static SessionJsonObject SystemData(SessionJsonValue step) =>
        V3.Obj(
            ("turn", V3.Num(1)),
            ("step", step),
            ("message", V3.Obj(
                ("id", V3.Str("system")),
                ("role", V3.Str("system")),
                ("content", V3.Arr()),
                ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("context")))))));

    public static TheoryData<SessionFormatEvent> MalformedSources => new()
    {
        // data 是 null
        V3.Event("step/start", 0, 1, null),
        // 少了 step
        V3.Event("step/start", 0, 1, V3.Obj(("turn", V3.Num(1)))),
        // ignorable 只能是 true
        V3.Event("step/start", 0, 1, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1))), ("ignorable", V3.Bool(false))),
        // 表面事件没有 surfaceOp
        V3.Event("user/message", 0, 1, UserMessage()),
        // inherited 只能是 true
        V3.Event("session/end-seed", 0, 1, V3.Obj(("inherited", V3.Bool(false)))),
    };

    [Theory]
    [MemberData(nameof(MalformedSources))]
    public void RejectsMalformedSourceRecordsBeforeEmitting(SessionFormatEvent bad)
    {
        Assert.ThrowsAny<SessionFormatException>(() => V3.Migrate([bad]));
    }

    [Fact]
    public void RetainsAdmittedIgnorableMarkersAndDoesNotInsertAnotherHeadOnLaterSteps()
    {
        var output = V3.Migrate(
        [
            .. Opening(),
            V3.Event("feedback/record", 2, V3.Obj(("text", V3.Str("audit"))), ("ignorable", V3.Bool(true))),
            V3.Event("step/end", 3, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
            V3.Event("step/start", 4, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(2)))),
        ]);

        Assert.Single(output.Events, @event => @event.Type == "system/message");
        Assert.Equal(V3.Bool(true), output.Events[3].Get("ignorable"));
        // 收尾校验不炸：这条元数据事件在 v3 里仍然是合法的一条。
        Assert.Same(output, V3.Restore(output));
    }

    [Fact]
    public void RejectsNonDenseSourceStageInputRatherThanGeneratingAmbiguousIdentities()
    {
        var (stage, collector, _) = V3.Start();
        var sparse = V3.Event("turn/start", 1, 1, V3.Obj(("turn", V3.Num(1))));
        var failure = Assert.Throws<SessionFormatException>(() => stage.TransformEvent(sparse, collector));
        Assert.Contains("dense", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ChecksNativeMetadataVersionsBeforeApplyingReleasedHeaderValidation()
    {
        var failure = Assert.Throws<SessionFormatException>(
            () => ReleasedV3Validation.AssertReleasedV3Header(V3.SourceHeader()));
        Assert.Contains("format v3 header", failure.Message, StringComparison.Ordinal);

        var logical = ReleasedV3SessionFormatCodec.Instance.DecodeHeader(V3.PhysicalV3Header());
        Assert.Equal(V3.TargetHeader(V3.SourceHeader()), logical);
    }

    [Fact]
    public void RetainsNativeSourceExtensionsThroughPayloadValidationWithoutClassifyingTheirReferences()
    {
        var extension = V3.Event(
            "user/message",
            0,
            1,
            V3.Obj(
                ("id", V3.Str("user")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("input"))),
                ("source", V3.Obj(("kind", V3.Str("custom-source")), ("localRef", V3.Num(77))))),
            V3.Append());

        V3Payload.AssertEvent(extension, 3);

        var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => V3Payload.AssertEvent(extension, 2));
        Assert.Contains("unclassified", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.5)]
    public void RejectsInvalidSystemStepCoordinates(double step)
    {
        var @event = V3.Event("system/message", 1, 1, SystemData(V3.Num(step)), V3.Append());
        Assert.ThrowsAny<SessionFormatException>(
            () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(@event));
    }

    [Fact]
    public void RefusesAppendingSystemContextAfterAHistoryWithNoProtectedHead()
    {
        var artifact = V3.Artifact(V3.Dense(
        [
            .. Opening(),
            V3.Event("user/message", 0, 1, UserMessage(), V3.Append()),
            V3.Event("system/message", 0, 1, SystemData(V3.Num(1)), V3.Append()),
        ]));
        var failure = Assert.Throws<SessionFormatException>(() => V3.Restore(artifact));
        Assert.Contains("protected first", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsOrdinaryReplacementsThatConsumeTheProtectedHead()
    {
        var artifact = V3.Artifact(V3.Dense(
        [
            .. Opening(),
            V3.Event("system/message", 0, 1, SystemData(V3.Num(1)), V3.Append()),
            V3.Event("user/message", 0, 1, UserMessage(), ("surfaceOp", V3.ReplaceV3(2, 2)), ("sourceEventSeqs", V3.Arr(V3.Num(2)))),
        ]));
        var failure = Assert.Throws<SessionFormatException>(() => V3.Restore(artifact));
        Assert.Contains("protected", failure.Message, StringComparison.Ordinal);
    }

    public static TheoryData<SessionJsonValue> MalformedAttachments => new()
    {
        V3.Obj(("attachmentId", V3.Str(string.Empty)), ("name", V3.Str("file")), ("bytes", V3.Num(1))),
        V3.Obj(("attachmentId", V3.Num(1)), ("name", V3.Str("file")), ("bytes", V3.Num(1))),
        V3.Obj(("attachmentId", V3.Str("sha256:abc")), ("name", V3.Bool(false)), ("bytes", V3.Num(1))),
    };

    [Theory]
    [MemberData(nameof(MalformedAttachments))]
    public void RejectsMalformedAuditedFileMetadata(SessionJsonValue attachment)
    {
        var message = V3.Obj(
            ("id", V3.Str("user")),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Obj(("type", V3.Str("file")), ("attachment", attachment)))),
            ("source", V3.Obj(("kind", V3.Str("user")))));
        var failure = Assert.Throws<SessionFormatException>(
            () => V3.Migrate([.. Opening(), V3.Event("user/message", 2, 1, message, V3.Append())]));
        Assert.Contains("file attachment", failure.Message, StringComparison.Ordinal);
    }

    private static SessionJsonObject FeedbackItem() =>
        V3.Obj(
            ("messageId", V3.Str("assistant")),
            ("rating", V3.Str("negative")),
            ("version", V3.Str("opaque")),
            ("createdAt", V3.Num(1)),
            ("updatedAt", V3.Num(2)),
            ("note", V3.Str("reason")));

    [Fact]
    public void PreservesNegativeRatingsNotesAndDeletions()
    {
        var put = V3.Event(
            "feedback/message-put",
            0,
            1,
            V3.Obj(("sessionId", V3.Str("admission")), ("item", FeedbackItem())));
        var deleted = V3.Event(
            "feedback/message-delete",
            1,
            1,
            V3.Obj(("sessionId", V3.Str("admission")), ("messageId", V3.Str("assistant"))));

        var output = V3.Migrate([put, deleted]);
        Assert.Equal(put.Data, output.Events[0].Data);
        Assert.Equal(deleted.Data, output.Events[1].Data);
    }

    public static TheoryData<SessionFormatEvent> MalformedFeedback => new()
    {
        V3.Event("feedback/message-delete", 0, 1, V3.Obj(("sessionId", V3.Num(1)), ("messageId", V3.Str("id")))),
        V3.Event("feedback/message-delete", 0, 1, V3.Obj(("sessionId", V3.Str("session")), ("messageId", V3.Num(1)))),
        V3.Event("feedback/message-put", 0, 1, V3.Obj(
            ("sessionId", V3.Str("session")),
            ("item", V3.Obj(("messageId", V3.Bool(false)), ("rating", V3.Str("negative")), ("version", V3.Str("opaque")), ("createdAt", V3.Num(1)), ("updatedAt", V3.Num(2)))))),
        V3.Event("feedback/message-put", 0, 1, V3.Obj(
            ("sessionId", V3.Str("session")),
            ("item", V3.Obj(("messageId", V3.Str("assistant")), ("rating", V3.Str("negative")), ("version", V3.Num(0)), ("createdAt", V3.Num(1)), ("updatedAt", V3.Num(2)))))),
        V3.Event("feedback/message-put", 0, 1, V3.Obj(
            ("sessionId", V3.Str("session")),
            ("item", V3.Obj(("messageId", V3.Str("assistant")), ("rating", V3.Str("neutral")), ("version", V3.Str("opaque")), ("createdAt", V3.Num(1)), ("updatedAt", V3.Num(2)))))),
        V3.Event("feedback/message-put", 0, 1, V3.Obj(
            ("sessionId", V3.Str("session")),
            ("item", V3.Obj(("messageId", V3.Str("assistant")), ("rating", V3.Str("negative")), ("version", V3.Str("opaque")), ("createdAt", V3.Num(1)), ("updatedAt", V3.Num(2)), ("note", V3.Num(12)))))),
    };

    [Theory]
    [MemberData(nameof(MalformedFeedback))]
    public void RejectsMalformedFeedback(SessionFormatEvent bad)
    {
        var failure = Assert.Throws<SessionFormatException>(() => V3.Migrate([bad]));
        Assert.Contains("feedback", failure.Message, StringComparison.Ordinal);
    }

    private static SessionFormatEvent AssistantAdvertisement()
    {
        var call = V3.Obj(
            ("type", V3.Str("tool-call")),
            ("id", V3.Str("call")),
            ("name", V3.Str("tool")),
            ("arguments", V3.Str("{}")));
        var message = V3.Obj(
            ("id", V3.Str("assistant")),
            ("role", V3.Str("assistant")),
            ("source", V3.ModelSource()),
            ("content", V3.Arr(call)));
        return V3.Event(
            "assistant/message",
            0,
            1,
            V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("stream", V3.Arr()),
                ("message", message)),
            V3.Append());
    }

    private static SessionFormatEvent ToolStarted() =>
        V3.Event("tool/call", 0, 1, V3.Obj(
            ("turn", V3.Num(1)),
            ("step", V3.Num(1)),
            ("callId", V3.Str("call")),
            ("name", V3.Str("tool")),
            ("arguments", V3.Str("{}"))));

    private static SessionJsonObject ToolResultData(bool isError, SessionJsonValue? error = null)
    {
        var block = V3.Obj(
            ("type", V3.Str("tool-result")),
            ("toolCallId", V3.Str("call")),
            ("isError", V3.Bool(isError)),
            ("content", V3.Arr(V3.Text("result"))));
        var message = V3.Obj(
            ("id", V3.Str("result")),
            ("role", V3.Str("user")),
            ("source", V3.Obj(("kind", V3.Str("tool")), ("callId", V3.Str("call")))),
            ("content", V3.Arr(block)));
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("turn", V3.Num(1)),
            new("step", V3.Num(1)),
            new("message", message),
        };
        if (error is not null)
        {
            entries.Add(new("error", error));
        }

        return new SessionJsonObject(entries);
    }

    public static IEnumerable<object?[]> ToolErrors =>
    [
        [null],
        [V3.Obj(("name", V3.Str("ToolError")), ("code", V3.Str("TOOL_ERROR")))],
    ];

    [Theory]
    [MemberData(nameof(ToolErrors))]
    public void RestoresStartedToolResultsWithoutRepairIdentityProjection(SessionJsonValue? error)
    {
        var output = V3.Migrate(
        [
            .. Opening(),
            Rebase(AssistantAdvertisement(), 2),
            Rebase(ToolStarted(), 3),
            V3.Event("tool/result", 4, 1, ToolResultData(true, error), V3.Append()),
        ]);

        Assert.Same(output, V3.Restore(output));
    }

    [Fact]
    public void RejectsUntaggedRepairIdentitiesInNativeRestorationInsteadOfProjectingArbitraryIds()
    {
        var repair = V3.Event(
            "tool/result",
            0,
            1,
            ToolResultData(true, V3.Obj(("name", V3.Str("ToolNotStartedError")), ("code", V3.Str("TOOL_NOT_STARTED")))),
            V3.Append());
        var failure = Assert.Throws<SessionFormatException>(() => V3.Restore(V3.Artifact(V3.Dense(
        [
            .. Opening(),
            Rebase(AssistantAdvertisement(), 2),
            Rebase(repair, 3),
        ]))));
        Assert.Contains("exact TOOL_NOT_STARTED", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TreatsNonStringToolIdentitiesAsAMissingAdvertisement()
    {
        // 来源里的 callId 不是字符串：上游是弱类型（`String()` 口径），查不到广告就报
        // "advertised tool"。C# 里若直接强转会抛 `InvalidCastException`——那不是日志问题而是崩溃，
        // 还会绕过整条恢复路径（见关系层的 `JsText`，`C134`）。
        var malformedMessage = V3.Obj(
            ("id", V3.Str("result")),
            ("role", V3.Str("user")),
            ("source", V3.Obj(("kind", V3.Str("tool")), ("callId", V3.Num(123)))),
            ("content", V3.Arr(V3.Obj(
                ("type", V3.Str("tool-result")),
                ("toolCallId", V3.Str("call")),
                ("isError", V3.Bool(true)),
                ("content", V3.Arr(V3.Text("result")))))));
        var malformed = V3.Event(
            "tool/result",
            0,
            1,
            V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("message", malformedMessage),
                ("error", V3.Obj(("name", V3.Str("ToolNotStartedError")), ("code", V3.Str("TOOL_NOT_STARTED"))))),
            V3.Append());
        var other = Assert.Throws<SessionFormatException>(() => V3.Restore(V3.Artifact(V3.Dense(
        [
            .. Opening(),
            Rebase(AssistantAdvertisement(), 2),
            Rebase(malformed, 3),
        ]))));
        Assert.Contains("advertised tool", other.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsDanglingMappingsAndMalformedReferenceArraysAtTheMapperBoundary()
    {
        var source = V3.Event("command/done", 2, 1, V3.Obj(("sourceEventSeq", V3.Num(1))));

        var dangling = Assert.Throws<SessionFormatException>(() => V3References.RemapEvent(source, 3, []));
        Assert.Contains("earlier", dangling.Message, StringComparison.Ordinal);

        var forward = V3.Event("command/done", 2, 1, V3.Obj(("sourceEventSeq", V3.Num(2))));
        var current = Assert.Throws<SessionFormatException>(() => V3References.RemapEvent(forward, 3, [0, 1, 2]));
        Assert.Contains("earlier", current.Message, StringComparison.Ordinal);

        var nullArray = V3.Event("command/done", 2, 1, V3.Obj(("sourceEventSeq", V3.Num(1))), ("sourceEventSeqs", V3.Null));
        var array = Assert.Throws<SessionFormatException>(() => V3References.RemapEvent(nullArray, 3, [0, 1]));
        Assert.Contains("array", array.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesCommandCompletionsWithoutASourceUnchanged()
    {
        var output = V3.Migrate(
        [
            V3.Event("command/run", 0, 1, V3.Obj(
                ("commandId", V3.Str("cmd")),
                ("name", V3.Str("test")),
                ("source", V3.Obj(("kind", V3.Str("user")))))),
            V3.Event("command/done", 1, 1, V3.Obj(
                ("commandId", V3.Str("cmd")),
                ("kind", V3.Str("error")),
                ("text", V3.Str("failed")))),
        ]);
        Assert.Same(output, V3.Restore(output));
    }

    [Fact]
    public void RemapsASuccessfulCompactionSummaryAndPreservesItsTokenAccounting()
    {
        var summary = V3.Obj(
            ("compactionId", V3.Str("compact")),
            ("summary", V3.Arr(V3.Text("summary"))),
            ("shadowedRange", V3.Obj(("start", V3.Num(2)), ("end", V3.Num(2)))),
            ("shadowedSeqs", V3.Arr(V3.Num(2))),
            ("shadowedTokenCount", V3.Num(123)),
            ("provider", V3.Str("mock")),
            ("model", V3.Str("mock")));
        var output = V3.Migrate(
        [
            .. Opening(),
            V3.Event("user/message", 2, 1, UserMessage(), V3.Append()),
            V3.Event("compaction/start", 3, 1, V3.Obj(("compactionId", V3.Str("compact")), ("turn", V3.Num(1)))),
            V3.Event("compaction/summary", 4, 1, summary),
            V3.Event("compaction/end", 5, 1, V3.Obj(("compactionId", V3.Str("compact")), ("turn", V3.Num(1)))),
        ]);

        Assert.Same(output, V3.Restore(output));
        var migrated = Assert.Single(output.Events, @event => @event.Type == "compaction/summary");
        var expected = summary
            .With("shadowedRange", V3.Obj(("start", V3.Num(3)), ("end", V3.Num(3))))
            .With("shadowedSeqs", V3.Arr(V3.Num(3)));
        Assert.Equal(expected, migrated.Data);
    }

    /// <summary>把一条事件搬到指定序号（上游 <c>dense()</c> 的逐条版本）。</summary>
    private static SessionFormatEvent Rebase(SessionFormatEvent @event, long seq) =>
        @event.With("seq", V3.Num(seq));
}
