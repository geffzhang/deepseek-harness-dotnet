namespace Dsh.Session.Format.Catalog.Tests;

using System.Globalization;
using Dsh.Session.Format;
using static CatalogFixture;

/// <summary>静态目录：v0–v4 五条边逐段对照（上游 <c>catalog.spec.ts</c> 的 <c>it.each</c> 表展开）。</summary>
/// <remarks>
/// <para>
/// <b>这一层的价值不在"能迁"，而在"迁出来的东西逐字段对"。</b> 每条相邻边自己的测试
/// （`Dsh.Session.Format.V0ToV1.Tests` 等）验的是那一段的局部行为；这里验的是
/// **整条链装起来之后**仍然逐字段相同——尤其 v2→v3 那个确定性 id，它跨四条边的序号重排
/// 之后必须还是同一个值。
/// </para>
/// <para>
/// <b>所有 JSON 字面量都不走内插、也不分片。</b> 两条语言规则各堵一条路：<c>$"""…"""</c>
/// 遇到 JSON 收尾的 <c>}}</c> 报 CS9007；<c>string.Concat</c> 分片要求每片是**单行**原始
/// 字符串，而单行原始字符串的内容不许以引号开头或结尾，JSON 分片恰恰两头都是引号 → CS8997。
/// 所以变量一律走 <see cref="CatalogFixture.Text"/> 的 <c>@名字@</c> 占位符，
/// 模板保持完整字面量。这条在 §27 记过一次，本文件是第二次踩。
/// </para>
/// </remarks>
public sealed class CatalogChainTests
{
    private const string V0Header =
        """{"type":"session","version":0,"id":"catalog","createdAt":1,"seedLength":0,"delegationDepth":0}""";

    /// <summary>目录的当前版本就是会话格式版本。</summary>
    [Fact]
    public void CurrentVersionMatchesTheSessionFormatVersion() =>
        Assert.Equal(Dsh.Session.SessionFormats.Version, SessionFormatCatalogAssembly.Catalog.CurrentVersion);

    /// <summary>
    /// 只读头就能说出"要不要迁移"，并给出迁移后的头。
    /// </summary>
    /// <remarks>
    /// v0 的 <c>seedLength: 0</c> 迁到 v4 是 <c>isSeeded: true</c>——"种子的长度是 0"
    /// 与"没有种子"是两件事，前者仍然是播种过的会话（`C128`）。
    /// </remarks>
    [Fact]
    public void ReadsAV0HeaderAsMigrationRequired()
    {
        var result = SessionFormatCatalogAssembly.Catalog.ReadHeader(H(V0Header));

        Assert.Equal(SessionFormatHeaderStatus.MigrationRequired, result.Status);
        Assert.Equal(Dsh.Cosmokit.Optional<long>.Of(0), result.StoredVersion);
        Assert.Equal(4, result.TargetVersion);
        Assert.NotNull(result.Header);
        Assert.Equal(4, result.Header.Version);
        Assert.Equal("catalog", result.Header.Id);
        Assert.Equal(1, result.Header.CreatedAt);
        Assert.True(result.Header.IsSeeded);
        Assert.Equal(0, result.Header.DelegationDepth);
    }

    /// <summary>v1 的一条事件也能走完整条链到当前格式。</summary>
    [Fact]
    public void MigratesAV1BodyToTheCurrentHeader()
    {
        var artifact = Restore(
            ChildrenCatalog.Create([]),
            H("""{"type":"session","version":1,"id":"catalog","createdAt":1,"delegationDepth":0}"""),
            [E("""{"type":"turn/start","seq":0,"time":2,"data":{"turn":1}}""")]);

        Assert.Equal(4, artifact.Header.Version);
        Assert.Equal("catalog", artifact.Header.Id);
        Assert.Single(artifact.Events);
    }

