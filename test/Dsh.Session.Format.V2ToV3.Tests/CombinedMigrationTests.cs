namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>结构、信封规范化与 PTC 改名三条规则叠在同一条日志上（上游 <c>combined-migration.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>前面几份各守一条规则，这一份守"三条同时生效时的取号"：</b> 插入的
/// <c>system/message</c> 会改变后续每一个事件的序号，而替换端点、压缩区间、
/// <c>sourceEventSeqs</c> 又要用**新**序号互相指认。取号错一位，这里就会有一堆
/// 引用指到别处去。
/// </para>
/// <para>
/// <b>走的入口是目录而不是单条边：</b> 物理头写 <c>version: 2</c>，目录自动挑
/// v0→v1→v2→v3 那条链。所以这一份同时也在判"目录把这条边接对了没有"。
/// </para>
/// </remarks>
public sealed class CombinedMigrationTests
{
    private static SessionJsonObject Header => V3.PhysicalV2Header(id: "combined");

    private static SessionJsonObject Config => V3.Config();

    private static SessionJsonObject Message => V3.Obj(
        ("id", V3.Str("tools-code-mode:message")),
        ("role", V3.Str("user")),
        ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-code-mode")))),
        ("content", V3.Arr(V3.Text("tool/code-dispatch tools-code-mode"))));

    private static SessionJsonObject Outer => V3.Obj(
        ("rootCallId", V3.Str("tools-code-mode:root")),
        ("parentCallId", V3.Str("tools-code-mode:root")),
        ("subCallId", V3.Str("tools-code-mode:child")),
        ("name", V3.Str("run_code")),
        ("arguments", V3.Obj()));

    private static SessionJsonObject Inner => V3.Obj(
        ("rootCallId", V3.Str("tools-code-mode:root")),
        ("parentCallId", V3.Str("tools-code-mode:child")),
        ("subCallId", V3.Str("tools-ptc:child")),
        ("name", V3.Str("read")),
        ("arguments", V3.Obj(("path", V3.Str("tools-code-mode")))));

    /// <summary>这份日志里 v2 的那一段（测试之间共享，只读）。</summary>
    private static SessionFormatEvent[] Source =>
    [
        V3.Event("turn/start", 0, V3.Obj(("turn", V3.Num(1)))),
        V3.Event("step/start", 1, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
        V3.Event("user/message", 2, Message, ("surfaceOp", V3.Str("append"))),
        V3.Event("request/header", 3, V3.Obj(
            ("reason", V3.Str("initial")),
            ("header", V3.Obj(("config", Config), ("system", V3.Str("prompt")), ("tools", V3.Arr()), ("adapterDefaults", V3.Obj()))))),
        V3.Event("tool/code-dispatch-start", 4, Outer),
        V3.Event("tool/code-dispatch-start", 5, Inner),
        V3.Event("tool/code-dispatch", 6, Inner.With("isError", V3.Bool(false)).With("content", V3.Arr(V3.Text("tool/code-dispatch tools-code-mode")))),
        V3.Event("tool/code-dispatch", 7, Outer.With("isError", V3.Bool(false)).With("content", V3.Arr(V3.Text("tool/code-dispatch tools-code-mode")))),
        V3.Event("compaction/prune", 8, V3.Obj(
            ("shadowedRange", V3.Obj(("start", V3.Num(2)), ("end", V3.Num(2)))),
            ("shadowedSeqs", V3.Arr(V3.Num(2))),
            ("shadowedTokenCount", V3.Num(17)))),
        V3.Event("user/message", 9, Message.With("id", V3.Str("tools-ptc:message")), ("surfaceOp", V3.Replace(2, 2)), ("sourceEventSeqs", V3.Arr(V3.Num(2)))),
        V3.Event("request/header", 10, V3.Obj(
            ("reason", V3.Str("change")),
            ("header", V3.Obj(("config", Config), ("system", V3.Str(string.Empty)), ("tools", V3.Arr()), ("adapterDefaults", V3.Obj()))))),
        V3.Event("step/end", 11, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
        V3.Event("turn/end", 12, V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
    ];

    /// <summary>把 v2 的一条源事件推成它在 v3 里该有的样子（上游 <c>assertComposite</c> 的那张表）。</summary>
    /// <remarks>
    /// <b>取号加多少，取决于它前面插了几个系统消息：</b> 源序号 <c>&lt; 2</c> 加 0
    /// （都在第一条空头之前），<c>== 2</c> 加 1，<c>3..9</c> 加 2，<c>&gt;= 10</c> 加 3。
    /// 这三个断点是三个系统消息各自插进来的位置，不是"每三条加一"之类的规律。
    /// </remarks>
    private static SessionFormatEvent Expected(SessionFormatEvent row)
    {
        var offset = row.Seq < 2 ? 0 : row.Seq < 3 ? 1 : row.Seq < 10 ? 2 : 3;
        var expected = row
            .With("seq", V3.Num(row.Seq + offset))
            .With("type", V3.Str(row.Type switch
            {
                "tool/code-dispatch-start" => "tool/ptc-dispatch-start",
                "tool/code-dispatch" => "tool/ptc-dispatch",
                _ => row.Type,
            }));
        if (row.Type == "user/message")
        {
            expected = expected.WithData(((SessionJsonObject)row.Data)
                .With("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-ptc")))));
        }

        if (row.Type == "request/header")
        {
            expected = expected.WithData(V3.Obj(
                ("reason", ((SessionJsonObject)row.Data).Get("reason")!),
                ("header", V3.Obj(("config", Config)))));
        }

        if (row.Type == "compaction/prune")
        {
            expected = expected.WithData(V3.Obj(
                ("shadowedRange", V3.Obj(("start", V3.Num(3)), ("end", V3.Num(3)))),
                ("shadowedSeqs", V3.Arr(V3.Num(3))),
                ("shadowedTokenCount", V3.Num(17))));
        }

        if (row.Seq == 9)
        {
            expected = expected
                .With("surfaceOp", V3.ReplaceV3(3, 3))
                .With("sourceEventSeqs", V3.Arr(V3.Num(3)));
        }

        return expected;
    }

