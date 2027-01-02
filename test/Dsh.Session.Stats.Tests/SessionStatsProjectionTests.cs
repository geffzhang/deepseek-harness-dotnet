namespace Dsh.Session.Stats.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>sessionStats</c> 投影单元（上游 <c>packages/session/session-stats/tests/projection.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两组判据。</b> 第一组走真注册表与真会话（<c>harness</c>）：零值、回合/步计数、变更流
/// 带致因 seq、被拒回合不计、被取消步照计、max-tokens 空消息不多计、插件晚挂惰性折、
/// 无插件无键与卸载丢键（HMR 安全）。第二组直接折单元、事件时间受控：模型/首 token/解码墙钟、
/// 跨步内重试保留首 token 边界、空 delta／非 token chunk／步外 chunk 忽略、tool-call 名或参数算首
/// token、被取消步不计时、工具按 callId 配对与 turn/end 清理、原型名 callId、非法用量跳解码与
/// 重复消息同引用、无关事件同引用与负时钟偏移夹零。
/// </para>
/// <para>
/// <b>期望值全部硬编码，不引用生产常量。</b> 上游 <c>totals(overrides)</c> 的期望写成
/// 显式八格文本；视图字段声明序、初始状态键序与 <c>stateVersion</c> 逐字照抄上游。
/// </para>
/// </remarks>
public sealed class SessionStatsProjectionTests
{
    private static readonly SessionStatsProjectionUnit Unit = SessionStatsProjectionUnit.Instance;

    // ---- 注册表驱动（上游第一组 7 个 it） ------------------------------------

    /// <summary>空日志上的八格视图全是零。</summary>
    [Fact]
    public async Task T3371ServesZeroFiguresOnTheEmptyLog()
    {
        var rig = await Harness.StartAsync(withStatsPlugin: true);

        Assert.Equal(
            Events.Totals(),
            Harness.Text(rig.Projections.Snapshot(rig.Session).Values["sessionStats"]));
    }

    /// <summary>不同回合与已闭步分别计数，变更流带着致因 seq，一步闭两次通知且步结束值在后。</summary>
    [Fact]
    public async Task T3372CountsDistinctTurnsAndClosedStepsAndNotifiesTheChangeFeedWithTheCausingSeq()
    {
        var rig = await Harness.StartAsync(withStatsPlugin: true);
        var changes = new List<(string Key, JsonNode? Value, long Seq)>();
        _ = rig.Projections.OnChanged((_, key, value, seq) => changes.Add((key, value, seq.Value)));

        _ = rig.Session.Append(new TurnStartEvent(1));
        var firstSeq = CloseStep(rig.Session, 1, 1);
        var secondSeq = CloseStep(rig.Session, 1, 2);
        _ = rig.Session.Append(new TurnEndEvent(1, new CompletedTurnEnd()));
        _ = rig.Session.Append(new TurnStartEvent(2));
        var thirdSeq = CloseStep(rig.Session, 2, 1);
        _ = rig.Session.Append(new TurnEndEvent(2, new CompletedTurnEnd()));

        // 不带数值变化的边界事件（turn/start、空清理 turn/end、用户输入）折出同一引用、保持安静；
        // step/start 打开边界（内部状态）、step/end 提交计数，所以每个已闭步通知两次且步结束值在后。
        Assert.All(changes, change => Assert.Equal("sessionStats", change.Key));

        var counted = changes
            .Where(change => change.Seq == firstSeq || Number(change.Value, "steps") > 0)
            .ToList();
        Assert.Contains(
            counted,
            change => change.Seq == firstSeq && Harness.Text(change.Value) == Events.Totals(turns: 1, steps: 1));

        var last = changes[^1];
        Assert.Equal("sessionStats", last.Key);
        Assert.Equal(thirdSeq, last.Seq);
        Assert.Equal(Events.Totals(turns: 2, steps: 3), Harness.Text(last.Value));

        var snapshot = rig.Projections.Snapshot(rig.Session);
        Assert.Equal(Events.Totals(turns: 2, steps: 3), Harness.Text(snapshot.Values["sessionStats"]));
        Assert.Equal(rig.Session.Seq.Value - 1, snapshot.AsOfSeq);
        Assert.Contains(changes, change => change.Seq == secondSeq);
    }

