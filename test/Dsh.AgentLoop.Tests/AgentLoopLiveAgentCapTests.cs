namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Llm;
using Dsh.Loader;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 <c>settings.spec.ts:28</c> 的「preserving composed agents and the running loop」
/// 与 <c>tool-calls.spec.ts:342</c> 的「applies the configured cap to every factory-created agent」
/// 在<b>真代理</b>上的入口判据。
/// </summary>
/// <remarks>
/// <para>
/// <b>§422 只判到工厂，这一片补的是工厂造出来的代理。</b> §422 的
/// <c>AgentLoopLiveCapTests</c> 判 <c>agentLoopConfig</c> 服务／<c>AgentLoop.Config</c>，
/// <c>ToolCallSchedulerTests.AVolatileBudgetChangeIsSampledByTheNextToolGroup</c> 用的是
/// <b>自建</b>调度器；两者都没有经过 <c>AgentLoop.CreateAsync</c> →
/// <c>new ReactLoopAgent(..., _config, ...)</c> → <c>ReactLoopAgent.Config</c> 这条真入口。
/// 按 §198「单元判据 ≠ 入口判据」「同一条接缝 ≠ 同一格观察点」，本片三格各自独立。
/// </para>
/// <para>
/// <b>⚠️ 探针实测（§305）修正了上一轮的推断</b>：真代理与工厂拿到的是<b>同一个
/// <c>AgentLoopConfig</c> 对象</b>（<c>AgentLoop.cs:867</c> 传 <c>_config</c>、
/// <c>ReactLoopAgent.cs:162</c> 直接 <c>Config = config</c>）；而 <c>agentLoopConfig</c>
/// 服务是 §422 <c>config with { Agents = … }</c> 造出的<b>另一份</b>，
/// 三者共享<b>同一个 <c>VolatileRef</c></b>。所以本片按实测分别钉
/// 「工厂↔代理同一对象」与「服务↔工厂同一引用」，不照抄「两份/三份配置」的笼统说法。
/// 探针另实测：热更新 <c>4 → 1 → 2</c> 时更新<b>前</b>造的代理逐档跟随，
/// <c>sameAgent=True</c>／<c>sameLoop=True</c>／<c>sameFiber=True</c>。
/// </para>
/// <para>
/// <b>真入口</b>：Loader <c>Entry.UpdateAsync</c> 的 volatile-only 快路径
/// （<c>CommitVolatile → VolatileRef.Update</c>），与 §422 同款；造代理走
/// <c>AgentLoop.CreateAsync(SessionId, AgentOptions)</c>，夹具沿用
/// <c>AgentLoopFactoryTests</c> 的 <c>Mock</c>（只给 <c>Provider</c>／<c>Model</c>，
/// 不注册模型适配器、不跑一整步工具调用）。<b><c>src</c> 0 改动</b>。
/// </para>
/// </remarks>
public sealed class AgentLoopLiveAgentCapTests
{
    private sealed class Tree(Context ctx, IPluginSource plugins) : EntryTree(ctx, plugins)
    {
        public override void Write()
        {
        }
    }

    private sealed record World(
        EntryTree Tree,
        string Id,
        Fiber Fiber,
        AgentLoop Loop,
        AgentLoopConfig Config);

    private static Dictionary<string, object?> Raw(long cap) =>
        new(StringComparer.Ordinal) { ["maxParallelToolCalls"] = cap };

    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    private static async Task<World> StartAsync(long cap)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
        _ = new LlmRuntime(ctx);
        _ = new PromptService(ctx, new SystemPromptConfig());

        // ToolRuntime.Plugin 依赖 systemPrompt，必须等上面的 prompt 服务先 Provide。
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();

        var plugins = new PluginTable().Register("agentLoop", AgentLoop.Plugin);
        var tree = new Tree(ctx, plugins);
        var id = await tree.CreateAsync(new EntryOptions
        {
            Id = "loop",
            Name = "agentLoop",
            Config = Raw(cap),
        });
        await tree.AwaitAsync();

