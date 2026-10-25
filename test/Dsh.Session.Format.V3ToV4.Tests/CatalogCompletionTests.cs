namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>父会话 catalog 的补全（上游 <c>catalog-completion.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>补全的方向是"只加缺的，不改有的"。</b> 已有的事实一个字节都不动；缺的那些按
/// <c>childCreatedAt</c> 升序、同刻按 <c>childId</c> 字典序追加，用的时间戳是**最后一条事件的时刻**。
/// 而"这个父会话有没有这个子会话"只认最后一条继承标记之后的那批记录——前面的都属于祖先。
/// </para>
/// <para>
/// <b>子会话证据解释不出来时降级，不拒收整份日志。</b> 没有描述符、描述符版本不认识、
/// 或者有好几条自有描述符，三种情况都变成一条 <c>{version:1, mode:'unknown'}</c> 的事实——
/// "不知道"本身是可以落盘的答案。
/// </para>
/// </remarks>
public sealed class CatalogCompletionTests
{
    private static SessionFormatHeader Header => V4.Source(id: "parent", createdAt: 1);

    private static SessionJsonObject Child => V4.O(
        """{"version":0,"childId":"child","childCreatedAt":2,"mode":"continuable","label":"child task"}""");

    private static SessionFormatEvent[] NotEmpty(IEnumerable<SessionFormatEvent> events) => [.. events];

