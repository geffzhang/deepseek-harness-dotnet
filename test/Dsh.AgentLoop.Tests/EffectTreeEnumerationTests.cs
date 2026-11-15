namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 效果树枚举（上游 <c>config-session-id.spec.ts:381</c>、
/// <c>resume.spec.ts:705</c>、<c>vendor/cordis/src/fiber.ts</c> 的
/// <c>EffectMeta</c>／<c>collect</c>／<c>getEffects()</c>；差异账 <c>C363</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>用户明确授权四项架构片，本片收 <c>C363</c>。</b> 上游的
/// <c>getEffects()</c> 返回 <c>[...this._disposables].map(d =&gt; d[symbols.effect])</c>：
/// 顶层数组是快照，每个 <c>meta</c> 是活节点；<c>runner.collect</c> 在收下另一个
/// effect 的 wrapper 时把它从 <c>_disposables</c> 摘掉、推进 <c>meta.children</c>；
/// <c>finalizeDisposal</c> 的 <c>removeWrapper()</c> 让销毁后的 effect 不再被枚举到。
/// 本仓此前只有 <c>IEffectHandle.Label</c>，
/// <c>DeferredResumeFiberOwnershipTests</c> 头注自陈「剩下的只有 children 树这一层形状差」，
/// 于是改钉 <c>Registry.Values()</c> 的等价后果。本片把那层树补齐，一比一收口。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>DeferredResumeFiberOwnershipTests</c> 三条判的是
/// 「具名 runtime 的登记／拆解 ＋ 后端晚到双向报告」，用反射读
/// <c>Fiber._disposables</c> 的标签与 <c>_disposing</c>，从不读 <c>children</c>；
/// ② <c>ResumeLifecycleEffectRetirementTests</c> 三条判「同一会话能否再 resume」与
/// 生命周期所有权，不读效果树；
/// ③ <c>FiberEffectTests</c>／<c>FiberDisposalTests</c> 判清理顺序与状态机，
/// 不判诊断元数据。
/// ⇒ <b>「标签存在判过 ≠ 效果树可枚举判过」</b>、
/// <b>「清理正确判过 ≠ 树形状一比一判过」</b>。
/// </para>
/// <para>
/// <b>⚠️ 造情形手段本身要被断言（§305／§427 沉淀③）：</b>
/// 每条都先证明顶层真的有东西（<c>Assert.NotEmpty</c>）或先读一次基线，
/// 否则「整棵效果树是空的」能让所有否定断言绿得有理。
/// 顶层标签序列不抄本仓探针读数当 oracle —— 上游只判
/// <c>resumeEffect.children</c> 与「顶层零 <c>ctx.plugin()</c>」这两格。
/// </para>
/// <para>
/// <b>⚠️ 真入口（§198「单元判据 ≠ 入口判据」）：</b>
/// T1 必须走 <c>ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync()</c> 拿
/// <b>插件自己的 fiber</b>。<c>new AgentLoop(ctx, …)</c> 会把 effects 挂在根 fiber 上，
/// 那里还混着 <c>SessionStore</c> 等插件的 <c>ctx.plugin()</c>，
/// 「顶层零 <c>ctx.plugin()</c>」会被这三条无关句柄打红 —— §429 探针实测过这个坑。
/// </para>
/// </remarks>
public sealed class EffectTreeEnumerationTests
{
    private const string ResumeOwner = "agentLoop.resume(main)";
    private const string PluginEffect = "ctx.plugin()";

    private static Effect None() => Effect.None.Instance;

