namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>整条链跑完之后"再做一次原生读"必须原地不动（上游 <c>canonical-regressions.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一份守的是"迁移的产物是不是合法的 v3"：</b> 每条用例都先经目录从 v2 读进来，
/// 再拿 <c>reopen</c>（编码 → 解码）读一遍，要求两次得到同一份。这比"逐条比对期望值"
/// 更狠：它把 v3 的准入、规范化、关系校验全当成了判据的一部分。
/// </para>
/// <para>
/// <b>另外它还守一条很容易写错的边界：</b> 已被本代认识的类型**不能**靠
/// <c>ignorable: true</c> 混成"不透明扩展事件"。<c>ignorable</c> 是给**不认识的**类型
/// 准备的后门，不是给已知类型加元数据的许可。
/// </para>
/// </remarks>
public sealed class CanonicalRegressionTests
{
    private static SessionFormatHeader Header => V3.SourceHeader(id: "canonical:code:session");

    private static SessionJsonObject Config => V3.Obj(
        ("provider", V3.Str("mock")),
        ("model", V3.Str("mock")),
        ("stop", V3.Arr()));

    /// <summary>上游这份的 <c>event()</c>：时间取 <c>seq - 20</c>。</summary>
    private static SessionFormatEvent Event(
        string type,
        long seq,
        SessionJsonValue data,
        params (string Key, SessionJsonValue Value)[] fields) =>
        V3.Event(type, seq, seq - 20, data, fields);

