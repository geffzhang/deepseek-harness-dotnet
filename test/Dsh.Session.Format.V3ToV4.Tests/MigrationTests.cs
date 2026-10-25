namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>v3 → v4 这条边本身（上游 <c>migration.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>「不变就返回同一实例」在这里是硬判据。</b> <c>migrate()</c> 对一条没有任何需要改写的
/// 事件必须返回**同一个对象**（上游 <c>toBe</c>），因为整条链下游都靠引用相等判断
/// "这一步到底动没动手"。
/// </para>
/// <para>
/// <b>上游的 <c>restore()</c> 走的是会话格式目录（<c>N013</c>）。</b> 这里用
/// <see cref="Chain"/> 把同一段流水线手接起来：v3 物理解码 → 把解码器算出的继承切点
/// 交给 v3→v4 正文阶段 → v4 恢复校验。目录的 <c>finish()</c> 干的就是这三步。
/// </para>
/// <para>
/// <b>唯一没移植的是 <c>it.each([0,1,2,3])</c> 那条四代整链</b>（用 v0/v1 的
/// <c>seedLength: 6</c> 物理头起步、经 v2 的历史目录、最后在 v4 里重开）。它要的正是
/// "跨代目录"这件没移植的东西——记在 <c>N013</c>，不在本批用等价通道勉强拼。
/// </para>
/// </remarks>
public sealed class MigrationTests
{
    private static SessionFormatHeader Header => V4.Source(id: "identity", createdAt: 1);

    // 必须是**字段**不是属性：上游有多处 `toBe` 判的是同一个实例，
    // 写成属性会让每次访问都造新对象（"测试错、实现对"的典型形态）。
    private static readonly SessionFormatEvent Fact =
        V4.Event("feedback/record", 0, 2, V4.O("""{"text":"retained"}"""));

    private static readonly SessionFormatEvent Seed =
        V4.Event("session/end-seed", 1, 3, V4.O("""{"inherited":true}"""));

    private static SessionFormatEvent Delivery(string? versionJson, string sessionId = "identity") => V4.Event(
        "session-log-deepseek/delivery-accepted",
        1,
        3,
        V4.O("""{"sessionId":"@id@","throughSeq":0@version@}"""
            .Replace("@id@", sessionId, StringComparison.Ordinal)
            .Replace(
                "@version@",
                versionJson is null ? string.Empty : ",\"sessionFormatVersion\":" + versionJson,
                StringComparison.Ordinal)));

    private static SessionFormatHeader Seeded(string? parent = "ancestor") =>
        V4.Source(id: "identity", createdAt: 1, isSeeded: true, parent: parent);

    /// <summary>跑一遍正文阶段；<paramref name="cut"/> 省略表示"调用方没声明切点"。</summary>
    private static (IReadOnlyList<SessionFormatEvent> Events, long Cut) Migrate(
        IEnumerable<SessionFormatEvent> rows,
        SessionFormatHeader? source = null,
        long? cut = null) =>
        V4.Migrate(rows, source ?? Header, cut);

