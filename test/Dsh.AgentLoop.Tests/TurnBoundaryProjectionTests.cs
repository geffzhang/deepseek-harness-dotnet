namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Session;

/// <summary>
/// <c>turnBoundary</c> 投影单元（上游 <c>agent-loop/index.ts</c> 的
/// <c>turnBoundaryProjectionDefinition</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有一条判据只判这个单元。</b> 它出现在 <c>resource-lifecycle.spec.ts</c> 里，
/// 那一条要一个能造的代理、要看的是"作用域拆掉之后投影还在不在"。真正的折叠语义
/// （哪四类事件改它、改哪几格）**从没被断言过**——所以这里按 §179 M1 的同一条理由自己立。
/// </para>
/// <para>
/// <b>判据落在两件事上：折叠后的整棵 JSON 树的落盘文本，与"状态对象是否换了引用"。</b>
/// 前者钉住四格的值与键序（检查点是跨实现共享的，键序换了就是另一份 JSON）；
/// 后者钉住"无关事件零下游工作"这条上游写在注释里的契约。
/// </para>
/// <para>
/// <b>这个单元没有 <c>wire</c>。</b> 它是纯宿主单元：客户端不看它，所以<b>没有第二处消费者
/// 能替你发现它折错了</b>——这也是判据必须写全四个字段的理由。
/// </para>
/// </remarks>
public sealed class TurnBoundaryProjectionTests
{
    private static readonly TurnBoundaryProjectionUnit Unit = TurnBoundaryProjectionUnit.Instance;

