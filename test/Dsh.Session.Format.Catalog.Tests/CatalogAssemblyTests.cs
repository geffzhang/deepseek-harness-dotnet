namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using static CatalogFixture;

/// <summary>父会话专属目录、历史目录与"已安装会话"校验（上游 <c>children.spec.ts</c> / <c>historical.spec</c> 半边 / <c>current.spec.ts</c>）。</summary>
public sealed class CatalogAssemblyTests
{
    private const string V3Header =
        """{"type":"session","version":3,"id":"parent","createdAt":1,"isSeeded":false,"delegationDepth":0}""";

    private static SessionJsonValue Child(string id) =>
        J(
            Text(
                """{"childId":"@id@","childCreatedAt":2,"descriptorCount":1,"descriptor":{"version":3,"provider":"spawn","mode":"one-shot"}}""",
                ("id", id)));

    /// <summary>
    /// 历史正文必须显式给子会话证据；静态目录的头读取与 v4 原生读取不受影响。
    /// </summary>
    /// <remarks>
    /// <b>三条断言分别钉住三种"能用"与"不能用"。</b> 读头能用（不需要正文）；
    /// 读 v3 正文不能用（要证据）；给一个空数组就能读（空数组是一次声明，`C136`）；
    /// 读 v4 正文能用（当前格式没有目录补全这一步）。
    /// </remarks>
    [Fact]
    public void RequiresExplicitChildrenForHistoricalBodiesWhileKeepingHeaderAndNativeV4Reads()
    {
        Assert.Equal(
            SessionFormatHeaderStatus.MigrationRequired,
            SessionFormatCatalogAssembly.Catalog.ReadHeader(H(V3Header)).Status);

        var error = Assert.ThrowsAny<Exception>(() =>
            SessionFormatCatalogAssembly.Catalog.CreateRestore(H(V3Header), SessionFormatRestoreOptions.Strict));
        Assert.Contains("explicit historical child facts", error.Message, StringComparison.Ordinal);

        var declared = ChildrenCatalog.Create([])
            .CreateRestore(H(V3Header), SessionFormatRestoreOptions.Strict)
            .Finish();
        Assert.Empty(declared.Events);

        var native = SessionFormatCatalogAssembly.Catalog
            .CreateRestore(H("""{"type":"session","version":4,"id":"parent","createdAt":1,"isSeeded":false,"delegationDepth":0}"""),
                SessionFormatRestoreOptions.Strict)
            .Finish();
        Assert.Empty(native.Events);
    }

    /// <summary>
    /// 两份目录各自的还原状态与子会话证据互不串味，且同一份目录可以重复还原。
    /// </summary>
    /// <remarks>
    /// <b>"交错"是这条用例的全部要点。</b> 上游刻意让 <c>first</c>、<c>second</c>、<c>repeated</c>
    /// 三次还原同时活着，然后先收 <c>second</c> 再收 <c>first</c>——若目录把状态挂在
    /// 自己身上（而不是每次 <c>createRestore</c> 新建一份），收尾顺序就会改变结果。
    /// </remarks>
    [Fact]
    public void IsolatesInterleavedRestoresAndChildEvidenceAcrossParentCatalogs()
    {
        var left = ChildrenCatalog.Create([Child("left-child")]);
        var first = left.CreateRestore(H(V3Header), SessionFormatRestoreOptions.Strict);
        var second = ChildrenCatalog.Create([Child("right-child")])
            .CreateRestore(
                H("""{"type":"session","version":3,"id":"other-parent","createdAt":1,"isSeeded":false,"delegationDepth":0}"""),
                SessionFormatRestoreOptions.Strict);
        var repeated = left.CreateRestore(H(V3Header), SessionFormatRestoreOptions.Strict);

        var row = E("""{"type":"feedback/record","seq":0,"time":5,"data":{"text":"retained"}}""");
        first.DecodeRow(row);
        second.DecodeRow(row);
        repeated.DecodeRow(row);

        var right = second.Finish();
        var result = first.Finish();

        AssertSameEvents(
            """
            [
              {"type":"feedback/record","seq":0,"time":5,"data":{"text":"retained"}},
              {"type":"subagent/catalog","seq":1,"time":5,"data":{"version":0,"childId":"left-child","childCreatedAt":2,"mode":"one-shot"}}
            ]
            """,
            result.Events);

        Assert.Equal(2, right.Events.Count);
        Assert.Equal("subagent/catalog", right.Events[1].Type);
        Assert.Equal(
            "right-child",
            (right.Events[1].Data as SessionJsonObject)?.Get("childId") is SessionJsonString child ? child.Value : null);

        var again = repeated.Finish();
        Assert.Equal(result.Events.Count, again.Events.Count);
        AssertSameEvents(SessionJsonText.Render(new SessionJsonArray([.. result.Events])), again.Events);

        // 产出的 v4 头与事件再用静态目录读一遍，必须得到同一份产物。
        var physical = SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(result.Header, result.InheritedEventCount);
        var reopened = SessionFormatCatalogAssembly.Catalog.CreateRestore(SessionFormatHeader.Snapshot(physical), SessionFormatRestoreOptions.Strict);
        foreach (var @event in result.Events)
        {
            reopened.DecodeRow(SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event));
        }