    /// <summary>v3 物理解码 → v3→v4 正文 → v4 恢复（目录 <c>restore()</c> 的等价物）。</summary>
    private static SessionFormatArtifact Chain(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? source = null,
        SessionFormatRecovery recovery = SessionFormatRecovery.Strict)
    {
        var sourceHeader = source ?? Header;
        var codec = ReleasedV3SessionFormatCodec.Instance;
        var decoder = codec.CreateDecoder(V4.Physical(sourceHeader), recovery);
        var collector = new SessionFormatEventCollector();
        foreach (var @event in events)
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        var sourceCut = decoder.Finish(collector);
        var migration = SessionFormatV3ToV4Migration.Create([]);
        var target = migration.MigrateHeader(decoder.Header);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            decoder.Header,
            target,
            Optional<long>.Of(sourceCut),
            SessionFormatSourceKind.Decoded));
        var output = new SessionFormatEventCollector();
        foreach (var @event in collector.Values)
        {
            stage.TransformEvent(@event, output);
        }

        var inherited = stage.Finish(output);
        return ReleasedV4Validation.RestoreReleasedV4Artifact(
            new SessionFormatArtifact(target, inherited, output.Values),
            V4.KnownTypes());
    }

    [Fact]
    public void RejectsRequiredV3DeveloperEventsWhilePreservingIgnorableEventsAndNativeV4Admission()
    {
        var rows = new[]
        {
            V4.Event("turn/start", 0, 1, V4.O("""{"turn":1}""")),
            V4.Event("step/start", 1, 2, V4.O("""{"turn":1,"step":1}""")),
            V4.Event("developer/message", 2, 3, V4.O("""
                {"turn":1,"step":1,"message":{"id":"developer","role":"developer",
                 "source":{"kind":"tool-registry"},"content":[]}}
                """), V4.Append()),
            V4.Event("step/end", 3, 4, V4.O("""{"turn":1,"step":1}""")),
            V4.Event("turn/end", 4, 5, V4.O("""{"turn":1,"reason":{"kind":"completed"}}""")),
        };
        const string Detail = "format v3 contains unknown event type \"developer/message\" at seq 2";
        var before = SessionJsonText.Render(V4.Arr(rows));

        var migrated = Assert.ThrowsAny<Exception>(() => Migrate(rows));
        Assert.Contains(Detail, migrated.Message, StringComparison.Ordinal);
        var chained = Assert.ThrowsAny<Exception>(() => Chain(rows));
        Assert.Contains(Detail, chained.Message, StringComparison.Ordinal);

        // 历史 v3 读者：词表里没有 developer/message（这正是"v3 读不懂"）。
        var known = V4.TypesOf(rows);
        known.Remove("developer/message");
        SessionFormatEvent[] v3Events = [.. rows];
        var historical = Assert.ThrowsAny<Exception>(() =>
            ReleasedV3Validation.RestoreReleasedV3Artifact(V4.Artifact(v3Events, Header), known));
        Assert.Contains("unknown event type", historical.Message, StringComparison.Ordinal);

        var ignorable = rows
            .Select(row => row.Type == "developer/message" ? row.With("ignorable", V4.Bool(true)) : row)
            .ToArray();
        var restored = Chain(ignorable);
        Assert.Equal(
            SessionJsonText.Render(V4.Arr([.. ignorable.Select(row => row.Type == "developer/message"
                ? row.WithType("plugin:developer/message")
                : row)])),
            SessionJsonText.Render(V4.Arr([.. restored.Events])));

        // 同样的行在**原生 v4** 里是合法的：v4 认识 developer/message。
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var collector = new SessionFormatEventCollector();
        var native = codec.CreateDecoder(V4.Physical(V4.Header(id: "identity", createdAt: 1)), SessionFormatRecovery.Strict);
        foreach (var row in rows)
        {
            native.DecodeRow(codec.EncodeEvent(row), collector);
        }

        native.Finish(collector);
        Assert.Equal(SessionJsonText.Render(V4.Arr(rows)), SessionJsonText.Render(V4.Arr([.. collector.Values])));
        Assert.Equal(before, SessionJsonText.Render(V4.Arr(rows)));
    }

    [Fact]
    public void RejectsGenericRequiredV3ExtensionsBeforeTargetVocabularyAdmission()
    {
        var required = Fact.WithType("external/required");
        var migrated = Assert.ThrowsAny<Exception>(() => Migrate([required]));
        Assert.Contains(
            "format v3 contains unknown event type \"external/required\" at seq 0",
            migrated.Message,
            StringComparison.Ordinal);
        var chained = Assert.ThrowsAny<Exception>(() => Chain([required]));
        Assert.Contains(
            "format v3 contains unknown event type \"external/required\" at seq 0",
            chained.Message,
            StringComparison.Ordinal);

        var ignorable = required.With("ignorable", V4.Bool(true));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(ignorable.WithType("plugin:external/required"))),
            SessionJsonText.Render(V4.Arr([.. Chain([ignorable]).Events])));
    }

    [Fact]
    public void ChangesOnlyTheHeaderVersionAndRetainsEventObjectsPayloadsTimestampsAndCoordinates()
    {
        var rows = new[] { Fact, Delivery("3") };
        var before = SessionJsonText.Render(V4.Arr(rows));
        Assert.Equal(
            SessionJsonText.Render(V4.Header(id: "identity", createdAt: 1, version: 4)),
            SessionJsonText.Render(SessionFormatV3ToV4Migration.Create([]).MigrateHeader(Header)));

        var migrated = Migrate(rows);
        Assert.Equal(0, migrated.Cut);
        Assert.Equal(SessionJsonText.Render(V4.Arr(rows)), SessionJsonText.Render(V4.Arr([.. migrated.Events])));
        Assert.Same(Fact, migrated.Events[0]);
        Assert.Same(rows[1], migrated.Events[1]);
        Assert.Equal(before, SessionJsonText.Render(V4.Arr(rows)));

        var (stage, _) = V4.Start();
        Assert.Equal(Optional<long>.Of(0), stage.HeaderInheritedEventCount);

        var empty = Migrate([]);
        Assert.Empty(empty.Events);
        Assert.Equal(0, empty.Cut);

        var restored = Chain(rows);
        Assert.Equal(4, restored.Header.Version);
        Assert.Equal(0, restored.InheritedEventCount);
        Assert.Equal(SessionJsonText.Render(V4.Arr(rows)), SessionJsonText.Render(V4.Arr([.. restored.Events])));
    }

    [Fact]
    public void KeepsInterleavedStageStateIndependentAndDerivesAnInheritedCutUnavailableBeforeEof()
    {
        var (inherited, _) = V4.Start(Seeded(), null);
        var (local, _) = V4.Start();
        var first = new SessionFormatEventCollector();
        var second = new SessionFormatEventCollector();
        Assert.False(inherited.HeaderInheritedEventCount.HasValue);
        inherited.TransformEvent(Fact, first);
        local.TransformEvent(Fact, second);
        inherited.TransformEvent(Seed, first);
        Assert.Equal(0, local.Finish(second));
        Assert.Equal(1, inherited.Finish(first));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(Fact, Seed)),
            SessionJsonText.Render(V4.Arr([.. first.Values])));
        Assert.Equal(SessionJsonText.Render(V4.Arr(Fact)), SessionJsonText.Render(V4.Arr([.. second.Values])));

        Assert.Equal(1, Migrate([Fact, Seed], Seeded(), 1).Cut);
    }

    [Fact]
    public void ConsumesCompactRunsWithoutChangingTheirEventValues()
    {
        var (stage, _) = V4.Start();
        var output = new SessionFormatEventCollector();
        stage.TransformRun(new IdentityRun([Fact]), output);
        Assert.Equal(0, stage.Finish(output));
        Assert.Same(Fact, output.Values[0]);
    }

    [Fact]
    public void RejectsSparseSequencesAndInconsistentInheritance()
    {
        Assert.Contains("dense", Assert.ThrowsAny<Exception>(() => Migrate([Fact.With("seq", V4.Num(1))])).Message, StringComparison.Ordinal);
        Assert.Contains("unseeded", Assert.ThrowsAny<Exception>(() => Migrate([Fact, Seed])).Message, StringComparison.Ordinal);
        Assert.Contains("inherited event count", Assert.ThrowsAny<Exception>(() => Migrate([Fact], Seeded())).Message, StringComparison.Ordinal);
        Assert.Contains("disagrees", Assert.ThrowsAny<Exception>(() => Migrate([Fact, Seed], Seeded(), 0)).Message, StringComparison.Ordinal);
        Assert.Contains(
            "inherited event count",
            Assert.ThrowsAny<Exception>(() => Migrate([Fact, Seed.WithData(V4.Obj())], Seeded())).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesTargetGenerationDeliveryWhileRetainingOtherGenerationsUnchanged()
    {
        Assert.Contains("claims target format v4", Assert.ThrowsAny<Exception>(() => Migrate([Fact, Delivery("4")])).Message, StringComparison.Ordinal);
        Assert.Contains("claims target format v4", Assert.ThrowsAny<Exception>(() => Chain([Fact, Delivery("4")])).Message, StringComparison.Ordinal);

        foreach (var version in new[] { null, "0", "1", "2", "3", "5", "99" })
        {
            var marker = Delivery(version);
            Assert.Same(marker, Migrate([Fact, marker]).Events[1]);
            var restored = Chain([Fact, marker]);
            Assert.Equal(SessionJsonText.Render(marker), SessionJsonText.Render(restored.Events[1]));
        }
    }

    [Fact]
    public void ChecksActiveV3CoordinatesBeforeTheDeliveryBecomesHistorical()
    {
        var marker = Delivery("3");
        foreach (var throughSeq in new[] { "-1", "1", "1.5" })
        {
            var row = marker.WithData(((SessionJsonObject)marker.Data!)
                .With("throughSeq", V4.J(throughSeq)));
            Assert.Contains("throughSeq", Assert.ThrowsAny<Exception>(() => Migrate([Fact, row])).Message, StringComparison.Ordinal);
        }

        var emptyId = marker.WithData(((SessionJsonObject)marker.Data!).With("sessionId", V4.Str(string.Empty)));
        Assert.Contains("nonempty", Assert.ThrowsAny<Exception>(() => Migrate([Fact, emptyId])).Message, StringComparison.Ordinal);

        var lateMarker = marker.WithData(((SessionJsonObject)marker.Data!).With("throughSeq", V4.Num(1)));
        Assert.Contains("throughSeq", Assert.ThrowsAny<Exception>(() => Chain([Fact, lateMarker])).Message, StringComparison.Ordinal);

        var historical = marker.WithData(V4.O(
            """{"sessionId":"ancestor","throughSeq":500,"sessionFormatVersion":2}"""));
        var restored = Chain([Fact, historical]);
        Assert.Equal(SessionJsonText.Render(historical), SessionJsonText.Render(restored.Events[1]));
    }

    [Fact]
    public void PermitsForeignActiveDeliveriesOnlyInsideAParentSeed()
    {
        var foreign = Delivery("3", "ancestor");
        Assert.Contains("wrong Session", Assert.ThrowsAny<Exception>(() => Migrate([Fact, foreign])).Message, StringComparison.Ordinal);
        Assert.Contains(
            "wrong Session",
            Assert.ThrowsAny<Exception>(() => Migrate([Fact, foreign], V4.Source(id: "identity", createdAt: 1, parent: "ancestor"))).Message,
            StringComparison.Ordinal);

        SessionFormatEvent[] rows = [Fact, foreign, Seed.With("seq", V4.Num(2))];
        Assert.Equal(2, Migrate(rows, Seeded()).Cut);
        Assert.Contains("wrong Session", Assert.ThrowsAny<Exception>(() => Migrate(rows, Seeded(parent: null))).Message, StringComparison.Ordinal);
        Assert.Contains(
            "wrong Session",
            Assert.ThrowsAny<Exception>(() => Migrate([Fact, Seed, foreign.With("seq", V4.Num(2))], Seeded())).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsUnknownIgnorableValuesAndRefusesUnknownRequiredEvents()
    {
        var opaque = V4.Event(
            "external/opaque",
            0,
            -5,
            V4.O("""{"nested":{"seq":40},"content":["opaque"]}"""),
            ("ignorable", V4.Bool(true)),
            ("surfaceOp", V4.Obj(("future", V4.Obj(("ref", V4.Num(9)))))));
        var restored = Chain([opaque]);
        Assert.Equal(SessionJsonText.Render(opaque.WithType("plugin:external/opaque")), SessionJsonText.Render(restored.Events[0]));

        var required = V4.Event("external/opaque", 0, -5, V4.O("""{"nested":{"seq":40},"content":["opaque"]}"""), ("surfaceOp", V4.Obj(("future", V4.Obj(("ref", V4.Num(9)))))));
        Assert.Contains("unknown event type", Assert.ThrowsAny<Exception>(() => Chain([required])).Message, StringComparison.Ordinal);

        Assert.Contains("time", Assert.ThrowsAny<Exception>(() => Chain([Fact.With("time", V4.Num(1.5))])).Message, StringComparison.Ordinal);
        var extra = Assert.ThrowsAny<Exception>(() => Chain([Fact.With("extra", V4.Num(1))]));
        Assert.True(
            extra.Message.Contains("field", StringComparison.Ordinal)
            || extra.Message.Contains("member", StringComparison.Ordinal),
            extra.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetainsDeliveryInsideANestedInheritedPrefix(bool recoverable)
    {
        var recovery = recoverable ? SessionFormatRecovery.Recoverable : SessionFormatRecovery.Strict;
        var physical = V4.Physical(Seeded());
        var rows = new[] { Fact, Seed, Delivery("3", "ancestor").With("seq", V4.Num(2)), Seed.With("seq", V4.Num(3)) };

        var codec = ReleasedV3SessionFormatCodec.Instance;
        var decoder = codec.CreateDecoder(physical, SessionFormatRecovery.Strict);
        var collector = new SessionFormatEventCollector();
        foreach (var row in rows)
        {
            decoder.DecodeRow(codec.EncodeEvent(row), collector);
        }

        var v3 = ReleasedV3Validation.RestoreReleasedV3Artifact(
            new SessionFormatArtifact(decoder.Header, decoder.Finish(collector), collector.Values),
            V4.TypesOf(rows));
        Assert.Equal(3, v3.InheritedEventCount);

        var chained = Chain(rows, Seeded(), recovery);
        Assert.Equal(v3.InheritedEventCount, chained.InheritedEventCount);
        Assert.Equal(4, chained.Header.Version);
        Assert.Equal(
            SessionJsonText.Render(V4.Arr([.. v3.Events])),
            SessionJsonText.Render(V4.Arr([.. chained.Events])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusesForeignDeliveryAfterTheFinalInheritedCut(bool recoverable)
    {
        var recovery = recoverable ? SessionFormatRecovery.Recoverable : SessionFormatRecovery.Strict;
        SessionFormatEvent[] rows =
        [
            Fact,
            Seed,
            Delivery("3", "ancestor").With("seq", V4.Num(2)),
            Seed.With("seq", V4.Num(3)),
            Delivery("3", "ancestor").With("seq", V4.Num(4)),
        ];
        Assert.Contains("wrong Session", Assert.ThrowsAny<Exception>(() => Chain(rows, Seeded(), recovery)).Message, StringComparison.Ordinal);
    }

    private sealed class IdentityRun(IReadOnlyList<SessionFormatEvent> events) : ISessionFormatEventRun
    {
        public string RunType => "identity";

        public long FirstSeq => events[0].Seq;

        public long EventCount => events.Count;

        public IEnumerable<SessionFormatEvent> Expand() => events;
    }
}