    [Fact]
    public void TheInitialStateCarriesTheFourDeclaredDefaults()
    {
        var state = Unit.Init(TestHeader(), new SessionLogOffset(0));

        Assert.Equal(
            "{\"openTurnStartSeq\":null,\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":0}",
            state!.ToJsonString());
    }

    [Fact]
    public void TheUnitDeclaresItsSharedKeyVersionAndNoClientView()
    {
        Assert.Equal("turnBoundary", Unit.Key);

        // 2 **不是**"第二个版本"，是一个已经发出去的号：上游写下的 ver=2 行
        // 与本仓写下的必须互相认得。
        Assert.Equal(2, Unit.StateVersion);

        // 纯宿主单元：没有视图可发。
        Assert.Null(Unit.Wire);
    }

    [Fact]
    public void TurnStartOpensTheTurnAndRecordsItsNumber()
    {
        var state = Fold(
            new TurnStartEvent(4) { Seq = new SessionSeq(3) });

        Assert.Equal(
            "{\"openTurnStartSeq\":3,\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":4}",
            state.ToJsonString());
    }

    [Fact]
    public void TurnEndOnlyClosesTheOpenTurn()
    {
        var state = Fold(
            new TurnStartEvent(2) { Seq = new SessionSeq(1) },
            new StepStartEvent(2, 1) { Seq = new SessionSeq(4) },
            new TurnEndEvent(2, new CompletedTurnEnd()) { Seq = new SessionSeq(9) });

        // 步的事实是"跨回合"的：`lastStepStartSeq` 与 `lastTurn` 都不该被 `turn/end` 动。
        Assert.Equal(
            "{\"openTurnStartSeq\":null,\"lastStepStartSeq\":4,\"lastStepBoundary\":{\"kind\":\"start\",\"seq\":4},\"lastTurn\":2}",
            state.ToJsonString());
    }

    [Fact]
    public void StepStartRecordsBothTheStepSeqAndAStartBoundary()
    {
        var state = Fold(new StepStartEvent(1, 1) { Seq = new SessionSeq(5) });

        Assert.Equal(
            "{\"openTurnStartSeq\":null,\"lastStepStartSeq\":5,\"lastStepBoundary\":{\"kind\":\"start\",\"seq\":5},\"lastTurn\":0}",
            state.ToJsonString());
    }

    [Fact]
    public void StepEndReplacesTheBoundaryAndKeepsTheStepSeq()
    {
        var state = Fold(
            new StepStartEvent(1, 1) { Seq = new SessionSeq(5) },
            new StepEndEvent(1, 1) { Seq = new SessionSeq(6) });

        // 两格分开的理由：合成一格会让"最后一步还在跑"与"最后一步已经结束"不可区分，
        // 而"这一步要不要等工具"读的正是这个区别。
        Assert.Equal(
            "{\"openTurnStartSeq\":null,\"lastStepStartSeq\":5,\"lastStepBoundary\":{\"kind\":\"end\",\"seq\":6},\"lastTurn\":0}",
            state.ToJsonString());
    }

    [Fact]
    public void UnrelatedEventsKeepTheSameStateInstance()
    {
        var state = Fold(new TurnStartEvent(1) { Seq = new SessionSeq(0) });

        // 上游："an unchanged reference produces zero downstream work"——
        // 视图计算、通知、检查点脏标记全挂在引用相等上。
        Assert.Same(state, Unit.Apply(state, new UnrelatedEvent()));
    }

    [Fact]
    public void FoldingNeverMutatesTheStateItWasGiven()
    {
        var before = Fold(new TurnStartEvent(1) { Seq = new SessionSeq(0) });
        var text = before.ToJsonString();

        var after = Unit.Apply(before, new StepStartEvent(1, 1) { Seq = new SessionSeq(7) });

        Assert.NotSame(before, after);
        // 旧状态一格都不许变：检查点与"上一帧"都还指着它。
        Assert.Equal(text, before.ToJsonString());
    }

    [Fact]
    public void FoldingOntoAnEmptyStateWritesOnlyTheNamedKeys()
    {
        // 上游是 `{...state, openTurnStartSeq: null}`，而 `{...undefined}` 是 `{}`——
        // 于是落到空状态上只留下一个键。这是一棵不完整的树，**schema 会在下一道关口拒它**，
        // 而"折叠本身不补全"这件事是刻意的：补机会把"状态从哪儿来"这件事藏起来。
        var state = Unit.Apply(null, new TurnEndEvent(1, new CompletedTurnEnd()));

        Assert.Equal("{\"openTurnStartSeq\":null}", state!.ToJsonString());
    }

    [Fact]
    public void TheStateSchemaNormalizesAndStripsUndeclaredKeys()
    {
        var raw = (JsonObject)JsonNode.Parse(
            """
            {"openTurnStartSeq":3,"lastStepStartSeq":null,
             "lastStepBoundary":{"kind":"end","seq":6,"extra":true},
             "lastTurn":2,"surprise":"dropped"}
            """)!;

        var result = Unit.StateSchema.Validate(raw);

        Assert.Empty(result.Issues ?? []);
        Assert.Equal(
            "{\"openTurnStartSeq\":3,\"lastStepStartSeq\":null,\"lastStepBoundary\":{\"kind\":\"end\",\"seq\":6},\"lastTurn\":2}",
            ((JsonNode)result.Value!).ToJsonString());
    }

    [Fact]
    public void TheStateSchemaAcceptsNumbersParsedFromText()
    {
        // 检查点是"写出去再读回来"的东西：读回来时数字背后是 `JsonElement`，
        // 而写出去时是 `long`。只认其中一种的症状是"同一份状态，重启前后读出两个结果"。
        var parsed = JsonNode.Parse(
            "{\"openTurnStartSeq\":0,\"lastStepStartSeq\":1,\"lastStepBoundary\":{\"kind\":\"start\",\"seq\":1},\"lastTurn\":9}")!;

        var result = Unit.StateSchema.Validate(parsed);

        Assert.Empty(result.Issues ?? []);
        Assert.Equal(parsed.ToJsonString(), ((JsonNode)result.Value!).ToJsonString());
    }

    [Fact]
    public void TheStateSchemaAcceptsAnIntegralNumberWrittenWithAFraction()
    {
        // JSON 的 `2.0` 在 JS 里就是 `2`，zod 的 `.int()` 通过它。C# 的 `TryGetValue<long>`
        // 对 `2.0` **不成立**（`JsonElement.TryGetInt64` 要求整数字面量），所以这一格必须走
        // double 那一支——没有它，本仓会拒掉上游读得下去的检查点，而症状是"重启后这个会话
        // 的回合号从 0 重新开始"。
        var parsed = JsonNode.Parse(
            "{\"openTurnStartSeq\":null,\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":2.0}")!;

        var result = Unit.StateSchema.Validate(parsed);

        Assert.Empty(result.Issues ?? []);
        // 规范化之后写成整数：本仓的状态是 `long`，检查点里不该留下一个 `.0`。
        Assert.Equal(
            "{\"openTurnStartSeq\":null,\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":2}",
            ((JsonNode)result.Value!).ToJsonString());
    }

    [Theory]
    [InlineData("{\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":0}")]
    [InlineData("{\"openTurnStartSeq\":null,\"lastStepStartSeq\":null,\"lastStepBoundary\":null}")]
    [InlineData("{\"openTurnStartSeq\":-1,\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":0}")]
    [InlineData("{\"openTurnStartSeq\":1.5,\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":0}")]
    [InlineData("{\"openTurnStartSeq\":null,\"lastStepStartSeq\":null,\"lastStepBoundary\":{\"kind\":\"middle\",\"seq\":2},\"lastTurn\":0}")]
    [InlineData("{\"openTurnStartSeq\":null,\"lastStepStartSeq\":null,\"lastStepBoundary\":{\"kind\":\"start\"},\"lastTurn\":0}")]
    [InlineData("{\"openTurnStartSeq\":null,\"lastStepStartSeq\":null,\"lastStepBoundary\":null,\"lastTurn\":-2}")]
    public void TheStateSchemaRejectsAnIncompleteOrImpossibleState(string text)
    {
        var result = Unit.StateSchema.Validate(JsonNode.Parse(text)!);

        Assert.NotEmpty(result.Issues ?? []);
    }

    [Fact]
    public void TheStateSchemaRejectsNonObjects()
    {
        Assert.NotEmpty(Unit.StateSchema.Validate(null).Issues ?? []);
        Assert.NotEmpty(Unit.StateSchema.Validate(JsonValue.Create(1)).Issues ?? []);
    }

    private static JsonNode Fold(params SessionEvent[] events)
    {
        JsonNode? state = Unit.Init(TestHeader(), new SessionLogOffset(0));
        foreach (var sessionEvent in events)
        {
            state = Unit.Apply(state, sessionEvent);
        }

        return state!;
    }

    private static SessionHeader TestHeader() => new()
    {
        Id = new SessionId("turn-boundary"),
        CreatedAt = 0,
        IsSeeded = false,
    };

    /// <summary>一条与回合边界无关的已提交事件。</summary>
    private sealed record UnrelatedEvent : SessionEvent
    {
        /// <inheritdoc />
        public override string Type => "test/unrelated";
    }
}