    /// <summary>被拒或空输入、没闭过步就结束的回合不计。</summary>
    [Fact]
    public async Task T3373DoesNotCountARejectedOrEmptyTurnThatClosesWithNoStep()
    {
        var rig = await Harness.StartAsync(withStatsPlugin: true);

        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = rig.Session.Append(new TurnEndEvent(1, new BlockedTurnEnd()));

        Assert.Equal(
            Events.Totals(),
            Harness.Text(rig.Projections.Snapshot(rig.Session).Values["sessionStats"]));
    }

    /// <summary>被取消的步没有装配助手消息，循环的 finally 仍追加 step/end，所以它照常计数。</summary>
    [Fact]
    public async Task T3374CountsACancelledStepThatClosedWithoutAnAssistantMessage()
    {
        var rig = await Harness.StartAsync(withStatsPlugin: true);

        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = CloseStep(rig.Session, 1, 1);
        _ = rig.Session.Append(new TurnEndEvent(1, new AbortedTurnEnd(new LegacyAgentCancel())));

        AssertSubset(
            rig.Projections.Snapshot(rig.Session).Values["sessionStats"],
            ("turns", 1),
            ("steps", 1));
    }

    /// <summary>max-tokens 的空内容助手消息只为承载用量存在，不额外计步。</summary>
    [Fact]
    public async Task T3375AddsNoExtraStepForAMaxTokensUsageHostAssistantMessage()
    {
        var rig = await Harness.StartAsync(withStatsPlugin: true);

        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = rig.Session.Append(new StepStartEvent(1, 1));
        _ = rig.Session.Append(new AssistantMessageEvent(
            1,
            1,
            Events.EmptyMessage,
            Array.Empty<AssistantStreamRecord>())
        {
            SurfaceOp = SurfaceOp.Append,
        });
        _ = rig.Session.Append(new StepEndEvent(1, 1));
        _ = rig.Session.Append(new TurnEndEvent(1, new MaxTokensTurnEnd()));

        AssertSubset(
            rig.Projections.Snapshot(rig.Session).Values["sessionStats"],
            ("turns", 1),
            ("steps", 1),
            ("ttftSteps", 0),
            ("decodeTokens", 0));
    }

    /// <summary>插件晚挂时惰性折日志里已有的步。</summary>
    [Fact]
    public async Task T3376FoldsStepsAlreadyInTheLogWhenThePluginMountsLate()
    {
        var rig = await Harness.StartAsync(withStatsPlugin: false);

        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = CloseStep(rig.Session, 1, 1);
        _ = CloseStep(rig.Session, 1, 2);
        _ = rig.Session.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        await rig.Ctx.Plugin(SessionStatsPlugin.Plugin).AwaitAsync();

        AssertSubset(
            rig.Projections.Snapshot(rig.Session).Values["sessionStats"],
            ("turns", 1),
            ("steps", 2));
    }

    /// <summary>没有插件就没有 <c>sessionStats</c> 键；卸载插件时键消失（HMR 安全）。</summary>
    [Fact]
    public async Task T3377HasNoSessionStatsKeyWithoutThePluginAndDropsItWhenThePluginUnloads()
    {
        var rig = await Harness.StartAsync(withStatsPlugin: false);

        Assert.False(rig.Projections.Snapshot(rig.Session).Values.ContainsKey("sessionStats"));

        var fiber = await rig.Ctx.Plugin(SessionStatsPlugin.Plugin).AwaitAsync();
        _ = rig.Session.Append(new TurnStartEvent(1));
        _ = CloseStep(rig.Session, 1, 1);
        AssertSubset(
            rig.Projections.Snapshot(rig.Session).Values["sessionStats"],
            ("turns", 1),
            ("steps", 1));

        await fiber.DisposeAsync();
        Assert.False(rig.Projections.Snapshot(rig.Session).Values.ContainsKey("sessionStats"));
    }

