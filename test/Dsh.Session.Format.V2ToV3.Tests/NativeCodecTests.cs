namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>v3 的物理解码器与最终还原（上游 <c>migration.spec.ts</c> 的 native 两段）。</summary>
/// <remarks>
/// <b>这里的往返不是"再迁一次"，是"写出去再读回来"。</b> 上游走
/// <c>encodeHeader</c>/<c>encodeEvent</c> → <c>createRestore</c> → <c>finish</c> 的完整目录，
/// 所以每条事件都过了一遍区间压缩与解压。判据是读回来的产物与写出去的一字不差。
/// </remarks>
public sealed class NativeCodecTests
{
    private static SessionFormatHeader Header => V3.SourceHeader(id: "identity");

    private static SessionJsonValue Append => V3.Str("append");

    private static SessionFormatEvent E(string type, SessionJsonValue? data, SessionJsonValue? surfaceOp = null) =>
        surfaceOp is null
            ? V3.Event(type, 0, 42, data)
            : V3.Event(type, 0, 42, data, ("surfaceOp", surfaceOp));

    private static SessionFormatEvent User(string id = "user") =>
        E("user/message", V3.UserMessage(id, id), Append);

    private static SessionFormatEvent Request(string? system = null) => E("request/header", V3.Request(system));

    private static IReadOnlyList<SessionFormatEvent> Opening() =>
    [
        E("turn/start", V3.Obj(("turn", V3.Num(1)))),
        E("step/start", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
    ];

    private static SessionFormatArtifact Migrate(IReadOnlyList<SessionFormatEvent> events) =>
        V3.MigrateAndRestore(V3.Dense([.. events]), Header);

    /// <summary>写出去再读回来（上游 <c>encodeHeader</c>/<c>encodeEvent</c> 那条路）。</summary>
    private static SessionFormatArtifact RoundTrip(SessionFormatArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var codec = ReleasedV3SessionFormatCodec.Instance;
        var restore = V3.Catalog.CreateRestore(
            codec.EncodeHeader(artifact.Header, artifact.InheritedEventCount),
            SessionFormatRestoreOptions.Strict);
        foreach (var @event in artifact.Events)
        {
            restore.DecodeRow(codec.EncodeEvent(@event));
        }

        return restore.Finish();
    }

    [Fact]
    public void RoundTripsSystemMessagesAndEmptyHeadsReturningNoProjectedUserMessageSubstitutes()
    {
        var target = Migrate([.. Opening(), Request("system")]);

        V3.AssertSameArtifact(target, RoundTrip(target));
        Assert.Same(target, V3.Restore(target));
        Assert.DoesNotContain(target.Events, @event => @event.Type == "user/message");
    }

    [Fact]
    public void RejectsRetiredHeaderSystemOnEncodeDecodeAndLogicalRestore()
    {
        var bad = V3.Event("request/header", 2, 42, V3.Request("retired"));
        var encoded = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(bad));
        Assert.Contains("header.system", encoded.Message, StringComparison.Ordinal);

        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            V3.PhysicalV3Header(),
            SessionFormatRecovery.Strict);
        var collector = new SessionFormatEventCollector();
        foreach (var @event in V3.Dense([.. Opening()]))
        {
            decoder.DecodeRow(@event, collector);
        }