    private static void AssertComposite(IReadOnlyList<SessionFormatEvent> events)
    {
        var systems = events.Where(@event => @event.Type == "system/message").Select(@event =>
        {
            var data = (SessionJsonObject)@event.Data;
            var projected = V3.Obj(
                ("seq", @event.Get("seq")!),
                ("surfaceOp", @event.Get("surfaceOp")!),
                ("content", ((SessionJsonObject)data.Get("message")!).Get("content")!));
            return @event.Get("sourceEventSeqs") is { } sources
                ? projected.With("sourceEventSeqs", sources)
                : projected;
        }).ToArray();

        Assert.Equal(
            (SessionJsonValue[])
            [
                V3.Obj(("seq", V3.Num(2)), ("surfaceOp", V3.Str("append")), ("content", V3.Arr())),
                V3.Obj(
                    ("seq", V3.Num(4)),
                    ("surfaceOp", V3.ReplaceV3(2, 2)),
                    ("content", V3.Arr(V3.Text("prompt"))),
                    ("sourceEventSeqs", V3.Arr(V3.Num(2)))),
                V3.Obj(
                    ("seq", V3.Num(12)),
                    ("surfaceOp", V3.ReplaceV3(4, 4)),
                    ("content", V3.Arr()),
                    ("sourceEventSeqs", V3.Arr(V3.Num(4)))),
            ],
            systems);

        Assert.Equal(
            [.. Source.Select(Expected)],
            [.. events.Where(@event => @event.Type != "system/message").Take(Source.Length)]);
    }

    [Fact]
    public void InsertsAndClearsSystemPromptsWhileRemappingReplacementAndNestedPtcHistoryWithoutRewritingIdentities()
    {
        var source = Source;
        var reader = V3.Catalog.CreateRestore(
            Header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in source)
        {
            reader.DecodeRow(row);
        }

        var target = reader.Finish();

        Assert.Equal(3L, target.Header.Version);
        Assert.Equal(source.Length + 3, target.Events.Count);
        AssertComposite(target.Events);
        Assert.Same(target, V3.Restore(target));

        // 迁移产物能不能当 v3 原生日志读回同一份。
        var native = V3.Catalog.CreateRestore(
            Header.With("version", V3.Num(3)),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in target.Events)
        {
            native.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(row));
        }

        V3.AssertSameArtifact(target, native.Finish());