        var reopenedArtifact = reopened.Finish();
        AssertSameEvents(SessionJsonText.Render(new SessionJsonArray([.. result.Events])), reopenedArtifact.Events);
    }

    /// <summary>
    /// 历史目录用 v3 词表：当年不认识、后来才认识的事件在历史路径上**保持原名**。
    /// </summary>
    /// <remarks>
    /// <b>这是两个目录对同一份日志给出不同事件类型的唯一一处，而且是刻意的。</b>
    /// 历史路径要的是"当时那个读者看到的东西"，否则补全父目录时会因为
    /// "子会话里有个我今天才认识的名字"而改变证据的取值。
    /// </remarks>
    [Fact]
    public void HistoricalCatalogKeepsEventsThatLaterBecameKnownUnderTheirOriginalNames()
    {
        var header = H("""{"type":"session","version":3,"id":"old-extension","createdAt":1,"isSeeded":false,"delegationDepth":0}""");
        const string Rows =
            """
            [
              {"type":"feedback/record","seq":0,"time":1,"data":{"text":"saved"}},
              {"type":"developer/message","seq":1,"time":2,"ignorable":true,"surfaceOp":"append","sourceEventSeqs":[0],
               "data":{"content":[{"type":"tool-result","toolCallId":"opaque","content":[]}],"vendor":true}}
            ]
            """;
        var rows = ((SessionJsonArray)J(Rows)).Items.Select(value => SessionFormatEvent.Snapshot(value)).ToArray();

        var historical = HistoricalCatalog.Catalog.CreateRestore(header, SessionFormatRestoreOptions.Strict);
        foreach (var row in rows)
        {
            historical.DecodeRow(row);
        }

        AssertSameEvents(Rows, historical.Finish().Events);

        var current = ChildrenCatalog.Create([]).CreateRestore(header, SessionFormatRestoreOptions.Strict);
        foreach (var row in rows)
        {
            current.DecodeRow(row);
        }

        var artifact = current.Finish();
        Assert.Equal(2, artifact.Events.Count);
        Assert.Equal("feedback/record", artifact.Events[0].Type);
        Assert.Equal("plugin:developer/message", artifact.Events[1].Type);
    }

    /// <summary>历史目录把链截到 v3：两种校验口径都停在 v3，且 v3 输入原样收下。</summary>
    /// <param name="validation">校验口径。</param>
    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void HistoricalCatalogRestoresV3AndPrecedingVersionsWithoutTheCatalogCompletionEdge(SessionFormatValidation validation)
    {
        var header = H("""{"type":"session","version":2,"id":"historical","createdAt":1,"isSeeded":false,"delegationDepth":0}""");

        Assert.Equal(
            SessionFormatHeaderStatus.MigrationRequired,
            HistoricalCatalog.Catalog.ReadHeader(header).Status);

        var options = new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, validation);
        var restored = HistoricalCatalog.Catalog.CreateRestore(header, options).Finish();
        Assert.Equal(3, restored.Header.Version);

        var nativeV3 = HistoricalCatalog.Catalog
            .CreateRestore(
                H("""{"type":"session","version":3,"id":"historical","createdAt":1,"isSeeded":false,"delegationDepth":0}"""),
                options)
            .Finish();
        Assert.Equal(restored.Header.Version, nativeV3.Header.Version);
        Assert.Equal(restored.InheritedEventCount, nativeV3.InheritedEventCount);
        AssertSameEvents(SessionJsonText.Render(new SessionJsonArray([.. restored.Events])), nativeV3.Events);
    }

    /// <summary>把已发布校验的词表换成"认识 / 不认识 <c>developer/message</c>"两种，观察可忽略事件的两条路。</summary>
    /// <param name="knowsDeveloper">本构建是否认识 <c>developer/message</c>。</param>
    /// <remarks>
    /// <para>
    /// <b>这条补的是 `C139` 那个"提前 return"分支的唯一真用例。</b> 上游
    /// <c>developer-history.spec.ts</c> 的第一条：同一个可忽略的 <c>developer/message</c>，
    /// 在**认识**它的构建里必须被拒（数据看起来合法、但我们不该假装懂它），
    /// 在**不认识**它的构建里必须原样穿过。两条方向相反，合起来才排除
    /// "可忽略就一律放行"与"看不懂就一律拒"。
    /// </para>
    /// <para>
    /// <b>它用的目录是临时拼的，不是静态那个。</b> 上游同样 <c>createSessionFormatCatalog({...options, restoreCurrent})
    /// </c> 换掉一条还原器——词表是参数，静态目录里写死的是"全都认识"。
    /// 本仓的 options 是 record，`with` 一下即可。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefersIgnorableDeveloperInterpretationUntilCatalogCompletion(bool knowsDeveloper)
    {
        // 逻辑头不带 type：v4 的白名单只认九个键，type 由编码器补。
        var header = CurrentH(
            """{"version":4,"id":"opaque-developer","createdAt":1,"isSeeded":false,"delegationDepth":0}""");

        SessionFormatEvent[] events =
        [
            E(
                """
                {"type":"developer/message","seq":0,"time":1,"ignorable":true,"surfaceOp":{"future":true},
                 "data":{"message":{"role":"developer","source":{"kind":"plugin"}},"future":true}}
                """),
            E("""{"type":"turn/start","seq":1,"time":2,"data":{"turn":1}}"""),
            E("""{"type":"step/start","seq":2,"time":3,"data":{"turn":1,"step":1}}"""),
        ];

        HashSet<string> known = ["developer/message", "turn/start", "step/start"];
        if (!knowsDeveloper)
        {
            known.Remove("developer/message");
        }

        var catalog = SessionFormatCatalog.Create(SessionFormatCatalogAssembly.Options with
        {
            RestoreCurrent = artifact => ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, known),
        });

        var reader = catalog.CreateRestore(
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, 0),
            SessionFormatRestoreOptions.Strict);
        foreach (var @event in events)
        {
            reader.DecodeRow(@event);
        }

        if (knowsDeveloper)
        {
            // 认得它，就意味着"这份载荷我们该看懂"；而它带着未来字段，所以必须拒。
            Assert.ThrowsAny<Exception>(() => reader.Finish());
        }
        else
        {
            // 不认得且可忽略：整条准入都不跑，原样穿过（`C139` 的提前 return）。
            var artifact = reader.Finish();
            Assert.Equal(3, artifact.Events.Count);
            Assert.Equal(0, artifact.InheritedEventCount);
            Assert.Equal("developer/message", artifact.Events[0].Type);
        }
    }

    /// <summary>
    /// 版本偏移在进入活会话校验之前就被拒，报的是"装的是 v4、拿到 v0"。
    /// </summary>
    /// <remarks>
    /// <b>顺序就是这条用例的全部内容。</b> 把 v0 的头直接交给会话构造函数，报出来会是
    /// "头缺 <c>isSeeded</c>"（v0 用 <c>seedLength</c>）——那是"数据坏了"的说法。
    /// 用户真正需要看到的是"升一下版本"。
    /// </remarks>
    [Fact]
    public void RejectsVersionSkewBeforeEnteringInstalledSessionValidation()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => CurrentSessionValidation.ValidateInstalledCurrentSessionHeader(H(V0Header)));

        Assert.Equal("installed Session format is v4, got v0", error.Message);
    }

    /// <summary>一份合法的当前头能通过活会话校验，且字段逐项投影正确。</summary>
    [Fact]
    public void ProjectsEveryCurrentHeaderFieldIntoTheInstalledSessionHeader()
    {
        var header = CurrentH(
            """
            {"type":"session","version":4,"id":"installed","createdAt":7,"cwd":"C:\\work","parentSession":"up","isSeeded":true,"origin":"subagent","delegationDepth":2,"agentPreset":"fast"}
            """);

        CurrentSessionValidation.ValidateInstalledCurrentSessionHeader(header);

        var projected = CurrentSessionValidation.ToSessionHeader(header);
        Assert.Equal("installed", projected.Id.Value);
        Assert.Equal(7, projected.CreatedAt);
        Assert.Equal("C:\\work", projected.Cwd);
        Assert.Equal("up", projected.ParentSession?.Value);
        Assert.True(projected.IsSeeded);
        Assert.True(projected.IsSubagentOrigin);
        Assert.Equal(2, projected.DelegationDepth);
        Assert.Equal("fast", projected.AgentPreset);
    }

    private const string V0Header =
        """{"type":"session","version":0,"id":"catalog","createdAt":1,"seedLength":0,"delegationDepth":0}""";
}