    private static SessionFormatEvent[] Opening =>
    [
        Event("turn/start", 0, V3.Obj(("turn", V3.Num(1)))),
        Event("step/start", 1, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
    ];

    private static SessionJsonObject Message => V3.Obj(
        ("id", V3.Str("message:code:1")),
        ("role", V3.Str("user")),
        ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-code-mode")))),
        ("content", V3.Arr(V3.Text("tools-code-mode tool/code-dispatch code 图片"))));

    private static SessionJsonObject Dispatch => V3.Obj(
        ("rootCallId", V3.Str("root:code:1")),
        ("parentCallId", V3.Str("root:code:1")),
        ("subCallId", V3.Str("root:code:1:code:2")),
        ("name", V3.Str("run_code")),
        ("arguments", V3.Obj(
            ("code", V3.Str("return 3")),
            ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-code-mode")))),
            ("start", V3.Num(4)),
            ("end", V3.Num(6)))));

    /// <summary>经目录从 v2 读进来（上游 <c>restore</c>）。</summary>
    /// <remarks>
    /// <b>版本跟着传进来的头走：</b> 上游是 <c>{ type: 'session', ...sourceHeader }</c>，
    /// 所以传一份 <c>version: 3</c> 的头时走的**不是**迁移链，而是 v3 原生解码。
    /// 这条分岔正是本份 spec 里"原生读法不改名"那几条用例的前提。
    /// </remarks>
    private static SessionFormatArtifact Restore(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? source = null)
    {
        var resolved = source ?? Header;
        var physical = V3.PhysicalV2Header(
            resolved.Id,
            resolved.IsSeeded,
            resolved.ParentSession.HasValue ? resolved.ParentSession.Value : null,
            (resolved.Get("agentPreset") as SessionJsonString)?.Value)
            .With("version", V3.Num(resolved.Version));
        var reader = V3.Catalog.CreateRestore(
            physical,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in events)
        {
            reader.DecodeRow(row);
        }

        return reader.Finish();
    }

    /// <summary>把产物编码再读回来（上游 <c>reopen</c>）。</summary>
    private static SessionFormatArtifact Reopen(SessionFormatArtifact artifact)
    {
        var codec = ReleasedV3SessionFormatCodec.Instance;
        var reader = V3.Catalog.CreateRestore(
            codec.EncodeHeader(artifact.Header, artifact.InheritedEventCount),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        foreach (var row in artifact.Events)
        {
            reader.DecodeRow(codec.EncodeEvent(row));
        }

        return reader.Finish();
    }

    /// <summary>一份播种过的历史：继承来的两轮 + 本地一轮 + PTC 失败 + 替换 + 历史世代水位。</summary>
    private static SessionFormatEvent[] SeededHistory =>
    [
        Event("agent-preset/selected", 0, V3.Obj(("agentPreset", V3.Str("code")))),
        Event("turn/start", 1, V3.Obj(("turn", V3.Num(1)))),
        Event("step/start", 2, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
        Event("request/header", 3, V3.Obj(
            ("reason", V3.Str("initial")),
            ("header", V3.Obj(("config", Config), ("system", V3.Str("seed prompt")), ("tools", V3.Arr()), ("adapterDefaults", V3.Obj()))))),
        Event("user/message", 4, Message, ("surfaceOp", V3.Str("append"))),
        Event("tool/code-dispatch-start", 5, Dispatch),
        Event("tool/code-dispatch", 6, Dispatch.With("isError", V3.Bool(true)).With("content", V3.Arr(V3.Text("tools-code-mode tool/code-dispatch code 图片")))),
        Event("step/end", 7, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
        Event("turn/end", 8, V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
        Event("session-log-deepseek/delivery-accepted", 9, V3.Obj(
            ("sessionId", V3.Str("parent")),
            ("throughSeq", V3.Num(8)),
            ("sessionFormatVersion", V3.Num(2)))),
        Event("session/end-seed", 10, V3.Obj(("inherited", V3.Bool(true)))),
        Event("agent-preset/selected", 11, V3.Obj(("agentPreset", V3.Str("standard")))),
        Event("agent-preset/selected", 12, V3.Obj(("agentPreset", V3.Str("code")))),
        Event("turn/start", 13, V3.Obj(("turn", V3.Num(2)))),
        Event("step/start", 14, V3.Obj(("turn", V3.Num(2)), ("step", V3.Num(1)))),
        Event("request/header", 15, V3.Obj(
            ("reason", V3.Str("change")),
            ("header", V3.Obj(("config", Config), ("system", V3.Str("local prompt")), ("tools", V3.Arr()), ("adapterDefaults", V3.Obj()))))),
        Event(
            "user/message",
            16,
            Message.With("id", V3.Str("message:code:2")),
            ("surfaceOp", V3.Replace(4, 4)),
            ("sourceEventSeqs", V3.Arr(V3.Num(4), V3.Num(6)))),
        Event("step/end", 17, V3.Obj(("turn", V3.Num(2)), ("step", V3.Num(1)))),
        Event("turn/end", 18, V3.Obj(("turn", V3.Num(2)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
    ];

    private static SessionFormatHeader SeededHeader => Header
        .With("isSeeded", V3.Bool(true))
        .With("parentSession", V3.Str("parent"))
        .With("agentPreset", V3.Str("code"));

    [Fact]
    public void KeepsEmptyStopArraysAndNestedToolSchemaValuesWhileOmittingOnlyEmptyHeaderOptionals()
    {
        var tools = V3.Arr(V3.Obj(
            ("name", V3.Str("run_code")),
            ("description", V3.Str(string.Empty)),
            ("parameters", V3.Obj(
                ("type", V3.Str("object")),
                ("properties", V3.Obj()),
                ("required", V3.Arr()),
                ("tools", V3.Arr()),
                ("adapterDefaults", V3.Obj()),
                ("system", V3.Str(string.Empty)),
                ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-code-mode"))))))));
        var first = Event("request/header", 2, V3.Obj(
            ("reason", V3.Str("initial")),
            ("header", V3.Obj(("config", Config), ("system", V3.Str(" \n")), ("tools", tools), ("adapterDefaults", V3.Obj())))));
        var second = Event("request/header", 3, V3.Obj(
            ("reason", V3.Str("series")),
            ("header", V3.Obj(("config", Config), ("system", V3.Str(" \n")), ("tools", V3.Arr()), ("adapterDefaults", V3.Obj())))));

        var target = Restore([.. Opening, first, second]);

        // 非空的 tools 留下（连它里面嵌的 `tools: []` / `system: ""` 一起原样保留）；
        // 顶层的空 tools 与空 adapterDefaults 是"没有"，所以不给这个键。
        Assert.Equal(
            (SessionJsonValue[])
            [
                first.With("seq", V3.Num(4)).WithData(V3.Obj(("reason", V3.Str("initial")), ("header", V3.Obj(("config", Config), ("tools", tools))))),
                second.With("seq", V3.Num(5)).WithData(V3.Obj(("reason", V3.Str("series")), ("header", V3.Obj(("config", Config))))),
            ],
            [.. target.Events.Where(row => row.Type == "request/header")]);

        // 空提示词与"只有空白的提示词"是两回事：前者空数组，后者一个字都不许剪。
        Assert.Equal(
            (SessionJsonValue[])[V3.Arr(), V3.Arr(V3.Text(" \n"))],
            [.. target.Events
                .Where(row => row.Type == "system/message")
                .Select(row => ((SessionJsonObject)((SessionJsonObject)row.Data).Get("message")!).Get("content")!)]);

        V3.AssertSameArtifact(target, Reopen(target));
    }

    [Fact]
    public void PreservesNativeCodePresetsAttributionAndNestedCanonicalLookingExtensionValues()
    {
        var nativeHeader = Header.WithVersion(3).With("agentPreset", V3.Str("code"));
        var extension = V3.Obj(
            ("tools", V3.Arr()),
            ("adapterDefaults", V3.Obj()),
            ("system", V3.Str(string.Empty)),
            ("surfaceOp", V3.Replace(90, 99)),
            ("agentPreset", V3.Str("code")));
        SessionFormatEvent[] rows =
        [
            Event("agent-preset/selected", 0, V3.Obj(("agentPreset", V3.Str("code")), ("extension", extension))),
            Event("turn/start", 1, V3.Obj(("turn", V3.Num(1)))),
            Event("step/start", 2, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
            Event(
                "user/message",
                3,
                Message.With("source", V3.Obj(
                    ("kind", V3.Str("plugin")),
                    ("plugin", V3.Str("tools-code-mode")),
                    ("extension", extension))),
                ("surfaceOp", V3.Str("append"))),
            Event("request/header", 4, V3.Obj(("reason", V3.Str("initial")), ("header", V3.Obj(("config", Config), ("extension", extension))))),
        ];

        var target = Restore(rows, nativeHeader);

        // v3 原生读法：一个字都不改。`tools-code-mode` 只在这条**边**上改名，不是全局替换。
        V3.AssertSameArtifact(V3.Artifact(rows, nativeHeader), target);
        V3.AssertSameArtifact(target, Reopen(target));
    }

    [Fact]
    public void ComposesInheritedAndLocalPresetSelectionsWithShiftedHeadsPtcFailureReplacementAndHistoricalDelivery()
    {
        var source = SeededHistory;

        var target = Restore(source, SeededHeader);

        // 19 条源事件各自的新序号（一张表，不是公式）。
        long[] mappedSeqs = [0, 1, 2, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 19, 20, 21];
        Assert.Equal(3L, target.Header.Version);
        Assert.Equal(V3.Str("ptc"), target.Header.Get("agentPreset"));
        Assert.Equal(12L, target.InheritedEventCount);
        Assert.Equal(
            [.. source.Select((row, index) => ExpectedRow(row, mappedSeqs[index]))],
            [.. target.Events.Where(row => row.Type != "system/message")]);

        Assert.Equal(
            (SessionJsonValue[])
            [
                V3.Obj(("seq", V3.Num(3)), ("time", V3.Num(-18)), ("surfaceOp", V3.Str("append"))),
                V3.Obj(
                    ("seq", V3.Num(4)),
                    ("time", V3.Num(-17)),
                    ("surfaceOp", V3.ReplaceV3(3, 3)),
                    ("sourceEventSeqs", V3.Arr(V3.Num(3)))),
                V3.Obj(
                    ("seq", V3.Num(17)),
                    ("time", V3.Num(-5)),
                    ("surfaceOp", V3.ReplaceV3(4, 4)),
                    ("sourceEventSeqs", V3.Arr(V3.Num(4)))),
            ],
            [.. target.Events.Where(row => row.Type == "system/message").Select(row =>
            {
                var projected = V3.Obj(
                    ("seq", row.Get("seq")!),
                    ("time", row.Get("time")!),
                    ("surfaceOp", row.Get("surfaceOp")!));
                return row.Get("sourceEventSeqs") is { } sources
                    ? projected.With("sourceEventSeqs", sources)
                    : projected;
            })]);

        // 播种标记本身不动：它属于上一代，坐标不该被这一代改写。
        V3.AssertSame([source[10].With("seq", V3.Num(12))], [target.Events[12]]);
        V3.AssertSameArtifact(target, Reopen(target));
    }

    /// <summary>把一条源事件推成它的 v3 形态（上游 <c>composes…</c> 那张 in-line 表）。</summary>
    private static SessionFormatEvent ExpectedRow(SessionFormatEvent row, long seq)
    {
        var expected = row.With("seq", V3.Num(seq));
        var data = (SessionJsonObject)row.Data;
        if (row.Type == "agent-preset/selected" && data.Get("agentPreset") is SessionJsonString { Value: "code" })
        {
            expected = expected.WithData(V3.Obj(("agentPreset", V3.Str("ptc"))));
        }

        if (row.Type == "request/header")
        {
            expected = expected.WithData(V3.Obj(
                ("reason", data.Get("reason")!),
                ("header", V3.Obj(("config", Config)))));
        }

        if (row.Type == "user/message")
        {
            expected = expected.WithData(data.With("source", V3.Obj(
                ("kind", V3.Str("plugin")),
                ("plugin", V3.Str("tools-ptc")))));
        }

        if (row.Type == "tool/code-dispatch-start")
        {
            expected = expected.With("type", V3.Str("tool/ptc-dispatch-start"));
        }

        if (row.Type == "tool/code-dispatch")
        {
            expected = expected.With("type", V3.Str("tool/ptc-dispatch"));
        }

        if (row.Seq == 16)
        {
            expected = expected
                .With("surfaceOp", V3.ReplaceV3(6, 6))
                .With("sourceEventSeqs", V3.Arr(V3.Num(6), V3.Num(8)));
        }

        return expected;
    }

    public static IEnumerable<object?[]> KnownTypes =>
    [
        ["tool/ptc-dispatch-start"],
        ["tool/ptc-dispatch"],
        ["agent-preset/selected"],
        ["session-log-deepseek/delivery-accepted"],
    ];

    [Theory]
    [MemberData(nameof(KnownTypes))]
    public void DoesNotTreatIgnorableKnownTypesAsAnOpaqueEnvelope(string type)
    {
        var target = Restore(SeededHistory, SeededHeader);
        var index = target.Events.Select((row, position) => (row, position))
            .Last(entry => entry.row.Type == type).position;
        var original = target.Events[index];

        foreach (var (key, value) in ((string Key, SessionJsonValue Value)[])[
            ("surfaceOp", V3.Str("append")),
            ("sourceEventSeqs", V3.Arr(V3.Num(0))),
        ])
        {
            var invalid = original.With("ignorable", V3.Bool(true)).With(key, value);

            var encoded = Assert.ThrowsAny<SessionFormatException>(
                () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(invalid));
            Assert.Contains("unexpected field", encoded.Message, StringComparison.Ordinal);

            var events = target.Events.ToArray();
            events[index] = invalid;
            var restored = Assert.ThrowsAny<SessionFormatException>(
                () => V3.Restore(new SessionFormatArtifact(target.Header, target.InheritedEventCount, events)));
            Assert.Contains("unexpected field", restored.Message, StringComparison.Ordinal);

            var reader = V3.Catalog.CreateRestore(
                V3.PhysicalV3Header(target.Header.Id, target.Header.IsSeeded, "parent", "ptc"),
                new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
            for (var position = 0; position < index; position++)
            {
                reader.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(target.Events[position]));
            }

            var decoded = Assert.ThrowsAny<SessionFormatException>(() => reader.DecodeRow(invalid));
            Assert.Contains("unexpected field", decoded.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void RefusesTargetGenerationDeliveryBeforeAndAfterTheInheritedCut(SessionFormatValidation validation)
    {
        foreach (var recovery in (SessionFormatRecovery[])[SessionFormatRecovery.Strict, SessionFormatRecovery.Recoverable])
        {
            foreach (var inherited in (bool[])[true, false])
            {
                var source = SeededHistory;
                var seq = inherited ? 9 : source.Length;
                var marker = Event(
                    "session-log-deepseek/delivery-accepted",
                    seq,
                    V3.Obj(
                        ("sessionId", V3.Str(inherited ? "parent" : "canonical:code:session")),
                        ("throughSeq", V3.Num(8)),
                        ("sessionFormatVersion", V3.Num(3))),
                    ("ignorable", V3.Bool(true)));
                var rows = inherited ? ReplaceAt(source, seq, marker) : [.. source, marker];

                var reader = V3.Catalog.CreateRestore(
                    V3.PhysicalV2Header(
                        SeededHeader.Id,
                        isSeeded: true,
                        parentSession: "parent",
                        agentPreset: "code"),
                    new SessionFormatRestoreOptions(recovery, validation));
                var failure = Assert.ThrowsAny<SessionFormatException>(() =>
                {
                    foreach (var row in rows)
                    {
                        reader.DecodeRow(row);
                    }

                    reader.Finish();
                });
                // 上游 `toThrow('…')` 是**子串**匹配：链式迁移会在前面加一层"这条边拒了"的包装。
                Assert.Contains("format v2 delivery marker claims target format v3", failure.Message, StringComparison.Ordinal);
            }
        }
    }

    private static SessionFormatEvent[] ReplaceAt(SessionFormatEvent[] events, long seq, SessionFormatEvent replacement)
    {
        var copy = (SessionFormatEvent[])events.Clone();
        copy[seq] = replacement;
        return copy;
    }

    [Fact]
    public void RefusesALocalForeignV2WatermarkEvenWhenAnEarlierInheritedWatermarkHasTheSameOwner()
    {
        var source = SeededHistory;
        var local = Event("session-log-deepseek/delivery-accepted", source.Length, V3.Obj(
            ("sessionId", V3.Str("parent")),
            ("throughSeq", V3.Num(8)),
            ("sessionFormatVersion", V3.Num(2))));

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Restore([.. source, local], SeededHeader));
        Assert.Contains("current-generation delivery marker names the wrong Session", failure.Message, StringComparison.Ordinal);

        // 继承区里那条同样是"别人的会话"，但它是对的：它标的是上一代写的。
        Assert.Equal(
            source[9].Data,
            Restore(source, SeededHeader).Events
                .Single(row => row.Type == "session-log-deepseek/delivery-accepted").Data);
    }
}
