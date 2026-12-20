namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;

/// <summary>
/// 回合级路由覆盖（上游 <c>model-control.ts::pinTurn/releaseTurn</c> 与
/// <c>model-control.spec.ts</c> 第 2 条 `it` 的 turn 档；<c>Dsh.Acp</c> 第十格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §438 尾主推荐量 <c>pinTurn</c>／<c>releaseTurn</c>。
/// 扫全仓确认 <c>PinTurn</c>／<c>ReleaseTurn</c>／<c>TurnSelection</c> 零引用；
/// 上游 <c>spec</c> 对 <c>install()</c> **零判据**（5 条 `it` 一次都不调它），
/// 按 §198「判据零判据的薄包装落了也是孤岛」本片不落 <c>install()</c>。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游把
/// 「回合覆盖优先于 selected」写进 <c>selection.current</c> 的 getter；
/// 本仓 <c>Dsh.AgentLoop.ModelSelectionRef.Current</c> 是自动属性、无法注入
/// getter 逻辑 ⇒ <c>Selection</c> 收成委托视图 <c>AcpSelectionView</c>，
/// 由控制器闭包提供同一语义（临时 <c>_Probe439.cs</c> 实测：委托 getter
/// 看到最新字段状态、setter 写 selected、release 后回 selected）。
/// <c>Snapshot()</c>／<c>StateAsync()</c>／<c>set()</c> 都读**不含**回合覆盖的
/// <c>selected</c>（上游 <c>this.selected</c> 同款），只有
/// <c>Selection.Current</c> 这一个对外读点受覆盖影响。
/// <c>install()</c> 与上游可选 <c>signal</c> 仍留后、不提供方法。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 「不匹配的回合不释放」配
/// 「精确回合真释放」；「pin 不影响 snapshot/options」配「Current 真被覆盖」。
/// </para>
/// </remarks>
public sealed class AcpTurnOverrideTests
{
    private const string MockValue = "[\"mock\",\"mock\"]";

    private static ModelSelection Route(
        string provider = "mock",
        string model = "mock",
        string? effort = null) => new()
        {
            Provider = provider,
            Model = model,
            ReasoningEffort = effort is null ? null : new ReasoningEffortId(effort),
        };

    private sealed class Rig
    {
        public AcpModelCatalog Catalog => new(
            () => [new LlmProviderInfo("mock", "Mock")],
            _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
                new[]
                {
                    new LlmModelInfo
                    {
                        Provider = "mock",
                        Id = "mock",
                        Name = "Mock",
                    },
                }),
            (selection, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = selection.ReasoningEffort,
            }),
            (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(
                new LlmResolvedModelInfo
                {
                    Provider = provider,
                    Id = model,
                    Name = model,
                    Reasoning = null,
                }));