    /// <summary>
    /// 已安装词表还原：普通载荷的**新增成员**原样保留，未知**必需**类型拒收，未知**可忽略**类型放行。
    /// </summary>
    /// <remarks>
    /// 三条合在一条用例里是上游的写法，而且顺序有意义：先证明"加成员不算变化"，
    /// 再证明"加类型（必需）算破坏"，最后证明"加类型（可忽略）不算破坏"。
    /// 单看任何一条都会得出错误的宽松/严格结论。
    /// </remarks>
    [Fact]
    public void RestoresTheInstalledVocabularyWithoutFreezingPayloadAdditions()
    {
        const string CurrentHeader =
            """{"type":"session","version":4,"id":"current-growth","createdAt":1,"isSeeded":false,"delegationDepth":0}""";

        // 方法组不能省可选参数，所以这里写 lambda 而不是 `Select(SessionFormatEvent.Snapshot)`。
        SessionFormatArtifact RestoreRows(string rows) =>
            Restore(ChildrenCatalog.Create([]), H(CurrentHeader), [.. ((SessionJsonArray)J(rows)).Items.Select(value => SessionFormatEvent.Snapshot(value))]);

        const string Extended = """[{"type":"turn/start","seq":0,"time":1,"data":{"turn":1,"postReleaseMember":true}}]""";
        AssertSameEvents(Extended, RestoreRows(Extended).Events);

        var unknown = Assert.ThrowsAny<Exception>(() =>
            RestoreRows("""[{"type":"ordinary/not-installed","seq":0,"time":1,"data":"future"}]"""));
        Assert.Contains("unknown event type", unknown.Message, StringComparison.Ordinal);

        const string Extension = """[{"type":"ordinary/external","seq":0,"time":1,"data":null,"ignorable":true}]""";
        AssertSameEvents(Extension, RestoreRows(Extension).Events);
    }

    /// <summary>
    /// v0 与 v1 的继承前缀（空与非空）都能走完整条链，且切点逐字保留。
    /// </summary>
    /// <param name="version">源版本。</param>
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    public void RestoresInheritedPrefixesThroughEveryAdjacentEdge(long version)
    {
        foreach (var seedLength in new long[] { 0, 1 })
        {
            var header = H(Text(
                """{"type":"session","version":@version@,"id":"seed-chain","createdAt":1,"parentSession":"parent","seedLength":@seedLength@,"delegationDepth":0}""",
                ("version", version.ToString(CultureInfo.InvariantCulture)),
                ("seedLength", seedLength.ToString(CultureInfo.InvariantCulture))));

            IReadOnlyList<SessionFormatEvent> rows = seedLength > 0
                ? [E("""{"type":"feedback/record","seq":0,"time":1,"data":{"text":"inherited"}}""")]
                : [];

            var artifact = Restore(ChildrenCatalog.Create([]), header, rows);

            Assert.Equal(4, artifact.Header.Version);
            Assert.Equal(seedLength, artifact.InheritedEventCount);
            AssertSame(
                Text(
                    """{"type":"session/end-seed","seq":@seq@,"time":1,"data":{"inherited":true}}""",
                    ("seq", seedLength.ToString(CultureInfo.InvariantCulture))),
                artifact.Events[^1]);

            // 源头的版本没有被改写：迁移产出新对象，不改输入。
            Assert.Equal(version, SessionFormatJson.InspectVersion(header));
        }
    }