        var decoded = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => decoder.DecodeRow(bad, collector));
        Assert.Contains("header.system", decoded.Message, StringComparison.Ordinal);

        var artifact = V3.Artifact([.. V3.Dense([.. Opening()]), bad]);
        var restored = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V3.Restore(artifact));
        Assert.Contains("header.system", restored.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsMalformedNativeSystemPayloadsAndForeignPayloadMembers()
    {
        var target = Migrate(Opening());
        var system = target.Events[2];
        var data = (SessionJsonObject)system.Data;
        var message = (SessionJsonObject)data.Get("message")!;
        var invalid = new[]
        {
            system.WithData(data.With("extra", V3.Num(0))),
            system.WithData(data.With("message", message.With("role", V3.Str("user")))),
            system.WithData(data.With("message", message.With("source", V3.Obj(("kind", V3.Str("user")))))),
            system.WithData(data.With("message", message.With(
                "content",
                V3.Arr(V3.Obj(("type", V3.Str("text")), ("text", V3.Num(12))))))),
            system
                .With("surfaceOp", V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(1))))
                .With("sourceEventSeqs", V3.Arr(V3.Num(0), V3.Num(1))),
        };
        foreach (var bad in invalid)
        {
            var artifact = target with { Events = [target.Events[0], target.Events[1], bad] };
            Assert.ThrowsAny<SessionFormatException>(() => V3.Restore(artifact));
        }

        // 上游这里先用 `decoder.decodeRow(null)` 制造一次"先前的坏行"；本仓的 `DecodeRow`
        // 收的是 `SessionJsonValue`，不接受 null 行（同 `C123` 的边界）。下面这条结构违规
        // 本身在可恢复模式下也是当场抛的，所以那一行不影响判据。
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            V3.PhysicalV3Header(),
            SessionFormatRecovery.Recoverable);
        var collector = new SessionFormatEventCollector();
        foreach (var @event in V3.Dense([.. Opening()]))
        {
            decoder.DecodeRow(@event, collector);
        }

        var retired = V3.Event("request/header", 2, 42, V3.Request("retired"));
        var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => decoder.DecodeRow(retired, collector));
        Assert.Contains("header.system", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsSystemNodesOutsideTheOpenStepAndMixedHeadReplacements()
    {
        var target = Migrate([.. Opening(), User(), Request("system")]);
        var systems = target.Events.Where(@event => @event.Type == "system/message").ToArray();
        Assert.Equal(2, systems.Length);

        var wrongStep = target.Events
            .Select(@event => ReferenceEquals(@event, systems[0])
                ? @event.WithData(((SessionJsonObject)@event.Data).With("step", V3.Num(2)))
                : @event)
            .ToArray();
        var outside = Assert.Throws<SessionFormatException>(() => V3.Restore(target with { Events = wrongStep }));
        Assert.Contains("open step", outside.Message, StringComparison.Ordinal);

        var mixed = target.Events
            .Select(@event => ReferenceEquals(@event, systems[1])
                ? @event
                    .With("surfaceOp", V3.ReplaceV3(2, 3))
                    .With("sourceEventSeqs", V3.Arr(V3.Num(2), V3.Num(3)))
                : @event)
            .ToArray();
        var exact = Assert.Throws<SessionFormatException>(() => V3.Restore(target with { Events = mixed }));
        Assert.Contains("exactly", exact.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RoundTripsInHistorySystemAppendReplacementAndCompactionWithoutShadowingTheHead()
    {
        var baseArtifact = Migrate([.. Opening(), User()]);
        var system = baseArtifact.Events.First(@event => @event.Type == "system/message");
        var message = (SessionJsonObject)((SessionJsonObject)system.Data).Get("message")!;
        var content = V3.Arr(
            V3.Text("tail context"),
            V3.Obj(("type", V3.Str("reasoning")), ("text", V3.Str("retained content"))));
        var appended = system
            .With("seq", V3.Num(4))
            .WithData(((SessionJsonObject)system.Data).With(
                "message",
                message
                    .With("id", V3.Str("tail"))
                    .With("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("context-plugin"))))
                    .With("content", content)));
        var replaced = system
            .With("seq", V3.Num(5))
            .With("sourceEventSeqs", V3.Arr(V3.Num(4)))
            .With("surfaceOp", V3.ReplaceV3(4, 4));
        var prune = E("compaction/prune", V3.Obj(
            ("shadowedRange", V3.Obj(("start", V3.Num(5)), ("end", V3.Num(5)))),
            ("shadowedSeqs", V3.Arr(V3.Num(5))),
            ("shadowedTokenCount", V3.Num(0)))).With("seq", V3.Num(6));
        var checkpoint = E("user/message", V3.UserMessage("checkpoint", "checkpoint"))
            .With("surfaceOp", V3.ReplaceV3(5, 5))
            .With("sourceEventSeqs", V3.Arr(V3.Num(5)))
            .With("seq", V3.Num(7));

        var artifact = baseArtifact with { Events = [.. baseArtifact.Events, appended, replaced, prune, checkpoint] };
        Assert.Same(artifact, V3.Restore(artifact));
        V3.AssertSameArtifact(artifact, RoundTrip(artifact));

        var protectedPrune = prune.WithData(V3.Obj(
            ("shadowedRange", V3.Obj(("start", V3.Num(2)), ("end", V3.Num(2)))),
            ("shadowedSeqs", V3.Arr(V3.Num(2))),
            ("shadowedTokenCount", V3.Num(0))));
        var failure = Assert.Throws<SessionFormatException>(
            () => V3.Restore(baseArtifact with { Events = [.. baseArtifact.Events, appended, replaced, protectedPrune] }));
        Assert.Contains("protected", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsNativeOrdinaryPayloadAndMessageSourceExtensionsDistinctFromStructuralMigrationAdmission()
    {
        var target = Migrate([.. Opening(), User()]);
        var events = target.Events
            .Select(@event => @event.Type == "user/message"
                ? @event.WithData(((SessionJsonObject)@event.Data)
                    .With("installedExtension", V3.Bool(true))
                    .With("source", V3.Obj(("kind", V3.Str("installed-source")), ("revision", V3.Num(1)))))
                : @event)
            .ToArray();
        var native = target with { Events = events };
        Assert.Same(native, V3.Restore(native));

        var unclassified = E("user/message", V3.Obj(
            ("id", V3.Str("user")),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Text("input"))),
            ("installedExtension", V3.Bool(true)),
            ("source", V3.Obj(("kind", V3.Str("user"))))), Append);
        var failure = Assert.Throws<SessionFormatException>(() => Migrate([.. Opening(), unclassified]));
        Assert.Contains("unexpected", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RoundTripsNativeHeaderExtensionsWhileRefusingThemAsUnclassifiedV2Input()
    {
        var data = V3.Request();
        var extendedData = data.With("header", ((SessionJsonObject)data.Get("header")!)
            .With("messagePrefix", V3.Arr(V3.Str("current extension"))));
        var target = Migrate(Opening());
        var extended = V3.Event("request/header", target.Events.Count, 42, extendedData);
        var artifact = target with { Events = [.. target.Events, extended] };

        V3.AssertSameArtifact(artifact, RoundTrip(artifact));

        var failure = Assert.Throws<SessionFormatException>(
            () => Migrate([.. Opening(), V3.Event("request/header", 0, 42, extendedData)]));
        Assert.Contains("unexpected", failure.Message, StringComparison.Ordinal);

        var retired = extended.WithData(extendedData.With(
            "header",
            ((SessionJsonObject)extendedData.Get("header")!).With("system", V3.Str("retired"))));
        Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(retired));
    }

    [Fact]
    public void RetainsEqualGenerationIgnorableEventsButRejectsUnknownRequiredEvents()
    {
        var artifact = V3.Artifact([V3.Event("external/event", 0, 42, V3.Null, ("ignorable", V3.Bool(true)))]);
        Assert.Same(artifact, V3.Restore(artifact));
        var required = V3.Artifact([V3.Event("external/event", 0, 42, V3.Null)]);
        var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V3.Restore(required));
        Assert.Contains("unknown event", failure.Message, StringComparison.Ordinal);
    }

    public static IEnumerable<object?[]> NonV3PhysicalMetadata =>
    [
        [null],
        [SessionJson.Array()],
        [SessionJsonBoolean.False],
        [V3.Obj(("version", V3.Num(2)))],
    ];

    [Theory]
    [MemberData(nameof(NonV3PhysicalMetadata))]
    public void RejectsNonV3PhysicalMetadata(SessionJsonValue? value)
    {
        var failure = Assert.Throws<SessionFormatException>(
            () => ReleasedV3SessionFormatCodec.Instance.DecodeHeader(value!));
        Assert.Contains("format v3 physical", failure.Message, StringComparison.Ordinal);
    }
}