    // ---- 受控时间戳的墙钟折叠（上游第二组 9 个 it） --------------------------

    /// <summary>一个完整记录的步折出模型、首 token 与解码时间。</summary>
    [Fact]
    public void T3378AccruesModelFirstTokenAndDecodeTimeFromOneFullyRecordedStep()
    {
        var state = Fold(
            Events.StepStart(1_000),
            Events.MessageAt(4_800, new TokenUsage(10, 60), (1_800, new TextDeltaChunk(0, "a"))),
            Events.StepEnd(4_900));

        Assert.Equal(
            Events.Totals(
                turns: 1,
                steps: 1,
                llmMs: 3_800,
                ttftMs: 800,
                ttftSteps: 1,
                decodeMs: 3_000,
                decodeTokens: 60),
            ViewText(state));
    }

    /// <summary>跨步内重试保留首次 token 边界（窗口折叠 <c>resetForRetry</c> 的同款）。</summary>
    [Fact]
    public void T3379KeepsTheFirstAttemptTokenBoundaryAcrossAnInStepRetry()
    {
        var state = Fold(
            Events.StepStart(1_000),
            Events.AttemptAt(1_100, 1, 1, (1_100, new TextDeltaChunk(0, ""))),
            Events.AttemptAt(2_000, 1, 1, (1_200, new ReasoningDeltaChunk(0, "x"))),
            Events.AttemptAt(2_500, 1, 1, (1_500, new TextDeltaChunk(0, "later"))),
            // 上游是 `llm/retry` 事件；本仓折叠只认类型，它落在 default 分支（同引用）。
            new TurnStartEvent(1) { Seq = new SessionSeq(2_000), Time = 2_000 },
            Events.MessageAt(5_000, (3_000, new TextDeltaChunk(0, "y"))),
            Events.StepEnd(5_100));

        Assert.Equal(
            Events.Totals(turns: 1, steps: 1, llmMs: 4_000, ttftMs: 200, ttftSteps: 1),
            ViewText(state));
    }

    /// <summary>忽略空 delta、非 token chunk 与不在开着那一步里的 chunk。</summary>
    [Fact]
    public void T3380IgnoresEmptyDeltasNonTokenChunksAndChunksOutsideTheOpenStep()
    {
        var state = Fold(
            // 任何 step/start 之前的尝试：没有开着的边界。
            Events.AttemptAt(500, 1, 1, (500, new TextDeltaChunk(0, "stray"))),
            Events.StepStart(1_000),
            Events.AttemptAt(1_300, 2, 9, (1_300, new TextDeltaChunk(0, "other"))),
            Events.MessageAt(
                2_000,
                (1_100, new BlockStartChunk(0, "text")),
                (1_200, new TextDeltaChunk(0, "")),
                (1_400, new TextDeltaChunk(0, "first"))),
            Events.StepEnd(2_100));

        Assert.Equal(
            Events.Totals(turns: 1, steps: 1, llmMs: 1_000, ttftMs: 400, ttftSteps: 1),
            ViewText(state));
    }