        // 把内层的 parentCallId 指到不存在的父调用 → 拒（关系层最后一关还在）。
        var mismatch = target.Events.Select(row =>
            row.Type == "tool/ptc-dispatch"
            && ((SessionJsonObject)row.Data).Get("subCallId") is SessionJsonString { Value: "tools-ptc:child" }
                ? row.WithData(Inner
                    .With("parentCallId", V3.Str("missing"))
                    .With("isError", V3.Bool(false))
                    .With("content", V3.Arr()))
                : row).ToArray();
        var failure = Assert.ThrowsAny<SessionFormatException>(
            () => V3.Restore(new SessionFormatArtifact(target.Header, target.InheritedEventCount, mismatch)));
        Assert.Contains("parentCallId", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ComposesHeaderAndScalarPresetRenamesWithEveryStructuralAndCanonicalTransformation()
    {
        var source = Source;
        var selection = V3.Event("agent-preset/selected", source.Length, V3.Obj(("agentPreset", V3.Str("code"))));
        var reader = V3.Catalog.CreateRestore(
            Header.With("agentPreset", V3.Str("code")),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in source.Append(selection))
        {
            reader.DecodeRow(row);
        }

        var target = reader.Finish();

        Assert.Equal(V3.Num(3), target.Header.Get("version"));
        Assert.Equal(V3.Str("ptc"), target.Header.Get("agentPreset"));
        Assert.Equal(
            selection.With("seq", V3.Num(source.Length + 3)).WithData(V3.Obj(("agentPreset", V3.Str("ptc")))),
            target.Events[^1]);
        AssertComposite(target.Events);
        Assert.Same(target, V3.Restore(target));
    }

    [Fact]
    public void RefusesUnauditedV2PresetExtensionsButPreservesNativeNestedPresetData()
    {
        var selection = V3.Event("agent-preset/selected", Source.Length, V3.Obj(
            ("agentPreset", V3.Str("code")),
            ("extension", V3.Obj(("agentPreset", V3.Str("code"))))));
        var reader = V3.Catalog.CreateRestore(
            Header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in Source)
        {
            reader.DecodeRow(row);
        }

        var failure = Assert.ThrowsAny<SessionFormatException>(() => reader.DecodeRow(selection));
        Assert.Contains("unexpected field extension", failure.Message, StringComparison.Ordinal);

        // 同一个载荷在 v3 原生读法下是"已装扩展的正文"，原样保留。
        var native = V3.Catalog.CreateRestore(
            Header.With("version", V3.Num(3)),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        var row0 = selection.With("seq", V3.Num(0));
        native.DecodeRow(row0);
        V3.AssertSame([row0], native.Finish().Events);
    }

    public static IEnumerable<object?[]> ObsoleteV3Rows =>
    [
        ["old replacement fields", 9, "exact replace fields"],
        ["old PTC tag", 4, "unknown event type"],
    ];

    [Theory]
    [MemberData(nameof(ObsoleteV3Rows))]
    public void RejectsObsoleteRowsInNativeV3EncodingDecodingAndRestoration(string name, long seq, string diagnostic)
    {
        Assert.NotEmpty(name);
        var row = Source[seq];

        var encoded = Assert.ThrowsAny<SessionFormatException>(
            () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains(diagnostic, encoded.Message, StringComparison.Ordinal);

        var logicalHeader = ReleasedV3SessionFormatCodec.Instance.DecodeHeader(Header.With("version", V3.Num(3)));
        var restored = Assert.ThrowsAny<SessionFormatException>(
            () => V3.Restore(new SessionFormatArtifact(logicalHeader, 0, [row])));
        Assert.Contains(diagnostic, restored.Message, StringComparison.Ordinal);

        var reader = V3.Catalog.CreateRestore(
            Header.With("version", V3.Num(3)),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
        for (var index = 0L; index < row.Seq; index++)
        {
            reader.DecodeRow(V3.Event("external/event", index, V3.Obj(), ("ignorable", V3.Bool(true))));
        }

        var decoded = Assert.ThrowsAny<SessionFormatException>(() => reader.DecodeRow(row));
        Assert.Contains(diagnostic, decoded.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tool/code-dispatch-start")]
    [InlineData("tool/code-dispatch")]
    public void RefusesRequiredObsoleteTypesDuringRecoverableDecoding(string type)
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            Header.With("version", V3.Num(3)),
            SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        var first = V3.Event("turn/start", 0, V3.Obj(("turn", V3.Num(1))));
        decoder.DecodeRow(first, output);

        Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => decoder.DecodeRow(V3.Event(type, 1, Outer), output));
        V3.AssertSame([first], output.Values);
    }

    [Fact]
    public void RefusesUnsupportedAdmissionAfterACanonicalSemanticTailError()
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            Header.With("version", V3.Num(3)),
            SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        decoder.DecodeRow(V3.Event("turn/start", 0, V3.Obj(("turn", V3.Num(1)))), output);
        // 没有 surfaceOp 的 user/message：语义尾坏了，但可恢复模式先收着。
        decoder.DecodeRow(V3.Event("user/message", 1, Message), output);

        // 但"这一代已经退役的类型"是**扫描层**的拒，不等收尾。
        Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => decoder.DecodeRow(V3.Event("tool/code-dispatch-start", 2, Outer), output));
    }

    [Fact]
    public void WithholdsAMalformedCanonicalTailWithoutAdvancingTheAcceptedInheritedCut()
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            Header.With("version", V3.Num(3)).With("isSeeded", V3.Bool(true)),
            SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        var first = V3.Event("external/event", 0, V3.Obj(), ("ignorable", V3.Bool(true)));
        var marker = V3.Event("session/end-seed", 1, V3.Obj(("inherited", V3.Bool(true))));
        decoder.DecodeRow(first, output);
        decoder.DecodeRow(marker, output);

        // 旧一代的替换字段（start/end）在这一代是坏的。
        decoder.DecodeRow(
            Source[9].With("seq", V3.Num(2))
                .With("sourceEventSeqs", V3.Arr(V3.Num(0)))
                .With("surfaceOp", V3.Replace(0, 0)),
            output);
        decoder.DecodeRow(V3.Event("session/end-seed", 3, V3.Obj(("inherited", V3.Bool(true)))), output);

        Assert.Equal(1L, decoder.Finish(output));
        V3.AssertSame([first, marker], output.Values);

        var failure = Assert.ThrowsAny<SessionFormatException>(
            () => decoder.DecodeRow(
                V3.Event("turn/end", 4, V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
                output));
        Assert.Contains("exact replace fields", failure.Message, StringComparison.Ordinal);
    }

    public static IEnumerable<object?[]> HistoricalDeliveryVersions =>
    [
        [null],
        [0L],
        [1L],
        [2L],
        [4L],
    ];

    [Theory]
    [MemberData(nameof(HistoricalDeliveryVersions))]
    public void PreservesHistoricalDeliveryGenerationWhileRemappingItsEnvelopeAndInheritedCut(long? version)
    {
        var source = Source;
        var header = Header.With("isSeeded", V3.Bool(true)).With("parentSession", V3.Str("parent"));
        var reader = V3.Catalog.CreateRestore(
            header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        var delivery = V3.Obj(
            ("sessionId", V3.Str("parent")),
            ("throughSeq", V3.Num(source.Length - 1)));
        if (version is not null)
        {
            delivery = delivery.With("sessionFormatVersion", V3.Num(version.Value));
        }

        var marker = V3.Event("session-log-deepseek/delivery-accepted", source.Length, delivery);
        var cut = V3.Event("session/end-seed", source.Length + 1, V3.Obj(("inherited", V3.Bool(true))));
        foreach (var row in source.Append(marker).Append(cut))
        {
            reader.DecodeRow(row);
        }

        var target = reader.Finish();

        Assert.Equal(marker.With("seq", V3.Num(source.Length + 3)), target.Events[^2]);
        // 世代号原样保留：它标的是"当年是哪一代写的"，不是本仓的坐标系。
        Assert.Equal(delivery, target.Events[^2].Data);
        Assert.Equal(source.Length + 4, target.InheritedEventCount);
        Assert.Equal(cut.With("seq", V3.Num(target.InheritedEventCount)), target.Events[^1]);
        AssertComposite(target.Events);

        var reopened = V3.Catalog.CreateRestore(
            ReleasedV3SessionFormatCodec.Instance.EncodeHeader(target.Header, target.InheritedEventCount),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in target.Events)
        {
            reopened.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(row));
        }

        V3.AssertSameArtifact(target, reopened.Finish());
    }

    [Fact]
    public void RefusesTargetV3DeliveryActivationAfterReplacementAndPtcMigration()
    {
        var source = Source;
        var reader = V3.Catalog.CreateRestore(
            Header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in source)
        {
            reader.DecodeRow(row);
        }

        var failure = Assert.ThrowsAny<SessionFormatException>(() =>
        {
            reader.DecodeRow(V3.Event("session-log-deepseek/delivery-accepted", source.Length, V3.Obj(
                ("sessionId", V3.Str("combined")),
                ("throughSeq", V3.Num(source.Length - 1)),
                ("sessionFormatVersion", V3.Num(3)))));
            reader.Finish();
        });
        Assert.Contains("format v2 delivery marker claims target format v3", failure.Message, StringComparison.Ordinal);
    }
}