    /// <summary>
    /// v2→v3 插入的系统头，在整条链装起来之后 id 仍然逐字相同。
    /// </summary>
    /// <param name="isSeeded">源是否播种。</param>
    /// <remarks>
    /// <b>这条是跨实现契约。</b> 那个 id 是
    /// <c>sha256(JSON.stringify([名字, 会话 id, 锚点序号, 锚点类型]))</c>——只要任何一条相邻边
    /// 改动了序号或锚点，它就会变。所以它同时钉住了：v2→v3 的取号顺序、v3→v4 不重排、
    /// 以及拼接的 JSON 口径。
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InsertsTheV3SystemHeadAndRemapsTheInheritedCut(bool isSeeded)
    {
        var header = H(Text(
            """{"type":"session","version":2,"id":"v2-identity","createdAt":1,"isSeeded":@isSeeded@,"delegationDepth":0}""",
            ("isSeeded", isSeeded ? "true" : "false")));

        List<SessionFormatEvent> rows =
        [
            E("""{"type":"turn/start","seq":0,"time":1,"data":{"turn":1}}"""),
            E("""{"type":"step/start","seq":1,"time":2,"data":{"turn":1,"step":1}}"""),
            E("""{"type":"feedback/record","seq":2,"time":3,"data":{"text":"unchanged"}}"""),
        ];
        if (isSeeded)
        {
            rows.Add(E("""{"type":"session/end-seed","seq":3,"time":4,"data":{"inherited":true}}"""));
        }

        var artifact = Restore(ChildrenCatalog.Create([]), header, rows);

        Assert.Equal(4, artifact.Header.Version);
        Assert.Equal("v2-identity", artifact.Header.Id);
        Assert.Equal(isSeeded ? 4 : 0, artifact.InheritedEventCount);

        var expected = string.Concat(
            """
            [
              {"type":"turn/start","seq":0,"time":1,"data":{"turn":1}},
              {"type":"step/start","seq":1,"time":2,"data":{"turn":1,"step":1}},
              {"type":"system/message","seq":2,"time":2,"surfaceOp":"append",
               "data":{"turn":1,"step":1,"message":{"id":"v2-to-v3-system-9673c4ed630de6c21ea6bd6b573094ea8e5e216843a1b572a68657499ad9667b","role":"system","source":{"kind":"system-prompt"},"content":[]}}},
              {"type":"feedback/record","seq":3,"time":3,"data":{"text":"unchanged"}}
            """,
            isSeeded
                ? ",{\"type\":\"session/end-seed\",\"seq\":4,\"time\":4,\"data\":{\"inherited\":true}}"
                : string.Empty,
            "]");
        AssertSameEvents(expected, artifact.Events);
        Assert.Equal(2, SessionFormatJson.InspectVersion(header));
    }

    /// <summary>v2 里无法安全分类的可忽略事件，两种校验口径都拒。</summary>
    /// <param name="validation">校验口径。</param>
    /// <remarks>
    /// <b>走的是带 children 的目录，不是静态目录。</b> v2 头要迁到 v4 必须穿过 v3→v4 那条
    /// "目录补全"边，而静态目录那一条边是 `Declaration.CreateStage`——恒抛（`C136`）。
    /// 上游这条用例用的也是 <c>createSessionFormatCatalogWithChildren([])</c>，
    /// 静态目录只用来读头与读 v4 原生正文。
    /// </remarks>
    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void RefusesUnclassifiedIgnorableV2Events(SessionFormatValidation validation)
    {
        var header = H("""{"type":"session","version":2,"id":"v2-unknown","createdAt":1,"isSeeded":false,"delegationDepth":0}""");
        var row = E("""{"type":"external/event","seq":0,"time":1,"data":{"extra":["unchanged"]},"ignorable":true}""");
        var restore = ChildrenCatalog.Create([]).CreateRestore(
            header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));