        var fiber = tree.Find(id)!.Fiber!;
        var loop = Assert.IsType<AgentLoop>(fiber.Ctx.Get<AgentLoop>(AgentLoop.ServiceName));
        var config = Assert.IsType<AgentLoopConfig>(fiber.Ctx.Get<AgentLoopConfig>(AgentLoop.ConfigServiceName));
        return new World(tree, id, fiber, loop, config);
    }

    private static async Task UpdateAsync(World world, long cap)
    {
        await world.Tree.UpdateAsync(
            world.Id,
            new EntryOptionsPatch { Config = Optional<object?>.Of(Raw(cap)) });
        await world.Tree.AwaitAsync();
    }

    private static async Task<ReactLoopAgent> AgentAsync(World world, string id) =>
        Assert.IsType<ReactLoopAgent>(
            await world.Loop.CreateAsync(new SessionId(id), Mock));

    private static IAgent? Registered(World world, string id) =>
        world.Fiber.Ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Get(new SessionId(id));

    /// <summary>① 更新<b>前</b>造的代理，在 4→1→2 三档里逐档跟随，且没被重建。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：只判 4 → 1 时「getter 一次性缓存了新值」也全绿。
    /// <c>Assert.Same</c> 三件（fiber／工厂／注册表里的代理）合起来钉住
    /// 「热更新走的是换快照，不是把整套循环重挂一遍」；<c>agent.Config</c> 与
    /// <c>loop.Config</c> 是同一对象，则钉住 <c>ReactLoopAgent</c> 构造没有把配置复制成快照。
    /// </remarks>
    [Fact]
    public async Task AFactoryCreatedAgentReadsTheLiveBudgetAfterAVolatileUpdate()
    {
        var world = await StartAsync(4);
        var agent = await AgentAsync(world, "a1");

        // ⚠️ 三份配置不是「三个同一对象」：`agentLoopConfig` 服务与 `AgentLoop.Config`
        // 是 §422 `config with { Agents = … }` 造出的两份，工厂与真代理才是同一个对象；
        // 三者共享的是**同一个稳定引用**。首版把服务与工厂 Assert.Same 是错的，按实测改。
        Assert.Same(
            world.Config.LiveMaxParallelToolCalls,
            world.Loop.Config.LiveMaxParallelToolCalls);
        Assert.Same(world.Loop.Config, agent.Config);
        Assert.Equal(4, agent.Config.MaxParallelToolCalls);

        foreach (var cap in new[] { 1, 2 })
        {
            await UpdateAsync(world, cap);

            Assert.Same(world.Fiber, world.Tree.Find(world.Id)!.Fiber);
            Assert.Same(world.Loop, world.Fiber.Ctx.Get<AgentLoop>(AgentLoop.ServiceName));
            Assert.Same(agent, Registered(world, "a1"));
            Assert.Same(world.Loop.Config, agent.Config);

            Assert.Equal(cap, world.Loop.Config.MaxParallelToolCalls);
            Assert.Equal(cap, agent.Config.MaxParallelToolCalls);
        }
    }

    /// <summary>② 更新前后各造一个代理，两者读的是同一份当前快照。</summary>
    /// <remarks>
    /// <b>这一格判的是「后来造的代理不会拿到旧配置」</b>：只判老代理时，
    /// 「<c>CreateAsync</c> 在构造时把 cap 抄进一份私有副本」的实现也全绿。
    /// 两个代理的 <c>Config</c> 都与 <c>loop.Config</c> 同一对象、
    /// <c>LiveMaxParallelToolCalls</c> 同一引用，再一起经历 1 → 2 的第二档，
    /// 才把「每次读都从引用取当前值」钉住。
    /// </remarks>
    [Fact]
    public async Task AgentsCreatedBeforeAndAfterAnUpdateShareTheSameStableReference()
    {
        var world = await StartAsync(4);
        var before = await AgentAsync(world, "before");

        await UpdateAsync(world, 1);
        var after = await AgentAsync(world, "after");

        Assert.Same(world.Loop.Config, before.Config);
        Assert.Same(world.Loop.Config, after.Config);
        Assert.Same(
            before.Config.LiveMaxParallelToolCalls,
            after.Config.LiveMaxParallelToolCalls);
        Assert.Equal(1, before.Config.MaxParallelToolCalls);
        Assert.Equal(1, after.Config.MaxParallelToolCalls);

        await UpdateAsync(world, 2);
        Assert.Equal(2, world.Loop.Config.MaxParallelToolCalls);
        Assert.Equal(2, before.Config.MaxParallelToolCalls);
        Assert.Equal(2, after.Config.MaxParallelToolCalls);
    }

    /// <summary>③ 坏更新不改任何代理的预算；随后合法更新仍能把两个代理一起带走。</summary>
    /// <remarks>
    /// <b>两档分别钉 min(1) 与 step(1)</b>；每档都判工厂＋两个代理三处，
    /// 少了「两个代理」这半边，判据就退化成 §422 T101 的重复报数。
    /// 正对照是同一世界随后合法更新到 2 全跟着变 —— 没有它，
    /// 「把整条更新废掉」也全绿。形状按实测：坏 <c>0</c> 在本仓不会从
    /// <c>UpdateAsync</c> 抛给调用方（<c>CommitVolatile</c> 记日志后返回「已处理」）。
    /// </remarks>
    [Fact]
    public async Task AnInvalidCapUpdateChangesNoAgentsBudget()
    {
        var world = await StartAsync(4);
        var first = await AgentAsync(world, "first");
        await UpdateAsync(world, 1);
        var second = await AgentAsync(world, "second");

        foreach (var bad in new object?[] { 0L, 1.5d })
        {
            await world.Tree.UpdateAsync(
                world.Id,
                new EntryOptionsPatch
                {
                    Config = Optional<object?>.Of(
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["maxParallelToolCalls"] = bad,
                        }),
                });
            await world.Tree.AwaitAsync();

            Assert.Same(world.Fiber, world.Tree.Find(world.Id)!.Fiber);
            Assert.Equal(1, world.Loop.Config.MaxParallelToolCalls);
            Assert.Equal(1, first.Config.MaxParallelToolCalls);
            Assert.Equal(1, second.Config.MaxParallelToolCalls);
        }

        // 正对照：坏更新之后同一条引用还能被合法值换掉，两个代理都跟着变。
        await UpdateAsync(world, 2);
        Assert.Equal(2, world.Loop.Config.MaxParallelToolCalls);
        Assert.Equal(2, first.Config.MaxParallelToolCalls);
        Assert.Equal(2, second.Config.MaxParallelToolCalls);
    }
}