    /// <summary>非空的 tool-call 名字或参数增量算首个 token。</summary>
    [Fact]
    public void T3381UsesNonEmptyToolCallNamesOrArgumentsAsTheFirstToken()
    {
        var withName = Fold(
            Events.StepStart(1_000),
            Events.MessageAt(
                2_000,
                (1_100, new ToolCallDeltaChunk(0, new ToolCallId("call-1"), null, "")),
                (1_200, new ToolCallDeltaChunk(0, new ToolCallId("call-1"), "read", ""))),
            Events.StepEnd(2_100));
        Assert.Equal(
            Events.Totals(turns: 1, steps: 1, llmMs: 1_000, ttftMs: 200, ttftSteps: 1),
            ViewText(withName));

        var withArguments = Fold(
            Events.StepStart(1_000),
            Events.MessageAt(
                2_000,
                (1_300, new ToolCallDeltaChunk(0, new ToolCallId("call-1"), null, "{"))),
            Events.StepEnd(2_100));
        Assert.Equal(
            Events.Totals(turns: 1, steps: 1, llmMs: 1_000, ttftMs: 300, ttftSteps: 1),
            ViewText(withArguments));
    }

    /// <summary>被取消的步不计时：由 step/end 计数，没有装配消息可累计。</summary>
    [Fact]
    public void T3382LeavesACancelledStepUntimedCountedByStepEndWithNoAssembledMessage()
    {
        var state = Fold(
            Events.StepStart(1_000),
            Events.AttemptAt(1_500, 1, 1, (1_500, new TextDeltaChunk(0, "partial"))),
            Events.StepEnd(2_000));

        Assert.Equal(Events.Totals(turns: 1, steps: 1), ViewText(state));
    }

    /// <summary>工具墙钟按 callId 配对、孤儿结果忽略、turn/end 清掉遗留调用。</summary>
    [Fact]
    public void T3383PairsToolWallTimeByCallIdIgnoresOrphanResultsAndPrunesLeftoversAtTurnEnd()
    {
        var paired = Fold(
            Events.StepStart(1_000),
            Events.ToolCall(1_100, "a"),
            Events.ToolCall(1_200, "b"),
            // 乱序结算按 id 配对，不是按相邻。
            Events.ToolResultAt(4_200, "b"),
            Events.ToolResultAt(1_600, "a"),
            Events.ToolResultAt(5_000, "ghost"),
            Events.StepEnd(5_100));
        Assert.Equal(Events.Totals(turns: 1, steps: 1, toolMs: 3_500), ViewText(paired));

        // 没落结果的调用在 turn/end 被丢掉；之后来的结果再也配不上。
        var pruned = Fold(
            Events.StepStart(1_000),
            Events.ToolCall(1_100, "orphan"),
            Events.StepEnd(2_000),
            Events.TurnEnd(2_100, 1, new AbortedTurnEnd(new LegacyAgentCancel())),
            Events.ToolResultAt(9_000, "orphan"));
        Assert.Equal(Events.Totals(turns: 1, steps: 1), ViewText(pruned));
    }

    /// <summary>只配对自己的 pendingCalls 键：原型名 callId 在没有先导调用时保持未配对。</summary>
    [Fact]
    public void T3384PairsOnlyOwnPendingCallsKeysSoPrototypeNameCallIdsStayUnmatched()
    {
        // 崩溃恢复（TOOL_NOT_STARTED）会发出没有先导 tool/call 的结果；与 Object 原型属性
        // 撞名的提供方 callId 必须读作缺席，而不是读成一个继承函数把 toolMs 折成 NaN。
        var unmatched = Fold(
            Events.StepStart(1_000),
            Events.ToolResultAt(1_500, "toString"),
            Events.StepEnd(2_000));
        Assert.Equal(Events.Totals(turns: 1, steps: 1), ViewText(unmatched));

        // 同一个名字在记下调用之后照常配对。
        var matched = Fold(
            Events.StepStart(1_000),
            Events.ToolCall(1_100, "constructor"),
            Events.ToolResultAt(1_600, "constructor"),
            Events.StepEnd(2_000));
        Assert.Equal(Events.Totals(turns: 1, steps: 1, toolMs: 500), ViewText(matched));
    }