        var error = Assert.ThrowsAny<Exception>(() => restore.DecodeRow(row));
        Assert.Contains("cannot safely transform unclassified event external/event", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// PTC 记录（v0/v1/v2 三代）迁到当前格式后，重开一遍必须得到同一份产物。
    /// </summary>
    /// <param name="version">源版本。</param>
    /// <remarks>
    /// <b>这条是整批里最长的一条，而它的价值在"往返"那一半。</b> 前半段钉的是改名与序号重排
    /// （<c>tool/code-dispatch*</c> → <c>tool/ptc-dispatch*</c>、替换端点换成 <c>startSeq/endSeq</c>、
    /// <c>sourceEventSeqs</c> 跟着改），后半段钉的是"产出是真正可再读的当前形态"——
    /// 只要编码器与解码器有一处不对称，重开就会不一样。
    /// </remarks>
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(2L)]
    public void MigratesFrozenPtcRecordsAndReopensTheCurrentRepresentation(long version)
    {
        var headerJson = Text(
            """{"type":"session","version":@version@,"id":"tools-code-mode:session","createdAt":1,"delegationDepth":0@tail@}""",
            ("version", version.ToString(CultureInfo.InvariantCulture)),
            ("tail", version == 2 ? ",\"isSeeded\":false" : string.Empty));
        var header = H(headerJson);

        const string OldId = "tools-code-mode:message";
        const string NewId = "tools-ptc:message";
        const string RootId = "tools-code-mode:root";
        const string ChildId = "tools-code-mode:child";
        const string ReplacementId = "tools-code-mode:replacement";

        static string Message(string id) => Text(
            """{"id":"@id@","role":"user","source":{"kind":"plugin","plugin":"tools-code-mode"},"content":[{"type":"text","text":"tool/code-dispatch-start tools-code-mode tools-ptc"}]}""",
            ("id", id));

        static string Renamed(string id) => Text(
            """{"id":"@id@","role":"user","source":{"kind":"ptc-mode"},"content":[{"type":"text","text":"tool/code-dispatch-start tools-code-mode tools-ptc"}]}""",
            ("id", id));

        var dispatch = Text(
            """{"rootCallId":"@root@","parentCallId":"@root@","subCallId":"@child@","name":"read","arguments":{"text":"tools-code-mode","nested":{"type":"tool/code-dispatch"}}}""",
            ("root", RootId),
            ("child", ChildId));

        var dispatchResult = Text(
            """{"rootCallId":"@root@","parentCallId":"@root@","subCallId":"@child@","name":"read","arguments":{"text":"tools-code-mode","nested":{"type":"tool/code-dispatch"}},"isError":false,"content":[{"type":"text","text":"@child@"}]}""",
            ("root", RootId),
            ("child", ChildId));

        SessionFormatEvent[] rows =
        [
            E("""{"type":"turn/start","seq":0,"time":10,"data":{"turn":1}}"""),
            E("""{"type":"step/start","seq":1,"time":10,"data":{"turn":1,"step":1}}"""),
            E(Text("""{"type":"user/message","seq":2,"time":11,"data":@data@,"surfaceOp":"append"}""", ("data", Message(OldId)))),
            E(Text("""{"type":"user/message","seq":3,"time":12,"data":@data@,"surfaceOp":"append"}""", ("data", Message(NewId)))),
            E(Text(
                """{"type":"agent/inbox/spliced","seq":4,"time":13,"data":{"target":"next-turn","start":0,"inserted":[@first@,@second@]}}""",
                ("first", Message(OldId)),
                ("second", Message(NewId)))),
            E(Text("""{"type":"tool/code-dispatch-start","seq":5,"time":14,"data":@data@}""", ("data", dispatch))),
            E(Text("""{"type":"tool/code-dispatch","seq":6,"time":15,"data":@data@}""", ("data", dispatchResult))),
            E(Text(
                """{"type":"user/message","seq":7,"time":16,"data":@data@,"sourceEventSeqs":[2,3],"surfaceOp":{"op":"replace","start":2,"end":3}}""",
                ("data", Message(ReplacementId)))),
            E("""{"type":"step/end","seq":8,"time":17,"data":{"turn":1,"step":1}}"""),
            E("""{"type":"turn/end","seq":9,"time":17,"data":{"turn":1,"reason":{"kind":"completed"}}}"""),
        ];

        // 断言的是**迁移与往返的值**，用已发布校验。这份产物带 `ptc-mode` 消息来源，
        // 活会话重建读不到它——桥的 `form` 面与插件自定义 kind 还没移植（`C169`）。
        var artifact = Restore(ChildrenCatalog.Create([]), header, rows, SessionFormatValidation.Transformed);

        Assert.Equal(4, artifact.Header.Version);
        Assert.Equal("tools-code-mode:session", artifact.Header.Id);
        Assert.Equal(0, artifact.InheritedEventCount);
        Assert.Equal(11, artifact.Events.Count);

        // 0/1 原样；2 是被插入的系统头（内容由 v2→v3 决定，本用例不重复断言它）。
        AssertSame(SessionJsonText.Render(rows[0]), artifact.Events[0]);
        AssertSame(SessionJsonText.Render(rows[1]), artifact.Events[1]);
        Assert.Equal("system/message", artifact.Events[2].Type);
        Assert.Equal(2, artifact.Events[2].Seq);

        var expected = Text(
            """
            [
              {"type":"user/message","seq":3,"time":11,"data":@message1@,"surfaceOp":"append"},
              {"type":"user/message","seq":4,"time":12,"data":@message2@,"surfaceOp":"append"},
              {"type":"agent/inbox/spliced","seq":5,"time":13,"data":{"target":"next-turn","start":0,"inserted":[@message1@,@message2@]}},
              {"type":"tool/ptc-dispatch-start","seq":6,"time":14,"data":@dispatch@},
              {"type":"tool/ptc-dispatch","seq":7,"time":15,"data":@result@},
              {"type":"user/message","seq":8,"time":16,"data":@message3@,"sourceEventSeqs":[3,4],"surfaceOp":{"op":"replace","startSeq":3,"endSeq":4}},
              {"type":"step/end","seq":9,"time":17,"data":{"turn":1,"step":1}},
              {"type":"turn/end","seq":10,"time":17,"data":{"turn":1,"reason":{"kind":"completed"}}}
            ]
            """,
            ("message1", Renamed(OldId)),
            ("message2", Renamed(NewId)),
            ("message3", Renamed(ReplacementId)),
            ("dispatch", dispatch),
            ("result", dispatchResult));
        AssertSameEvents(expected, artifact.Events.Skip(3).ToArray());

        // 往返：编码成当前格式再读一遍，必须得到同一份产物。
        var currentHeader = SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(
            artifact.Header,
            artifact.InheritedEventCount);
        var currentRows = artifact.Events
            .Select(@event => SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event))
            .ToArray();
        var reopened = Restore(
            SessionFormatCatalogAssembly.Catalog,
            SessionFormatHeader.Snapshot(currentHeader),
            currentRows,
            SessionFormatValidation.Transformed);