    /// <summary>上游的 <c>migrate()</c>：先把"目录事实"包成一份合成的描述符证据。</summary>
    private static (long Cut, SessionFormatEvent[] Events) Migrate(
        IReadOnlyList<SessionFormatEvent> events,
        IReadOnlyList<SessionJsonValue> facts,
        bool seeded = false,
        long? cut = null,
        bool run = false)
    {
        var children = facts.Select(Evidence).ToArray();
        var migration = SessionFormatV3ToV4Migration.Create(children);
        var sourceHeader = V4.Source(id: "parent", createdAt: 1, isSeeded: seeded, parent: seeded ? "ancestor" : null);
        var target = migration.MigrateHeader(sourceHeader);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            sourceHeader,
            target,
            cut is not null ? Dsh.Cosmokit.Optional<long>.Of(cut.Value)
                : seeded ? Dsh.Cosmokit.Optional<long>.Unset : Dsh.Cosmokit.Optional<long>.Of(0),
            SessionFormatSourceKind.Decoded));
        var output = new SessionFormatEventCollector();
        if (run)
        {
            stage.TransformRun(new IdentityRun(events), output);
        }
        else
        {
            foreach (var @event in events)
            {
                stage.TransformEvent(@event, output);
            }
        }

        return (stage.Finish(output), NotEmpty(output.Values));
    }

    /// <summary>把一条已发布的目录事实变成"历史子会话证据"。</summary>
    private static SessionJsonValue Evidence(SessionJsonValue value)
    {
        if (value is not SessionJsonObject fact || !fact.ContainsKey("version"))
        {
            return value;
        }

        var normalized = V4Facts.CatalogFact(value);
        var descriptor = V4.Obj(
            ("version", V4.Num(3)),
            ("provider", V4.Str("spawn")),
            ("mode", normalized.Get("mode")!));
        if (normalized.Get("label") is not null)
        {
            descriptor = descriptor.With("label", normalized.Get("label")!);
        }

        return V4.Obj(
            ("childId", normalized.Get("childId")!),
            ("childCreatedAt", normalized.Get("childCreatedAt")!),
            ("descriptorCount", V4.Num(1)),
            ("descriptor", descriptor));
    }

    private static SessionJsonObject Fact(SessionFormatEvent @event) => (SessionJsonObject)@event.Data!;

    [Fact]
    public void InterpretsV1DescriptorsAndIncludesAnEvidenceSourcePathInDiagnostics()
    {
        var fact = V4Facts.ChildCatalogFact(V4.O("""
            {"childId":"child","childCreatedAt":2,"descriptorCount":1,
             "descriptor":{"version":1,"provider":"spawn","label":"legacy child"}}
            """));
        Assert.Equal(
            SessionJsonText.Render(V4.O(
                """{"version":0,"childId":"child","childCreatedAt":2,"mode":"continuable","label":"legacy child"}""")),
            SessionJsonText.Render(fact!));
        Assert.Equal(
            "Session child (raw log: /tmp/session.v3.jsonl)",
            V4Facts.ChildCatalogSubject(V4.O(
                """{"childId":"child","sourcePath":"/tmp/session.v3.jsonl"}""")));
    }

    [Fact]
    public void AppendsDeterministicChildFactsWithoutChangingSourceEvents()
    {
        SessionFormatEvent[] source = [V4.Event("feedback/record", 0, 10, V4.O("""{"text":"retained"}"""))];
        var result = Migrate(source, [Child]);
        Assert.Same(source[0], result.Events[0]);
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(V4.Event("subagent/catalog", 1, 10, Child))),
            SessionJsonText.Render(V4.Arr(result.Events[1])));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(result.Events)),
            SessionJsonText.Render(V4.Arr(Migrate(source, [Child]).Events)));
        Assert.Single(source);
    }

    [Fact]
    public void PreservesExistingFactsAndAddsOnlyMissingChildren()
    {
        SessionFormatEvent[] source = [V4.Event("subagent/catalog", 0, 5, Child)];
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(source)),
            SessionJsonText.Render(V4.Arr(Migrate(source, [Child, Child]).Events)));
        Assert.Equal(2, Migrate(source, [Child, Child.With("childId", V4.Str("second"))]).Events.Length);
    }

    [Fact]
    public void DoesNotTreatInheritedCatalogMembershipAsOwned()
    {
        SessionFormatEvent[] source =
        [
            V4.Event("subagent/catalog", 0, 1, Child),
            V4.Event("session/end-seed", 1, 2, V4.O("""{"inherited":true}""")),
        ];
        var result = Migrate(source, [Child], seeded: true);
        Assert.Equal(1, result.Cut);
        Assert.Equal("subagent/catalog", result.Events[2].Type);
        Assert.Equal(2, result.Events[2].Seq);
        Assert.Equal(SessionJsonText.Render(Child), SessionJsonText.Render(Fact(result.Events[2])));
    }

    [Fact]
    public void ValidatesCatalogPayloadsOnlyAfterTheFinalInheritedSeedMarker()
    {
        var opaque = V4.Event("subagent/catalog", 0, 1, V4.O("""{"version":99}"""));
        var seed = V4.Event("session/end-seed", 1, 2, V4.O("""{"inherited":true}"""));
        SessionFormatEvent[] source = [opaque, seed, opaque.With("seq", V4.Num(2)), seed.With("seq", V4.Num(3))];
        Assert.Equal(
            SessionJsonText.Render(V4.Arr([.. source, V4.Event("subagent/catalog", 4, 2, Child)])),
            SessionJsonText.Render(V4.Arr(Migrate(source, [Child], seeded: true).Events)));

        Assert.Contains(
            "supported versioned",
            Assert.ThrowsAny<Exception>(() =>
                Migrate([.. source, opaque.With("seq", V4.Num(4))], [], seeded: true)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "supported versioned",
            Assert.ThrowsAny<Exception>(() => Migrate([opaque], [])).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresExplicitCorpusFactsAndRefusesConflictingIdentities()
    {
        Assert.Contains(
            "explicit historical child facts",
            Assert.ThrowsAny<Exception>(() => SessionFormatV3ToV4Migration.Declaration.CreateStage(
                new SessionFormatMigrationStageInput(
                    Header,
                    V4.Header(id: "parent", createdAt: 1),
                    Dsh.Cosmokit.Optional<long>.Of(0),
                    SessionFormatSourceKind.Decoded))).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "supported versioned",
            Assert.ThrowsAny<Exception>(() => Migrate([], [Child.With("mode", V4.Str("invalid"))])).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "conflicts",
            Assert.ThrowsAny<Exception>(() => Migrate(
                [V4.Event("subagent/catalog", 0, 2, Child)],
                [Child.With("childCreatedAt", V4.Num(3))])).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractsTheOwnDescriptorAfterAForkPrefix()
    {
        var artifact = new SessionFormatArtifact(
            V4.Header(id: "child", createdAt: 2, isSeeded: true, parent: "parent").With("origin", V4.Str("subagent")),
            1,
            [
                V4.Event("subagent/descriptor", 0, 1, V4.O("""{"version":3,"mode":"one-shot","provider":"fork"}""")),
                V4.Event("subagent/descriptor", 1, 2, V4.O("""{"version":3,"mode":"continuable","provider":"fork","label":"child task"}""")),
            ]);
        Assert.Equal(
            SessionJsonText.Render(Child),
            SessionJsonText.Render(V4Facts.ChildCatalogFact(V4Facts.HistoricalChildCatalogSource(artifact))!));

        // 继承切点设为 0（或干脆没有事件）时，"恰好一条自有描述符"就不成立 → 降级成 unknown。
        foreach (var source in new[]
        {
            V4Facts.HistoricalChildCatalogSource(new SessionFormatArtifact(artifact.Header, 0, artifact.Events)),
            V4Facts.HistoricalChildCatalogSource(new SessionFormatArtifact(artifact.Header, 1, [])),
        })
        {
            var events = Migrate([], [source]).Events;
            Assert.Single(events);
            Assert.Equal("child", ((SessionJsonString)Fact(events[0]).Get("childId")!).Value);
            Assert.Equal("unknown", ((SessionJsonString)Fact(events[0]).Get("mode")!).Value);
        }
    }

    [Fact]
    public void OrdersTiedAndDifferentlyDatedChildrenIndependentlyOfDirectoryEnumeration()
    {
        var children = new SessionJsonValue[]
        {
            Child.With("childId", V4.Str("z")),
            Child.With("childId", V4.Str("a")),
            Child.With("childId", V4.Str("first")).With("childCreatedAt", V4.Num(1)),
        };
        var events = Migrate([], children).Events;
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(children[2], children[1], children[0])),
            SessionJsonText.Render(V4.Arr([.. events.Select(e => (SessionJsonValue)Fact(e))])));
        Assert.Equal(1, events[0].Time);
    }

    [Fact]
    public void RejectsDuplicatesSparseEventsAndMissingOrInconsistentSeedCuts()
    {
        var catalog = V4.Event("subagent/catalog", 0, 1, Child);
        Assert.Contains("duplicate", Assert.ThrowsAny<Exception>(() => Migrate([catalog, catalog.With("seq", V4.Num(1))], [])).Message, StringComparison.Ordinal);
        Assert.Contains("dense", Assert.ThrowsAny<Exception>(() => Migrate([catalog.With("seq", V4.Num(1))], [])).Message, StringComparison.Ordinal);
        Assert.Contains("inherited event count", Assert.ThrowsAny<Exception>(() => Migrate([], [], seeded: true)).Message, StringComparison.Ordinal);
        Assert.Contains("disagrees", Assert.ThrowsAny<Exception>(() => Migrate([], [], cut: 1)).Message, StringComparison.Ordinal);
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(catalog)),
            SessionJsonText.Render(V4.Arr(Migrate([catalog], [], run: true).Events)));
    }

    [Fact]
    public void RefusesTargetDeliveryActivationAndInvalidCurrentDeliveryOwnership()
    {
        var preceding = V4.Event("feedback/record", 0, 1, V4.O("""{"text":"prior"}"""));
        var delivery = V4.Event(
            "session-log-deepseek/delivery-accepted",
            1,
            1,
            V4.O("""{"sessionId":"other","throughSeq":0,"sessionFormatVersion":4}"""));
        Assert.Contains(
            "claims target format v4",
            Assert.ThrowsAny<Exception>(() => Migrate([preceding, delivery], [])).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "wrong Session",
            Assert.ThrowsAny<Exception>(() => Migrate(
                [preceding, delivery.WithData(((SessionJsonObject)delivery.Data!).With("sessionFormatVersion", V4.Num(3)))],
                [])).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsUnknownChildrenWhileValidatingAvailableDescriptorFields()
    {
        var header = V4.Source(id: "parent", createdAt: 1).With("origin", V4.Str("subagent")).With("parentSession", V4.Str("parent"));
        var artifact = new SessionFormatArtifact(header, 0, []);
        Assert.Contains(
            "direct parent",
            Assert.ThrowsAny<Exception>(() => V4Facts.HistoricalChildCatalogSource(
                new SessionFormatArtifact(V4.Source(id: "parent", createdAt: 1), 0, []))).Message,
            StringComparison.Ordinal);

        foreach (var data in new SessionJsonValue[]
        {
            V4.Null,
            V4.Obj(),
            V4.O("""{"version":4,"mode":"one-shot","provider":"spawn"}"""),
        })
        {
            var source = V4Facts.HistoricalChildCatalogSource(new SessionFormatArtifact(
                header,
                0,
                [V4.Event("subagent/descriptor", 0, 1, data)]));
            var events = Migrate([], [source]).Events;
            Assert.Single(events);
            Assert.Equal("parent", ((SessionJsonString)Fact(events[0]).Get("childId")!).Value);
            Assert.Equal("unknown", ((SessionJsonString)Fact(events[0]).Get("mode")!).Value);
        }

        foreach (var value in new SessionJsonValue[]
        {
            V4.Null,
            Child.With("version", V4.Num(2)),
            Child.With("childId", V4.Null),
            Child.With("label", V4.Null),
            Child.With("childCreatedAt", V4.Num(-1)),
        })
        {
            Assert.ThrowsAny<Exception>(() => Migrate([], [value]));
        }

        Assert.Single(Migrate([], [V4.O(
            """{"version":0,"childId":"one-shot","childCreatedAt":2,"mode":"one-shot"}""")]).Events);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"version":99}""")]
    public void RetainsExistingCatalogExtensionsWithoutInterpretingUnavailableDescriptors(string? descriptor)
    {
        var data = Child.With("plugin", V4.Str("retained"));
        SessionFormatEvent[] source = [V4.Event("subagent/catalog", 0, 1, data)];
        var evidence = V4.Obj(
            ("childId", V4.Str("child")),
            ("childCreatedAt", V4.Num(2)),
            ("descriptorCount", V4.Num(descriptor is null ? 0 : 1)),
            ("descriptor", descriptor is null ? V4.Null : V4.O(descriptor)));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(source)),
            SessionJsonText.Render(V4.Arr(Migrate(source, [evidence]).Events)));
    }

    [Fact]
    public void KeepsParentFactsAuthoritativeWhenAChildHasMultipleOwnDescriptors()
    {
        var data = Child.With("extension", V4.Obj(("retained", V4.Bool(true))));
        SessionFormatEvent[] source = [V4.Event("subagent/catalog", 0, 1, data)];
        var evidence = V4.Obj(
            ("childId", V4.Str("child")),
            ("childCreatedAt", V4.Num(2)),
            ("descriptorCount", V4.Num(2)),
            ("descriptor", V4.O(
                """{"version":3,"mode":"one-shot","provider":"spawn","label":"ambiguous child identity"}""")));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(source)),
            SessionJsonText.Render(V4.Arr(Migrate(source, [evidence]).Events)));
        Assert.Contains(
            "conflicts",
            Assert.ThrowsAny<Exception>(() => Migrate(source, [evidence.With("childCreatedAt", V4.Num(3))])).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("multiple")]
    public void ContinuesCatalogBackfillAfterUnavailableChildEvidence(string kind)
    {
        var descriptor = kind switch
        {
            "missing" => V4.Null,
            "unknown" => V4.O("""{"version":99}"""),
            _ => V4.O("""{"version":3,"mode":"one-shot","provider":"spawn"}"""),
        };
        var unavailable = V4.Obj(
            ("childId", V4.Str("unavailable")),
            ("childCreatedAt", V4.Num(1)),
            ("descriptorCount", V4.Num(kind == "missing" ? 0 : kind == "multiple" ? 2 : 1)),
            ("descriptor", descriptor));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(
                V4.Event("subagent/catalog", 0, 1, V4.O(
                    """{"version":1,"childId":"unavailable","childCreatedAt":1,"mode":"unknown"}""")),
                V4.Event("subagent/catalog", 1, 1, Child))),
            SessionJsonText.Render(V4.Arr(Migrate([], [Child, unavailable]).Events)));
    }

    [Fact]
    public void RefusesMalformedSupplementalEvidenceAndKnownDescriptorConflicts()
    {
        foreach (var source in new SessionJsonValue[]
        {
            V4.Null,
            V4.Obj(),
            V4.O("""{"childId":"child","childCreatedAt":2,"descriptor":null,"descriptorCount":-1}"""),
        })
        {
            Assert.ThrowsAny<Exception>(() => Migrate([], [source]));
        }

        var evidence = V4.Obj(
            ("childId", V4.Str("child")),
            ("childCreatedAt", V4.Num(2)),
            ("descriptorCount", V4.Num(1)),
            ("descriptor", V4.O("""{"version":3,"mode":"continuable","label":"child task"}""")));
        Assert.Contains(
            "invalid subagent descriptor provider",
            Assert.ThrowsAny<Exception>(() => Migrate([], [evidence])).Message,
            StringComparison.Ordinal);

        SessionFormatEvent[] existing = [V4.Event("subagent/catalog", 0, 1, Child)];
        var conflicting = evidence.With("descriptor", V4.O(
            """{"version":3,"mode":"continuable","provider":"spawn","label":"different"}"""));
        Assert.Contains(
            "conflicts",
            Assert.ThrowsAny<Exception>(() => Migrate(existing, [conflicting])).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ValidatesPredecessorDeliveryBeforePreservingItsGenerationIdentity()
    {
        var prior = V4.Event("feedback/record", 0, 1, V4.O("""{"text":"prior"}"""));
        var marker = V4.Event(
            "session-log-deepseek/delivery-accepted",
            1,
            1,
            V4.O("""{"sessionId":"ancestor","throughSeq":0,"sessionFormatVersion":3}"""));
        var seed = V4.Event("session/end-seed", 2, 2, V4.O("""{"inherited":true}"""));
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(prior, marker, seed)),
            SessionJsonText.Render(V4.Arr(Migrate([prior, marker, seed], [], seeded: true).Events)));

        Assert.Contains(
            "wrong Session",
            Assert.ThrowsAny<Exception>(() => Migrate([prior, seed.With("seq", V4.Num(1)), marker.With("seq", V4.Num(2))], [], seeded: true)).Message,
            StringComparison.Ordinal);
        Assert.Equal(2, Migrate([prior, marker.WithData(((SessionJsonObject)marker.Data!).With("sessionFormatVersion", V4.Num(2)))], []).Events.Length);
        Assert.Equal(2, Migrate([prior, marker.WithData(((SessionJsonObject)marker.Data!).With("sessionId", V4.Str("parent")))], []).Events.Length);

        var forkSource = V4Facts.HistoricalChildCatalogSource(new SessionFormatArtifact(
            V4.Source(id: "parent", createdAt: 1).With("origin", V4.Str("subagent")).With("parentSession", V4.Str("ancestor")),
            0,
            [V4.Event("subagent/descriptor", 0, 1, V4.O("""{"version":3,"mode":"one-shot","provider":"spawn"}"""))]));
        Assert.Equal(
            SessionJsonText.Render(V4.O(
                """{"version":0,"childId":"parent","childCreatedAt":1,"mode":"one-shot"}""")),
            SessionJsonText.Render(V4Facts.ChildCatalogFact(forkSource)!));
    }

    private sealed class IdentityRun(IReadOnlyList<SessionFormatEvent> events) : ISessionFormatEventRun
    {
        public string RunType => "test";

        public long FirstSeq => events[0].Seq;

        public long EventCount => events.Count;

        public IEnumerable<SessionFormatEvent> Expand() => events;
    }
}