    /// <summary>非法用量报告跳解码；重复的装配消息落回同一状态引用。</summary>
    [Fact]
    public void T3385SkipsDecodeForAnInvalidUsageReportAndIgnoresADuplicateAssembledMessage()
    {
        var events = new SessionEvent[]
        {
            Events.StepStart(1_000),
            Events.MessageAt(2_000, new TokenUsage(1, -5), (1_400, new TextDeltaChunk(0, "a"))),
        };
        Assert.Equal(
            Events.Totals(turns: 1, steps: 1, llmMs: 1_000, ttftMs: 400, ttftSteps: 1),
            ViewText(Fold(events.Append(Events.StepEnd(2_100)).ToArray())));

        // 第一条消息关掉了步边界；防御性的重复消息找不到开着的步，折回同一引用。
        var state = FoldState(events);
        Assert.Same(state, Unit.Apply(state, Events.MessageAt(2_050)));
    }

    /// <summary>无关事件不累计任何东西，负时钟偏移夹零。</summary>
    [Fact]
    public void T3386AccruesNothingForUnrelatedEventsAndClampsNegativeClockSkewToZero()
    {
        JsonNode? state = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        var untouched = Unit.Apply(state, new TurnStartEvent(1) { Seq = new SessionSeq(1), Time = 1 });
        Assert.Same(state, untouched);

        var skew = Fold(
            Events.StepStart(2_000),
            Events.MessageAt(1_000),
            Events.StepEnd(2_100));
        Assert.Equal(Events.Totals(turns: 1, steps: 1), ViewText(skew));
    }

    // ---- 声明面与 schema -----------------------------------------------------

    /// <summary>键、版本、初始状态键序，以及视图只含八格合计（内部字段不外发）。</summary>
    [Fact]
    public void T3387DeclaresItsSharedKeyVersionInitShapeAndEightFieldWireView()
    {
        Assert.Equal("sessionStats", Unit.Key);
        Assert.Equal(1, Unit.StateVersion);

        JsonNode? init = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        Assert.Equal(Events.InitStateText, Harness.Text(init));

        var wire = Assert.IsType<ProjectionWire>(Unit.Wire);
        Assert.IsType<SessionStatsViewSchema>(wire.ViewSchema);
        Assert.Equal(Events.Totals(), Harness.Text(wire.View(init)));

        // 内部边界字段不进视图：step/start 开着一步时视图仍是八格全零。
        var open = Unit.Apply(init, Events.StepStart(1_000));
        Assert.Equal(Events.Totals(), Harness.Text(wire.View(open)));
    }

    /// <summary>状态 schema 接规范初始态与从文本解析来的数字，并归一化成同一棵树。</summary>
    [Fact]
    public void T3388StateSchemaAcceptsCanonicalAndParsedStates()
    {
        var schema = SessionStatsStateSchema.Instance;

        JsonNode? init = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        var canonical = schema.Validate(init);
        Assert.True(canonical.Issues is null || canonical.Issues.Count == 0);
        Assert.Equal(Events.InitStateText, Harness.Text(canonical.Value as JsonNode));

        var parsed = JsonNode.Parse(
            """
            {"turns":1,"steps":2,"llmMs":3800,"toolMs":0,"ttftMs":800,"ttftSteps":1,"decodeMs":3000,"decodeTokens":60,
             "lastTurn":1,"openStep":{"turn":1,"step":2,"startTime":4500,"firstTokenTime":5300},"pendingCalls":{"call-1":1100}}
            """);
        var accepted = schema.Validate(parsed);
        Assert.True(accepted.Issues is null || accepted.Issues.Count == 0);
        Assert.Equal(
            "{\"turns\":1,\"steps\":2,\"llmMs\":3800,\"toolMs\":0,\"ttftMs\":800,\"ttftSteps\":1," +
            "\"decodeMs\":3000,\"decodeTokens\":60,\"lastTurn\":1," +
            "\"openStep\":{\"turn\":1,\"step\":2,\"startTime\":4500,\"firstTokenTime\":5300}," +
            "\"pendingCalls\":{\"call-1\":1100}}",
            Harness.Text(accepted.Value as JsonNode));

        // 整数值写成小数（JS 里只有一个 number）照收。
        var integralFraction = JsonNode.Parse(Events.InitStateText.Replace("\"turns\":0", "\"turns\":1.0"));
        var integral = schema.Validate(integralFraction);
        Assert.True(integral.Issues is null || integral.Issues.Count == 0);
        Assert.Equal(
            Events.InitStateText.Replace("\"turns\":0", "\"turns\":1"),
            Harness.Text(integral.Value as JsonNode));
    }