        Assert.Equal(artifact.Header.Version, reopened.Header.Version);
        Assert.Equal(artifact.Header.Id, reopened.Header.Id);
        Assert.Equal(artifact.InheritedEventCount, reopened.InheritedEventCount);
        AssertSameEvents(SessionJsonText.Render(new SessionJsonArray([.. artifact.Events])), reopened.Events);

        // 源行没有被改写：本仓的值模型不可变，上游那条 JSON.stringify 对照在这里恒真，
        // 所以只留一条"源数组仍是 10 条"的形状断言。
        Assert.Equal(10, rows.Length);
    }

    /// <summary>v3 输入里已退役的**必需**标签被拒，可忽略的则被命名空间化。</summary>
    /// <param name="validation">校验口径。</param>
    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void RejectsObsoleteRequiredTagsInV3Input(SessionFormatValidation validation)
    {
        var header = H("""{"type":"session","version":3,"id":"native-ptc","createdAt":1,"isSeeded":false,"delegationDepth":0}""");

        foreach (var type in new[] { "tool/code-dispatch-start", "tool/code-dispatch" })
        {
            var required = E(Text("""{"type":"@type@","seq":0,"time":1,"data":null}""", ("type", type)));
            var rejected = ChildrenCatalog.Create([]).CreateRestore(
                header,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));
            var error = Assert.ThrowsAny<Exception>(() => rejected.DecodeRow(required));
            Assert.Contains("unknown event type", error.Message, StringComparison.Ordinal);

            var ignorable = E(Text(
                """{"type":"@type@","seq":0,"time":1,"data":{"text":"tools-code-mode","source":{"kind":"plugin","plugin":"tools-code-mode"}},"ignorable":true}""",
                ("type", type)));
            var accepted = ChildrenCatalog.Create([]).CreateRestore(
                header,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));
            accepted.DecodeRow(ignorable);

            var artifact = accepted.Finish();
            Assert.Single(artifact.Events);
            Assert.Equal("plugin:" + type, artifact.Events[0].Type);
        }
    }

    /// <summary>v2 输入里出现 v3 的 PTC 标签是撞名，无论可忽略与否都拒。</summary>
    /// <param name="validation">校验口径。</param>
    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void RefusesV3DispatchTagCollisionsInV2Input(SessionFormatValidation validation)
    {
        var header = H("""{"type":"session","version":2,"id":"v2-collision","createdAt":1,"isSeeded":false,"delegationDepth":0}""");

        foreach (var type in new[] { "tool/ptc-dispatch-start", "tool/ptc-dispatch" })
        {
            foreach (var ignorable in new[] { false, true })
            {
                var restore = ChildrenCatalog.Create([]).CreateRestore(
                    header,
                    new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));
                var row = E(Text(
                    """{"type":"@type@","seq":0,"time":1,"data":null@tail@}""",
                    ("type", type),
                    ("tail", ignorable ? ",\"ignorable\":true" : string.Empty)));

                var error = Assert.ThrowsAny<Exception>(() => restore.DecodeRow(row));
                Assert.Contains("format v2", error.Message, StringComparison.Ordinal);
                Assert.Contains("ptc-dispatch", error.Message, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>v2 自己的 PTC 标签（可忽略）被改名成 v3 的名字，不是被拒。</summary>
    /// <param name="validation">校验口径。</param>
    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void RenamesV2OwnedIgnorableDispatchTags(SessionFormatValidation validation)
    {
        var header = H("""{"type":"session","version":2,"id":"v2-owned","createdAt":1,"isSeeded":false,"delegationDepth":0}""");
        const string Dispatch =
            """{"rootCallId":"root","parentCallId":"root","subCallId":"child","name":"read","arguments":{}}""";
        const string DispatchResult =
            """{"rootCallId":"root","parentCallId":"root","subCallId":"child","name":"read","arguments":{},"isError":false,"content":[]}""";

        SessionFormatEvent[] rows =
        [
            E("""{"type":"turn/start","seq":0,"time":1,"data":{"turn":1}}"""),
            E(Text("""{"type":"tool/code-dispatch-start","seq":1,"time":2,"data":@data@,"ignorable":true}""", ("data", Dispatch))),
            E(Text("""{"type":"tool/code-dispatch","seq":2,"time":3,"data":@data@,"ignorable":true}""", ("data", DispatchResult))),
        ];

        var artifact = Restore(ChildrenCatalog.Create([]), header, rows, validation);

        Assert.Equal(3, artifact.Events.Count);
        Assert.Equal("turn/start", artifact.Events[0].Type);
        Assert.Equal("tool/ptc-dispatch-start", artifact.Events[1].Type);
        Assert.Equal("tool/ptc-dispatch", artifact.Events[2].Type);
    }

    /// <summary>v2 输入里出现 v3 的投递标记：拒，且文案点明"声称的目标格式是 v3"。</summary>
    /// <param name="validation">校验口径。</param>
    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void RefusesAV3DeliveryMarkerInV2Input(SessionFormatValidation validation)
    {
        var header = H("""{"type":"session","version":2,"id":"future-delivery","createdAt":1,"isSeeded":false,"delegationDepth":0}""");
        var restore = ChildrenCatalog.Create([]).CreateRestore(
            header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation));

        restore.DecodeRow(E("""{"type":"feedback/record","seq":0,"time":1,"data":{"text":"unaccepted"}}"""));

        var error = Assert.ThrowsAny<Exception>(() =>
        {
            restore.DecodeRow(E(
                """{"type":"session-log-deepseek/delivery-accepted","seq":1,"time":2,"data":{"sessionId":"future-delivery","throughSeq":0,"sessionFormatVersion":3}}"""));
            restore.Finish();
        });

        Assert.Contains("format v2 delivery marker claims target format v3", error.Message, StringComparison.Ordinal);
    }

    /// <summary>流式迁移收尾给出目标头与密集的行。</summary>
    [Fact]
    public void FinishesAStreamingMigrationWithTheTargetHeaderAndDenseRows()
    {
        var restore = ChildrenCatalog.Create([]).CreateRestore(
            H("""{"type":"session","version":1,"id":"streaming","createdAt":1,"delegationDepth":0}"""),
            SessionFormatRestoreOptions.Strict);

        restore.DecodeRow(E("""{"type":"feedback/record","seq":0,"time":2,"data":{"text":"retained"}}"""));

        var artifact = restore.Finish();
        Assert.Equal(4, artifact.Header.Version);
        Assert.Equal("streaming", artifact.Header.Id);
        Assert.Equal(0, artifact.InheritedEventCount);
        Assert.Single(artifact.Events);
        Assert.Equal("feedback/record", artifact.Events[0].Type);
        Assert.Equal(0, artifact.Events[0].Seq);
    }
}