    /// <summary>
    /// 上游 <c>config-session-id.spec.ts:381-383</c> 一比一：
    /// 延后恢复的 <c>ctx.plugin()</c> 挂在具名 owner effect 的 children 下，
    /// 顶层再没有别的 <c>ctx.plugin()</c>。
    /// </summary>
    [Fact]
    public async Task ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new QuietAdapter());
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();

        var loopFiber = await ctx.Plugin(AgentLoop.Plugin, ResumeConfig()).AwaitAsync();
        var effects = loopFiber.GetEffects();

        // 正对照：世界不是空的，否则下面两个否定断言全是死断言。
        Assert.NotEmpty(effects);
        Assert.Contains(effects, effect => effect.Label.StartsWith("ctx.provide(", StringComparison.Ordinal));

        var owner = Assert.Single(effects, effect => effect.Label == ResumeOwner);
        Assert.Equal([PluginEffect], owner.Children.Select(child => child.Label));
        Assert.DoesNotContain(effects, effect => effect.Label == PluginEffect);

        // 独立后果：拆掉插件之后整棵效果树都不再活着（上游 :385 `await loopFiber.dispose()`）。
        Assert.Single(owner.Children);
        await loopFiber.DisposeAsync();
        Assert.Empty(loopFiber.GetEffects());
    }

    /// <summary>
    /// 上游 <c>resume.spec.ts:705-718</c> 与 <c>cordis-lifecycle.spec.ts</c>：
    /// <c>getEffects()</c> 只枚举**活着**的 effect，顶层数组是快照而节点是活的。
    /// </summary>
    [Fact]
    public async Task GetEffectsEnumeratesOnlyLiveEffectsAndRetiresDisposedOwners()
    {
        var ctx = new Context();
        var inner = ctx.Effect(None, "inner");
        Assert.Equal(["inner"], ctx.Fiber.GetEffects().Select(effect => effect.Label));

        var outer = ctx.Effect(() => new Effect.Child(inner), "outer");
        var live = ctx.Fiber.GetEffects();
        Assert.Equal(["outer"], live.Select(effect => effect.Label));
        Assert.Equal(["inner"], Assert.Single(live).Children.Select(child => child.Label));
        Assert.DoesNotContain(live, effect => effect.Label == "inner");

        // ⚠️ 顶层数组是快照：已经拿到的那一次不会因为后续销毁而自己变短；
        // 但**重新调用** getEffects() 必须看不见已销毁的 owner。
        var snapshot = ctx.Fiber.GetEffects();
        await outer.DisposeAsync();
        Assert.Single(snapshot);
        Assert.Empty(ctx.Fiber.GetEffects());

        // child 由 owner 的 disposer 负责拆；再单独拆它不应抛、也不应复活。
        await inner.DisposeAsync();
        Assert.Empty(ctx.Fiber.GetEffects());
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 效果树是**递归**的：两层 <c>Effect.Child</c> 之后顶层只剩最外层，
    /// 逐层 <c>children</c> 身份逐位；销毁最外层连整棵子树一起退役。
    /// </summary>
    [Fact]
    public async Task NestedChildrenFormARecursiveTreeWithoutDuplicatingTopLevelEntries()
    {
        var ctx = new Context();
        var grand = ctx.Effect(None, "grand");
        var inner = ctx.Effect(() => new Effect.Child(grand), "inner");
        var outer = ctx.Effect(() => new Effect.Child(inner), "outer");

        var effects = ctx.Fiber.GetEffects();
        Assert.Equal(["outer"], effects.Select(effect => effect.Label));
        var owner = Assert.Single(effects);
        Assert.Equal(["inner"], owner.Children.Select(child => child.Label));
        Assert.Equal(["grand"], Assert.Single(owner.Children).Children.Select(child => child.Label));
        Assert.DoesNotContain(effects, effect => effect.Label is "inner" or "grand");

        await outer.DisposeAsync();
        Assert.Empty(ctx.Fiber.GetEffects());
        await ctx.Fiber.DisposeAsync();
    }

    private static IDictionary<string, object?> ResumeConfig() =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["agents"] = new List<object?>
            {
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = "main",
                    ["resumeSessionId"] = "deferred",
                    ["provider"] = "mock",
                    ["model"] = "mock",
                },
            },
        };

    private sealed class QuietAdapter : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, "x");
            yield return new BlockEndChunk(0, new TextBlock("x"));
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask;
        }
    }
}
