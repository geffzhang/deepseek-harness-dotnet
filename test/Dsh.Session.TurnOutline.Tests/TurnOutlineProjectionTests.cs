namespace Dsh.Session.TurnOutline.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>turnOutline</c> 投影单元（上游
/// <c>packages/session/session-turn-outline/tests/projection.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两组判据。</b> 第一组走真注册表与真会话：空纲目与检查点行、两回合折叠、草稿只在
/// <c>turn/end</c> 提交、超大块有界切片、空白折叠与预算截断、非人类来源与回合前提示、
/// 每回合至多三次推送、无草稿回合结束与空白提示保持安静、晚挂惰性折、无插件无键与卸载丢键、
/// 检查点回合号必须严格递增。第二组直接折单元或直呼 schema／预览纯函数（受控序号与合成
/// 信封，上游 <c>fabricated envelopes</c>）：有界预读、重复/空草稿同引用、孤儿草稿在边界
/// 清空且已结算回复保持视图引用、回退边界跳过、预览预算边界与 JS 空白集合、声明面与 schema。
/// </para>
/// <para>
/// <b>期望值全部硬编码，不引用生产常量。</b> 键序、预算（50/120）、<c>stateVersion: 2</c> 与
/// 省略号（U+2026）逐字照抄上游。
/// </para>
/// </remarks>
public sealed class TurnOutlineProjectionTests
{
    private static readonly TurnOutlineProjectionUnit Unit = TurnOutlineProjectionUnit.Instance;

    // ---- 注册表驱动（上游第一组 it） -----------------------------------------

