namespace Dsh.AgentLoop.Tests;

using System.Globalization;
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
/// 上游 <c>packages/core/agent-loop/tests/settings.spec.ts:28</c> 的
/// 「updates future scheduler budgets while preserving composed agents and the running loop」
/// 真入口判据，外加 <c>C265</c> 在<b>热更新读预算</b>这条新路径上的后果。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么必须走 Loader，不能走 <c>Fiber.Update</c>。</b> 上游 <c>liveConfig</c>
/// 用 <c>entry.update({ config: next })</c>，走的是「只改 volatile 字段不重挂」那条捷径；
/// 本仓同一条捷径在 <c>Entry.UpdateAsync</c> → <c>CommitVolatile</c> →
/// <c>VolatileRef.Update(target, source)</c>。<c>Fiber.Update</c> 会 <c>RestartAsync</c>
/// 重跑 callback，而 <c>AgentLoop.Plugin</c> 的 callback 重跑必然撞
/// <c>prompt variable "provider" is already registered</c>（§419 探针实证）——
/// 于是「更新后世界仍健康、工厂仍是同一个实例」反过来钉住了<b>callback 根本没重跑</b>。
/// </para>
/// <para>
/// <b>判重边界（§198）</b>：<c>EntryUpdateTests</c> 用假插件判的是 Loader 通用机制，
/// <c>AgentLoopConfigCapTests</c> 判的是<b>装载期</b>坏配置（<c>ctx.Plugin</c> →
/// <c>Fiber.ResolveConfig</c> 在 callback 之前抛），<c>AgentLoopConfigLoadTests</c>／
/// <c>AgentLoopFactoryInjectionTests</c> 判的是装载形状。本片四条全部走
/// <c>Entry.UpdateAsync</c> 的<b>装载后热更新</b>真入口，判的是已经发布出去的
/// <c>agentLoopConfig</c>／<c>AgentLoop.Config</c> 两份配置看不看得见新快照。
/// </para>
/// <para>
/// <b>⚠️ 探针实测（§305）</b>：改造前 <c>Fiber.Config</c> 里的 <c>VolatileRef</c>
/// 已经按 <c>4 → 1 → 1（0 被拒）→ 2</c> 换过三趟快照，而
/// <c>AgentLoopConfig.MaxParallelToolCalls</c> 与 <c>AgentLoop.Config.MaxParallelToolCalls</c>
/// 一路停在 <b>4</b> —— 落差精确落在 <c>AgentLoopConfigSchema.FromResolved</c> 的
/// <c>UnwrapVolatile</c> 压平，以及 <c>AgentLoop</c> 构造里那行
/// <c>MaxParallelToolCalls = config.MaxParallelToolCalls</c> 的第二次压平。
/// 另：<c>0</c> 在本仓<b>不会</b>从 <c>UpdateAsync</c> 抛给调用方 ——
/// <c>CommitVolatile</c> 把 <c>ResolveConfig</c> 的 <c>ValidationException</c>
/// 记进日志后返回「已处理」，运行中的引用完好无损。按实测写形状，不照抄上游
/// <c>rejects.toThrow()</c> 的失败位置。
/// </para>
/// </remarks>
public sealed class AgentLoopLiveCapTests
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

    private static VolatileRef Live(Fiber fiber) =>
        Assert.IsType<VolatileRef>(
            ((IDictionary<string, object?>)fiber.Config!)["maxParallelToolCalls"]);

    private static Fiber CurrentFiber(World world) => world.Tree.Find(world.Id)!.Fiber!;

    /// <summary>① 4 → 1 → 2 三档逐位：不重挂载，两份已发布的配置都读到当前快照。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：只判 4 → 1 时，「getter 一次性缓存了新值」也全绿；
    /// 再换到 2 才钉住「每次读都从引用取当前快照」。<c>agents</c> 保持空列表是
    /// 上游 <c>settings.spec.ts:34</c> 那一格（启动配置不跟着 volatile 一起变）。
    /// </remarks>
    [Fact]
    public async Task AVolatileCapUpdateChangesThePublishedBudgetWithoutReloadingTheLoop()
    {
        var world = await StartAsync(4);
        var live = Live(world.Fiber);
        Assert.Equal(4, world.Config.MaxParallelToolCalls);
        Assert.Equal(4, world.Loop.Config.MaxParallelToolCalls);
        Assert.Empty(world.Config.Agents);

        foreach (var (cap, text) in new (int Cap, string Text)[] { (1, "1"), (2, "2") })
        {
            await UpdateAsync(world, cap);

            // 同一 fiber、同一工厂、同一份配置服务 ⇒ callback 一次都没重跑。
            Assert.Same(world.Fiber, CurrentFiber(world));
            Assert.Same(world.Loop, CurrentFiber(world).Ctx.Get<AgentLoop>(AgentLoop.ServiceName));
            Assert.Same(world.Config, CurrentFiber(world).Ctx.Get<AgentLoopConfig>(AgentLoop.ConfigServiceName));

            // kernel 换的还是**原来那个引用**；两份配置各自从它读到同一份新快照。
            Assert.Same(live, Live(CurrentFiber(world)));
            Assert.Equal(text, Convert.ToString(live.Get(), CultureInfo.InvariantCulture));
            Assert.Equal(cap, world.Config.MaxParallelToolCalls);
            Assert.Equal(cap, world.Loop.Config.MaxParallelToolCalls);
            Assert.Empty(world.Config.Agents);
        }
    }

    /// <summary>② <c>0</c>／<c>1.5</c> 两档坏更新被 schema 拦下，预算不动、引用不换。</summary>
    /// <remarks>
    /// <b>两档分别钉 min(1) 与 step(1)</b>：只判 0 时，「只接了 min 没接 step」也全绿。
    /// 每档独立世界，避免上一档坏配置留在 <c>Options</c> 里污染下一档的比较。
    /// 正对照是同一世界随后合法更新到 1 能成功 —— 少了它，「把整条更新废掉」也全绿。
    /// </remarks>
    [Fact]
    public async Task InvalidCapUpdatesAreRejectedWithoutChangingTheLiveBudget()
    {
        foreach (var patch in new object?[] { 0L, 1.5d })
        {
            var world = await StartAsync(4);
            var live = Live(world.Fiber);

            await world.Tree.UpdateAsync(
                world.Id,
                new EntryOptionsPatch
                {
                    Config = Optional<object?>.Of(
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["maxParallelToolCalls"] = patch,
                        }),
                });
            await world.Tree.AwaitAsync();

            Assert.Same(world.Fiber, CurrentFiber(world));
            Assert.Same(live, Live(CurrentFiber(world)));
            Assert.Equal("4", Convert.ToString(live.Get(), CultureInfo.InvariantCulture));
            Assert.Equal(4, world.Config.MaxParallelToolCalls);
            Assert.Equal(4, world.Loop.Config.MaxParallelToolCalls);

            // 正对照：坏更新之后同一个引用还能被合法值换掉。
            await UpdateAsync(world, 1);
            Assert.Same(live, Live(CurrentFiber(world)));
            Assert.Equal(1, world.Config.MaxParallelToolCalls);
            Assert.Equal(1, world.Loop.Config.MaxParallelToolCalls);
        }
    }

    /// <summary>③ 热更新到 int32 越界的值：读预算时由 C265 守卫拒，随后可恢复。</summary>
    /// <remarks>
    /// <b>这是 §422 新开的一条路径。</b> 装载期 <c>3000000000</c> 由
    /// <c>FromResolved</c> 的 <c>ReadInt</c> 拒（<c>AgentLoopConfigCapTests</c>）；
    /// 热更新时 <c>Node</c> 没有 <c>Max</c>，<c>ResolveConfig</c> 放行、
    /// <c>VolatileRef.Update</c> 真的换了快照，于是在<b>活 getter</b> 里第二次撞上守卫。
    /// 「引用确实换了」证明不是「更新被跳过」；「随后合法 2 恢复」是成功路径正对照，
    /// 少了它「把整条读取废掉」也全绿。上游 JS number 无 int32 ⇒ <c>C265</c> 方向更严。
    /// </remarks>
    [Fact]
    public async Task ACapBeyondInt32IsRejectedOnTheLiveReadAndTheBudgetCanRecover()
    {
        var world = await StartAsync(4);
        var live = Live(world.Fiber);
        await UpdateAsync(world, 3_000_000_000L);

        Assert.Same(live, Live(CurrentFiber(world)));
        Assert.Equal(
            "3000000000",
            Convert.ToString(live.Get(), CultureInfo.InvariantCulture));
        var error = Assert.Throws<InvalidOperationException>(
            () => _ = world.Config.MaxParallelToolCalls);
        Assert.Equal(
            "invalid config: maxParallelToolCalls 3000000000 exceeds int32 range",
            error.Message);
        Assert.Throws<InvalidOperationException>(() => _ = world.Loop.Config.MaxParallelToolCalls);

        await UpdateAsync(world, 2);
        Assert.Same(live, Live(CurrentFiber(world)));
        Assert.Equal(2, world.Config.MaxParallelToolCalls);
        Assert.Equal(2, world.Loop.Config.MaxParallelToolCalls);
    }
}