        public AcpModelControl Control(ModelSelection? initial) => new(Catalog, initial);
    }

    private static string CurrentValueOf(IReadOnlyList<AcpConfigOption> options) =>
        Assert.IsType<AcpModelConfigOption>(Assert.Single(options)).CurrentValue;

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:67-72</c>：pin 后 <c>selection.current</c>
    /// 被回合覆盖；不匹配的回合不释放；精确完成回合释放后回到 selected。
    /// </summary>
    [Fact]
    public void PinningATurnOverridesTheConsumedRouteUntilItsExactRelease()
    {
        var control = new Rig().Control(Route("private", "unlisted"));

        control.PinTurn(3, Route("turn", "pinned"));
        Assert.Equal(Route("turn", "pinned"), control.Selection.Current);

        // 正对照：不匹配的回合不释放，覆盖仍活着。
        control.ReleaseTurn(2);
        Assert.Equal(Route("turn", "pinned"), control.Selection.Current);

        control.ReleaseTurn(3);
        Assert.Equal(Route("private", "unlisted"), control.Selection.Current);

        // 释放不存在的回合是空操作（上游 if 短路同款）。
        control.ReleaseTurn(3);
        Assert.Equal(Route("private", "unlisted"), control.Selection.Current);
    }

    /// <summary>
    /// 上游 <c>snapshot()</c>／<c>state()</c> 读的是 <c>this.selected</c>：
    /// 回合覆盖只改变 <c>selection.current</c> 这个对外读点，
    /// 快照与选项投影都仍按 selected 路由。
    /// </summary>
    [Fact]
    public async Task SnapshotAndOptionsStayOnTheSelectedRouteWhileATurnIsPinned()
    {
        var control = new Rig().Control(Route());

        control.PinTurn(7, Route("turn", "pinned"));
        Assert.Equal(Route("turn", "pinned"), control.Selection.Current);

        Assert.Equal(Route(), control.Snapshot());
        Assert.Equal(MockValue, CurrentValueOf(await control.OptionsAsync().AsTask()));

        // 正对照：释放之后对外读点回到 selected，两条读点重新一致。
        control.ReleaseTurn(7);
        Assert.Equal(Route(), control.Selection.Current);
        Assert.Equal(Route(), control.Snapshot());
        Assert.Equal(MockValue, CurrentValueOf(await control.OptionsAsync().AsTask()));
    }

    /// <summary>
    /// 上游 <c>pinTurn</c> 存 <c>{ ...selection }</c> 副本：调用方随后改动
    /// 入参对象不会改写已钉住的回合路由。
    /// </summary>
    [Fact]
    public void ThePinnedRouteIsADetachedCopyOfTheInput()
    {
        var control = new Rig().Control(Route());
        var input = Route("turn", "pinned");

        control.PinTurn(3, input);
        Assert.Equal(Route("turn", "pinned"), control.Selection.Current);

        input = input with { Model = "mutated" };
        Assert.Equal(Route("turn", "pinned"), control.Selection.Current);

        // 正对照：释放后对外读点回到 selected，证明覆盖确实被清掉。
        control.ReleaseTurn(3);
        Assert.Equal(Route(), control.Selection.Current);
    }

    /// <summary>
    /// 重复 pin 会替换更早的回合覆盖（上游 <c>this.turnSelection = {...}</c>
    /// 直接赋值）；早回合的 release 因此不再匹配。
    /// </summary>
    [Fact]
    public void RepeatedPinsReplaceTheEarlierTurnOverride()
    {
        var control = new Rig().Control(Route());

        control.PinTurn(3, Route("turn", "one"));
        control.PinTurn(4, Route("turn", "two"));
        Assert.Equal(Route("turn", "two"), control.Selection.Current);

        // 早回合的释放不再匹配新覆盖。
        control.ReleaseTurn(3);
        Assert.Equal(Route("turn", "two"), control.Selection.Current);

        control.ReleaseTurn(4);
        Assert.Equal(Route(), control.Selection.Current);
    }

    /// <summary>
    /// 上游 <c>set current(value) { setCurrent(value) }</c> 把外部写落到
    /// <c>selected</c>：之后 snapshot／options／释放后的读点都反映新值。
    /// </summary>
    [Fact]
    public async Task WritingTheConsumedRouteUpdatesTheSelectedState()
    {
        var control = new Rig().Control(Route());

        control.Selection.Current = Route("other", "alt");
        Assert.Equal(Route("other", "alt"), control.Snapshot());
        Assert.Equal(
            "[\"other\",\"alt\"]",
            CurrentValueOf(await control.OptionsAsync().AsTask()));

        // 覆盖在钉住期间仍优先；释放后回到刚写进 selected 的路由。
        control.PinTurn(1, Route("turn", "pinned"));
        Assert.Equal(Route("turn", "pinned"), control.Selection.Current);
        control.ReleaseTurn(1);
        Assert.Equal(Route("other", "alt"), control.Selection.Current);
    }

    /// <summary>
    /// §1075：装进 agent 作用域的 <see cref="AcpModelControl.SelectionRef"/> 与
    /// <c>Selection</c> 是同一份生效值——pin 覆盖、覆盖期间写 selected、精确释放后
    /// 回到刚写的 selected，逐点都同步到 ref 的 <c>Current</c>。
    /// </summary>
    [Fact]
    public void InstalledSelectionRefTracksPinReleaseAndSelectedWrites()
    {
        var control = new Rig().Control(Route("private", "unlisted"));
        Assert.Equal(Route("private", "unlisted"), control.SelectionRef.Current);

        control.PinTurn(3, Route("turn", "pinned"));
        Assert.Equal(Route("turn", "pinned"), control.SelectionRef.Current);

        // 覆盖期间写 current 只改 selected：ref 仍读钉住的那条，释放后才回到新 selected。
        control.Selection.Current = Route("other", "alt");
        Assert.Equal(Route("turn", "pinned"), control.SelectionRef.Current);

        control.ReleaseTurn(3);
        Assert.Equal(Route("other", "alt"), control.SelectionRef.Current);
        Assert.Equal(Route("other", "alt"), control.Selection.Current);
    }
}