    /// <summary>任何回合开始之前服务空纲目，且检查点行是 <c>{ver:2, seq:-1, val:{turns:[],draft:''}}</c>。</summary>
    [Fact]
    public async Task T3391ServesAnEmptyOutlineAndItsCheckpointRowBeforeAnyTurnStarts()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);

        Assert.Equal("[]", Harness.OutlineText(rig));
        var row = rig.Projections.Checkpoint(rig.Session).Row("turnOutline");
        Assert.NotNull(row);
        Assert.Equal(2, row!.Ver);
        Assert.Equal(-1, row.Seq);
        Assert.Equal("""{"turns":[],"draft":""}""", Harness.Text(row.Value));
    }

    /// <summary>条目把边界序号暴露成 <see cref="SessionSeq"/> 强类型（上游 branded seq 断言）。</summary>
    [Fact]
    public void T3392ExposesTheTurnBoundarySeqAsTheStronglyTypedSessionSeq()
    {
        var property = typeof(TurnOutlineEntry).GetProperty(nameof(TurnOutlineEntry.Seq));

        Assert.NotNull(property);
        Assert.Equal(typeof(SessionSeq), property!.PropertyType);

        var entry = new TurnOutlineEntry(1, new SessionSeq(7), "p", "r");
        Assert.Equal(7, entry.Seq.Value);
    }

    /// <summary>按回合折边界序号、首条提示与回合结束时的回复（同回合后续人类消息不覆盖首发预览）。</summary>
    [Fact]
    public async Task T3393FoldsEachTurnWithItsBoundarySeqFirstPromptAndTurnEndResponse()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        var firstBoundary = rig.Session.Append(new TurnStartEvent(1)).Seq;
        _ = Events.AppendPrompt(rig.Session, "hello world");
        _ = Events.AppendPrompt(rig.Session, "a later steer must not replace the prompt");
        _ = Events.AppendAssistant(rig.Session, 1, 1, "first draft answer");
        _ = Events.AppendAssistant(rig.Session, 1, 2, "final answer of turn one");
        _ = Events.EndTurn(rig.Session, 1);
        var secondBoundary = rig.Session.Append(new TurnStartEvent(2)).Seq;
        _ = Events.AppendPrompt(rig.Session, "second prompt");

        Assert.Equal(
            $$"""
            [{"turn":1,"seq":{{firstBoundary.Value}},"prompt":"hello world","response":"final answer of turn one"},{"turn":2,"seq":{{secondBoundary.Value}},"prompt":"second prompt","response":""}]
            """,
            Harness.OutlineText(rig));
    }

    /// <summary>回合还开着时回复保持为空（草稿只在 <c>turn/end</c> 提交），草稿在宿主状态里可见。</summary>
    [Fact]
    public async Task T3394KeepsTheResponseEmptyWhileItsTurnIsStillOpenWithDraftOnlyCommittingAtTurnEnd()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = Events.AppendPrompt(rig.Session, "prompt");
        _ = Events.AppendAssistant(rig.Session, 1, 1, "streamed but unsettled");

        var open = Harness.OutlineOf(rig)!.AsArray();
        Assert.Equal(string.Empty, open[0]!["response"]!.GetValue<string>());

        Assert.True(rig.Projections.TryGetState(rig.Session, "turnOutline", out var state));
        Assert.Equal("streamed but unsettled", state!["draft"]!.GetValue<string>());

        _ = Events.EndTurn(rig.Session, 1);
        var closed = Harness.OutlineOf(rig)!.AsArray();
        Assert.Equal("streamed but unsettled", closed[0]!["response"]!.GetValue<string>());
    }

    /// <summary>单块超长文本只读有界切片（提示 50、回复 120），不整段拼接。</summary>
    [Fact]
    public async Task T3395ReadsABoundedSliceOfOneOversizedTextBlockInsteadOfTheWholePayload()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        _ = rig.Session.Append(new TurnStartEvent(1));
        rig.Session.Append(new UserMessageEvent(new UserMessage(
            new MessageId("m-giant"),
            [new TextBlock($"giant {new string('g', 500_000)}")],
            UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        });
        _ = Events.AppendAssistant(rig.Session, 1, 1, $"answer {new string('a', 500_000)}");
        _ = Events.EndTurn(rig.Session, 1);

        var entry = Harness.OutlineOf(rig)!.AsArray()[0]!.AsObject();
        var prompt = entry["prompt"]!.GetValue<string>();
        var response = entry["response"]!.GetValue<string>();

        Assert.Matches("^giant g+…$", prompt);
        Assert.Equal(50, prompt.Length);
        Assert.Matches("^answer a+…$", response);
        Assert.Equal(120, response.Length);
    }

    /// <summary>空白折叠并按卡片预算截断，带尾部省略号。</summary>
    [Fact]
    public async Task T3396CollapsesWhitespaceAndCapsPreviewsAtTheirCardBudgetsWithAnEllipsis()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        _ = rig.Session.Append(new TurnStartEvent(1));
        rig.Session.Append(new UserMessageEvent(new UserMessage(
            new MessageId("m-spaced"),
            [new TextBlock($"  spaced\n\nprompt\t{new string('p', 80)}"), new TextBlock("never reached past the budget")],
            UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        });
        _ = Events.AppendAssistant(rig.Session, 1, 1, $"answer {new string('r', 200)}");
        _ = Events.EndTurn(rig.Session, 1);

        var entry = Harness.OutlineOf(rig)!.AsArray()[0]!.AsObject();
        var prompt = entry["prompt"]!.GetValue<string>();
        var response = entry["response"]!.GetValue<string>();

        Assert.Matches("^spaced prompt p+…$", prompt);
        Assert.Equal(50, prompt.Length);
        Assert.Matches("^answer r+…$", response);
        Assert.Equal(120, response.Length);
    }

    /// <summary>忽略非人类来源的 <c>user/message</c> 与回合开始前的提示。</summary>
    [Fact]
    public async Task T3397IgnoresNonHumanUserMessageSourcesAndPreTurnPrompts()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        _ = Events.AppendPrompt(rig.Session, "queued before any turn");
        _ = rig.Session.Append(new TurnStartEvent(1));
        rig.Session.Append(new UserMessageEvent(new UserMessage(
            new MessageId("m-injected"),
            [new TextBlock("injected context")],
            new TestInjectorSource()))
        {
            SurfaceOp = SurfaceOp.Append,
        });

        Assert.Equal("""[{"turn":1,"seq":1,"prompt":"","response":""}]""", Harness.OutlineText(rig));
    }

    /// <summary>每回合至多推送三次：边界、提示与结算后的回复。</summary>
    [Fact]
    public async Task T3398PushesAtMostThreeTimesPerTurnBoundaryPromptAndSettledResponse()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        var changes = new List<(long Seq, string? Last)>();
        _ = rig.Projections.OnChanged((_, key, value, seq) =>
        {
            if (key != "turnOutline")
            {
                return;
            }

            var array = Assert.IsType<JsonArray>(value);
            changes.Add((seq.Value, array.Count == 0 ? null : Harness.Text(array[^1])));
        });

        var boundarySeq = rig.Session.Append(new TurnStartEvent(1)).Seq.Value;
        _ = rig.Session.Append(new StepStartEvent(1, 1));
        var promptSeq = Events.AppendPrompt(rig.Session, "hello").Value;
        _ = Events.AppendPrompt(rig.Session, "second human message in the same turn");
        _ = Events.AppendAssistant(rig.Session, 1, 1, "draft one");
        _ = Events.AppendAssistant(rig.Session, 1, 2, "draft two");
        _ = rig.Session.Append(new StepEndEvent(1, 2));
        var endSeq = Events.EndTurn(rig.Session, 1).Value;

        Assert.Equal(new[] { boundarySeq, promptSeq, endSeq }, changes.Select(change => change.Seq).ToArray());
        Assert.Contains("\"response\":\"draft two\"", changes[^1].Last!);
    }

    /// <summary>无草稿的回合结束与回合内空白提示保持安静。</summary>
    [Fact]
    public async Task T3399KeepsQuietOnADraftlessTurnEndAndAnEmptyInTurnPrompt()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = Events.AppendPrompt(rig.Session, " \t  ");
        _ = Events.EndTurn(rig.Session, 1);

        Assert.Equal("""[{"turn":1,"seq":0,"prompt":"","response":""}]""", Harness.OutlineText(rig));
    }

    // ---- 直接折单元（上游 fabricated envelopes 与纯规则） ---------------------

    /// <summary>有界预读与重复/空草稿保持安静；孤儿草稿边界清空；已结算同回复保持视图引用。</summary>
    [Fact]
    public void T3400BoundsPreviewReadingAndKeepsRepeatedOrEmptyDraftsQuiet()
    {
        var baseState = JsonNode.Parse(
            """{"turns":[{"turn":1,"seq":0,"prompt":"p","response":""}],"draft":""}""");
        var airy = new List<ContentBlock>();
        for (var index = 0; index < 40; index++)
        {
            airy.Add(new TextBlock($"w{index}{new string(' ', 20)}"));
        }

        // 非文本块跳过；空白很重的短块会早一步越过原始读取上界，折叠后的短草稿仍带省略号标记未读完。
        var buffered = Unit.Apply(baseState, Events.AssistantAt(9, [new ReasoningBlock("hidden"), .. airy]));
        var draft = buffered!["draft"]!.GetValue<string>();
        Assert.StartsWith("w0 w1 ", draft);
        Assert.EndsWith("…", draft);
        Assert.True(draft.Length < 120);

        // 同一草稿再来一次，或一条没有文本的消息，什么都不变。
        Assert.Same(buffered, Unit.Apply(buffered, Events.AssistantAt(10, [new ReasoningBlock("hidden"), .. airy])));
        Assert.Same(buffered, Unit.Apply(buffered, Events.AssistantAt(11, new TextBlock("   "))));

        // 没有条目可提交的草稿在边界上清掉自己。
        var orphan = JsonNode.Parse("""{"turns":[],"draft":"orphan"}""");
        var cleared = Unit.Apply(orphan, Events.TurnEndAt(11, 1));
        Assert.Equal("""{"turns":[],"draft":""}""", Harness.Text(cleared));

        // 再次结算完全相同的回复时，条目与视图保持同一引用。
        var settled = JsonNode.Parse(
            """{"turns":[{"turn":1,"seq":0,"prompt":"p","response":"done"}],"draft":"done"}""");
        var recommitted = Unit.Apply(settled, Events.TurnEndAt(11, 1));
        Assert.Equal(string.Empty, recommitted!["draft"]!.GetValue<string>());
        var wire = Assert.IsType<ProjectionWire>(Unit.Wire);
        Assert.Same(wire.View(settled), wire.View(recommitted));
    }

    /// <summary>不前进的回合号边界被跳过（回退回合号返回同一引用）。</summary>
    [Fact]
    public void T3401SkipsABoundaryThatDoesNotAdvanceTheTurnNumber()
    {
        var state = JsonNode.Parse(
            """{"turns":[{"turn":2,"seq":5,"prompt":"kept","response":""}],"draft":""}""");

        var regressive = Unit.Apply(state, Events.TurnStartAt(9, 2));

        Assert.Same(state, regressive);
    }

    /// <summary>插件晚挂时把日志里已有的回合折出来（惰性建 cell）。</summary>
    [Fact]
    public async Task T3402FoldsTurnsAlreadyInTheLogWhenThePluginMountsLate()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: false);

        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = Events.AppendPrompt(rig.Session, "pre-mount prompt");
        await rig.Ctx.Plugin(TurnOutlinePlugin.Plugin).AwaitAsync();

        Assert.Equal(
            """[{"turn":1,"seq":0,"prompt":"pre-mount prompt","response":""}]""",
            Harness.OutlineText(rig));
    }

    /// <summary>没有插件就没有 <c>turnOutline</c> 键；卸载插件时键消失（HMR 安全）。</summary>
    [Fact]
    public async Task T3403HasNoTurnOutlineKeyWithoutThePluginAndDropsItWhenThePluginUnloads()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: false);

        Assert.False(rig.Projections.Snapshot(rig.Session).Values.ContainsKey("turnOutline"));

        var fiber = await rig.Ctx.Plugin(TurnOutlinePlugin.Plugin).AwaitAsync();
        _ = rig.Session.Append(new TurnStartEvent(1));
        Assert.True(rig.Projections.Snapshot(rig.Session).Values.ContainsKey("turnOutline"));

        await fiber.DisposeAsync();
        Assert.False(rig.Projections.Snapshot(rig.Session).Values.ContainsKey("turnOutline"));
    }

    /// <summary>检查点的回合号不严格递增时 <c>restore</c> 拒绝；严格递增时通过。</summary>
    [Fact]
    public async Task T3404RejectsAPersistedCheckpointWhoseTurnsAreNotStrictlyIncreasing()
    {
        var rig = await Harness.StartAsync(withOutlinePlugin: true);
        var checkpoint = rig.Projections.Checkpoint(rig.Session);
        Assert.NotNull(checkpoint.Row("turnOutline"));

        var invalid = new ProjectionCheckpoint(new Dictionary<string, ProjectionCheckpointRow>(
            checkpoint.Rows.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal))
        {
            ["turnOutline"] = new ProjectionCheckpointRow(
                2,
                -1,
                JsonNode.Parse(
                    """
                    {"turns":[{"turn":2,"seq":1,"prompt":"","response":""},{"turn":2,"seq":4,"prompt":"","response":""}],"draft":""}
                    """)),
        });
        var error = Assert.Throws<InvalidOperationException>(() => rig.Projections.Restore(
            invalid,
            [],
            new SessionLogOffset(0),
            rig.Session.Header,
            rig.Session.InheritedEventCount));
        Assert.Contains("strictly increasing", error.Message);

        var valid = new ProjectionCheckpoint(new Dictionary<string, ProjectionCheckpointRow>(
            checkpoint.Rows.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal))
        {
            ["turnOutline"] = new ProjectionCheckpointRow(
                2,
                -1,
                JsonNode.Parse(
                    """
                    {"turns":[{"turn":1,"seq":1,"prompt":"ok","response":"done"},{"turn":2,"seq":4,"prompt":"","response":""}],"draft":""}
                    """)),
        });
        var restored = rig.Projections.Restore(
            valid,
            [],
            new SessionLogOffset(0),
            rig.Session.Header,
            rig.Session.InheritedEventCount);
        Assert.Equal(
            """[{"turn":1,"seq":1,"prompt":"ok","response":"done"},{"turn":2,"seq":4,"prompt":"","response":""}]""",
            Harness.Text(restored.Snapshot.Values["turnOutline"]));
    }

    // ---- 声明面、schema 与纯规则 ---------------------------------------------

    /// <summary>键、版本、初始状态键序、视图只交出 <c>turns</c>，且只改草稿保持视图引用。</summary>
    [Fact]
    public void T3405DeclaresItsSharedKeyVersionInitShapeAndTurnsOnlyWireView()
    {
        Assert.Equal("turnOutline", Unit.Key);
        Assert.Equal(2, Unit.StateVersion);

        var init = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        Assert.Equal("""{"turns":[],"draft":""}""", Harness.Text(init));

        var wire = Assert.IsType<ProjectionWire>(Unit.Wire);
        Assert.IsType<TurnOutlineEntriesSchema>(wire.ViewSchema);
        Assert.Equal("[]", Harness.Text(wire.View(init)));

        // 草稿在宿主状态里，但视图仍只交出 turns；只改草稿时视图引用必须复用（通知因此静默）。
        var withDraft = Unit.Apply(init, Events.AssistantAt(5, new TextBlock("hello")));
        Assert.Equal("hello", withDraft!["draft"]!.GetValue<string>());
        Assert.Equal("[]", Harness.Text(wire.View(withDraft)));
        Assert.Same(wire.View(init), wire.View(withDraft));
    }

    /// <summary>状态 schema 接规范初始态与从文本解析来的状态，并归一化成同一棵树。</summary>
    [Fact]
    public void T3406StateSchemaAcceptsCanonicalAndParsedStates()
    {
        var schema = TurnOutlineStateSchema.Instance;

        var init = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        var canonical = schema.Validate(init);
        Assert.True(canonical.Issues is null || canonical.Issues.Count == 0);
        Assert.Equal("""{"turns":[],"draft":""}""", Harness.Text(canonical.Value as JsonNode));

        var parsed = JsonNode.Parse(
            """
            {"draft":"d","turns":[{"response":"r","prompt":"p","seq":2.0,"turn":1}]}
            """);
        var accepted = schema.Validate(parsed);
        Assert.True(accepted.Issues is null || accepted.Issues.Count == 0);
        Assert.Equal(
            """{"turns":[{"turn":1,"seq":2,"prompt":"p","response":"r"}],"draft":"d"}""",
            Harness.Text(accepted.Value as JsonNode));
    }

    /// <summary>状态 schema 拒缺键、多键、坏条目与超预算值。</summary>
    [Theory]
    [InlineData("""[]""")]
    [InlineData("""{"turns":[]}""")]
    [InlineData("""{"turns":[],"draft":"","extra":1}""")]
    [InlineData("""{"turns":{},"draft":""}""")]
    [InlineData("""{"turns":null,"draft":""}""")]
    [InlineData("""{"turns":[],"draft":1}""")]
    [InlineData("""{"turns":[],"draft":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"turns":[{"turn":1,"seq":0,"prompt":"","response":""}],"draft":"ok","x":0}""")]
    [InlineData("""{"turns":[{"turn":1,"seq":0,"prompt":""}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":1,"seq":0,"prompt":"","response":"","extra":1}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":-1,"seq":0,"prompt":"","response":""}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":1,"seq":1.5,"prompt":"","response":""}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":1,"seq":"0","prompt":"","response":""}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":1,"seq":0,"prompt":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","response":""}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":1,"seq":0,"prompt":"","response":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":2,"seq":0,"prompt":"","response":""},{"turn":2,"seq":1,"prompt":"","response":""}],"draft":""}""")]
    [InlineData("""{"turns":[{"turn":3,"seq":0,"prompt":"","response":""},{"turn":2,"seq":1,"prompt":"","response":""}],"draft":""}""")]
    public void T3407StateSchemaRejectsIncompleteExtraOrImpossibleRows(string text)
    {
        var schema = TurnOutlineStateSchema.Instance;
        var result = schema.Validate(JsonNode.Parse(text));
        Assert.NotEmpty(result.Issues ?? []);
    }

    /// <summary>视图 schema 拒非数组、坏条目、越界与不严格递增的回合号。</summary>
    [Theory]
    [InlineData("""{}""")]
    [InlineData("""[1]""")]
    [InlineData("""[{"turn":1,"seq":0,"prompt":"","response":""},{"turn":1,"seq":1,"prompt":"","response":""}]""")]
    [InlineData("""[{"turn":2,"seq":0,"prompt":"","response":""},{"turn":1,"seq":1,"prompt":"","response":""}]""")]
    [InlineData("""[{"turn":-1,"seq":0,"prompt":"","response":""}]""")]
    [InlineData("""[{"turn":1,"seq":-1,"prompt":"","response":""}]""")]
    [InlineData("""[{"turn":1.5,"seq":0,"prompt":"","response":""}]""")]
    [InlineData("""[{"turn":1,"seq":0,"prompt":"","response":""},{"turn":2,"seq":1,"prompt":"","response":"","extra":0}]""")]
    [InlineData("""[{"turn":1,"seq":0,"prompt":"","response":""},{"turn":2,"seq":1,"response":""}]""")]
    [InlineData("""[{"turn":1,"seq":0,"prompt":null,"response":""}]""")]
    [InlineData("""[{"turn":1,"seq":0,"prompt":"","response":null}]""")]
    public void T3408ViewSchemaRejectsMalformedOutOfBudgetOrUnsortedEntries(string text)
    {
        var schema = TurnOutlineEntriesSchema.Instance;
        var result = schema.Validate(JsonNode.Parse(text));
        Assert.NotEmpty(result.Issues ?? []);
        Assert.Null(result.Value);
    }

    /// <summary>视图 schema 把解析来的条目归一化成声明序与整数值。</summary>
    [Fact]
    public void T3409ViewSchemaAcceptsCanonicalAndParsedEntriesAndNormalizesThem()
    {
        var schema = TurnOutlineEntriesSchema.Instance;
        Assert.Equal("[]", Harness.Text(schema.Validate(JsonNode.Parse("[]")).Value as JsonNode));
        Assert.True(schema.Validate(null).Issues is { Count: > 0 });

        var parsed = JsonNode.Parse(
            """
            [{"response":"r","prompt":"p","seq":2.0,"turn":1},{"response":"","prompt":"q","seq":4,"turn":2}]
            """);
        var accepted = schema.Validate(parsed);
        Assert.True(accepted.Issues is null || accepted.Issues.Count == 0);
        Assert.Equal(
            """[{"turn":1,"seq":2,"prompt":"p","response":"r"},{"turn":2,"seq":4,"prompt":"q","response":""}]""",
            Harness.Text(accepted.Value as JsonNode));
    }

    /// <summary>预览跳过非文本块、以空格连接文本块，并按 JS 空白集合折叠与去首尾。</summary>
    [Fact]
    public void T3410PreviewJoinsTextBlocksSkipsNonTextAndCollapsesJsWhitespace()
    {
        var joined = TurnOutlinePreview.Preview(
            [new ReasoningBlock("hidden"), new TextBlock("first"), new TextBlock("second")],
            TurnOutlinePreview.PromptPreviewLimit);
        Assert.Equal("first second", joined);

        // U+00A0 与 U+FEFF 是 JS 空白，U+0085 不是（.NET char.IsWhiteSpace 在这三处方向相反）。
        var collapsed = TurnOutlinePreview.Preview(
            [new TextBlock(" \u00a0\ufeff hello\u0085world\t\n ")],
            TurnOutlinePreview.PromptPreviewLimit);
        Assert.Equal("hello\u0085world", collapsed);
    }

    /// <summary>预览在 <c>limit - 1</c> 处截断并去尾空白再加省略号；越界标记未读完。</summary>
    [Fact]
    public void T3411PreviewCapsAtItsBudgetSliceTrimEndAndMarksUnreadRemainder()
    {
        Assert.Equal("hello", TurnOutlinePreview.Preview(
            [new TextBlock("hello")],
            TurnOutlinePreview.PromptPreviewLimit));

        var fortyNine = new string('a', 49);
        Assert.Equal(fortyNine, TurnOutlinePreview.Preview(
            [new TextBlock(fortyNine)],
            TurnOutlinePreview.PromptPreviewLimit));

        var fifty = new string('a', 50);
        Assert.Equal(new string('a', 49) + "…", TurnOutlinePreview.Preview(
            [new TextBlock(fifty)],
            TurnOutlinePreview.PromptPreviewLimit));

        // 第 49 个码元是空白时先去尾再加省略号。
        var spaced = new string('a', 48) + " b";
        Assert.Equal(new string('a', 48) + "…", TurnOutlinePreview.Preview(
            [new TextBlock(spaced)],
            TurnOutlinePreview.PromptPreviewLimit));

        // 单块越过 2*limit 只读前缀并标记未读完。
        var giant = TurnOutlinePreview.Preview(
            [new TextBlock(new string('g', 300)), new TextBlock("never")],
            TurnOutlinePreview.PromptPreviewLimit);
        Assert.Equal(new string('g', 49) + "…", giant);

        // 原始文本越过 2*limit 而折叠后很短：仍然带省略号。
        var airy = new List<ContentBlock>();
        for (var index = 0; index < 6; index++)
        {
            airy.Add(new TextBlock(new string(' ', 20) + "z"));
        }

        Assert.Equal("z z z z z…", TurnOutlinePreview.Preview(airy, TurnOutlinePreview.PromptPreviewLimit));
    }

    /// <summary>新回合重置草稿；回合号相等或回退的边界都保持同一引用。</summary>
    [Fact]
    public void T3412StartsANewTurnResettingDraftAndRejectsNonAdvancingBoundaries()
    {
        var init = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        var orphan = Unit.Apply(init, Events.AssistantAt(1, new TextBlock("orphan")));
        Assert.Equal("orphan", orphan!["draft"]!.GetValue<string>());

        var started = Unit.Apply(orphan, Events.TurnStartAt(2, 1));
        Assert.Equal(
            """{"turns":[{"turn":1,"seq":2,"prompt":"","response":""}],"draft":""}""",
            Harness.Text(started));

        Assert.Same(started, Unit.Apply(started, Events.TurnStartAt(3, 1)));
        Assert.Same(started, Unit.Apply(started, Events.TurnStartAt(3, 0)));
    }

    /// <summary>非人类/空白/回合前/已标提示的提示不改变状态；空草稿回合结束同样保持引用。</summary>
    [Fact]
    public void T3413LeavesIgnoredPromptsAndDraftlessTurnEndsUntouched()
    {
        var init = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        Assert.Same(init, Unit.Apply(init, Events.PromptAt(1, "queued before any turn")));

        var emptyPrompt = JsonNode.Parse(
            """{"turns":[{"turn":1,"seq":0,"prompt":"","response":""}],"draft":""}""");
        Assert.Same(emptyPrompt, Unit.Apply(emptyPrompt, Events.PromptAt(1, "injected", new TestInjectorSource())));
        Assert.Same(emptyPrompt, Unit.Apply(emptyPrompt, Events.PromptAt(1, " \t  ")));

        var labelled = JsonNode.Parse(
            """{"turns":[{"turn":1,"seq":0,"prompt":"set","response":""}],"draft":""}""");
        Assert.Same(labelled, Unit.Apply(labelled, Events.PromptAt(1, "second prompt in the same turn")));
        Assert.Same(labelled, Unit.Apply(labelled, Events.TurnEndAt(2, 1)));
    }
}