    /// <summary>状态 schema 拒缺键、多键、负值、小数、坏 openStep 与坏 pendingCalls。</summary>
    [Theory]
    [InlineData("""[]""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null,"pendingCalls":{},"extra":1}""")]
    [InlineData("""{"turns":-1,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null,"pendingCalls":{}}""")]
    [InlineData("""{"turns":1.5,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null,"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":1.5,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null,"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":-1,"openStep":null,"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":"1","openStep":null,"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":{},"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":{"turn":1,"step":1,"startTime":1000},"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":{"turn":1,"step":1,"startTime":1000,"firstTokenTime":null,"extra":0},"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":{"turn":1,"step":1,"startTime":1000,"firstTokenTime":-1},"pendingCalls":{}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null,"pendingCalls":[]}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null,"pendingCalls":{"call-1":-1}}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"lastTurn":null,"openStep":null,"pendingCalls":{"call-1":"x"}}""")]
    public void T3389StateSchemaRejectsIncompleteExtraOrImpossibleRows(string text)
    {
        var schema = SessionStatsStateSchema.Instance;
        var result = schema.Validate(JsonNode.Parse(text));
        Assert.NotEmpty(result.Issues ?? []);
    }

    /// <summary>视图 schema 接规范八格，拒缺格、多格、负值、小数与非数字。</summary>
    [Theory]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0,"extra":0}""")]
    [InlineData("""{"turns":-1,"steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0}""")]
    [InlineData("""{"turns":0,"steps":0,"llmMs":1.5,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0}""")]
    [InlineData("""{"turns":"0","steps":0,"llmMs":0,"toolMs":0,"ttftMs":0,"ttftSteps":0,"decodeMs":0,"decodeTokens":0}""")]
    [InlineData("""[]""")]
    public void T3390ViewSchemaRejectsMissingExtraOrImpossibleFields(string text)
    {
        var schema = SessionStatsViewSchema.Instance;
        var result = schema.Validate(JsonNode.Parse(text));
        Assert.NotEmpty(result.Issues ?? []);
    }

    // ---- 辅助 ----------------------------------------------------------------

    private static long CloseStep(Session session, long turn, long step)
    {
        _ = session.Append(new StepStartEvent(turn, step));
        return session.Append(new StepEndEvent(turn, step)).Seq.Value;
    }

    private static JsonNode? FoldState(params SessionEvent[] events)
    {
        JsonNode? state = Unit.Init(Events.TestHeader(), new SessionLogOffset(0));
        foreach (var sessionEvent in events)
        {
            state = Unit.Apply(state, sessionEvent);
        }

        return state;
    }

    private static JsonNode? Fold(params SessionEvent[] events)
    {
        var state = FoldState(events);
        return Assert.IsType<ProjectionWire>(Unit.Wire).View(state);
    }

    private static string? ViewText(JsonNode? state) =>
        Harness.Text(Assert.IsType<ProjectionWire>(Unit.Wire).View(state));

    private static long Number(JsonNode? view, string key) =>
        view!.AsObject()[key]!.GetValue<long>();

    private static void AssertSubset(JsonNode? view, params (string Key, long Expected)[] entries)
    {
        var record = Assert.IsType<JsonObject>(view);
        foreach (var (key, expected) in entries)
        {
            Assert.True(record.TryGetPropertyValue(key, out var node), $"view lacks {key}");
            Assert.Equal(expected, node!.GetValue<long>());
        }
    }
}
