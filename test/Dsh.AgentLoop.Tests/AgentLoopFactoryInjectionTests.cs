namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// <c>C264</c> 的**注入装配判据**：<see cref="AgentLoop.FactoryPlugin"/> 把上游
/// <c>static inject</c> 的六个服务交给 Cordis 解析，齐备后才从 ctx 读依赖造工厂。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者</b>：上游 <c>packages/core/agent-loop/src/index.ts:342</c> 逐字
/// <c>static inject = ['agents','sessions','llm','tools','systemPrompt','sessionProjections']</c>，
/// <c>constructor(ctx, config)</c> 里 <c>super(ctx, 'agentLoop')</c> 把实例注册成服务。
/// 本仓该形状曾长期是 <c>C264</c> 的 <c>gap</c>：§369 只落了配置装载，
/// §397／§414／§418 三次复核都写明「要闭合必须改依赖注入装配，属独立议题」。
/// </para>
/// <para>
/// <b>判重边界（§198）</b>：<c>test/Dsh.Cordis.Tests/ServiceReadinessTests.cs</c> 的 8 条
/// 判的是通用 <c>ctx.Inject</c> 机制（一个名为 <c>store</c> 的假服务、只看 <c>ran</c>
/// 布尔与 <c>FiberState</c>）；<c>AgentLoopConfigLoadTests.cs</c> 的 4 条判的是
/// <c>AgentLoop.Plugin</c> 的配置装载半边。本片五条**全部**走
/// <c>ctx.Plugin(AgentLoop.FactoryPlugin).AwaitAsync()</c> 真入口，观察的是
/// 「<c>AgentLoop</c> 这一层的工厂有没有装配出来、占没占工厂槽、能不能真造代理」，
/// 不重测通用机制，也不重测 <c>Parse</c>。
/// </para>
/// <para>
/// <b>⚠️ 探针实测（§305 探针先于判据）</b>：撤回一个服务后**重新挂载**会撞
/// <c>prompt variable "provider" is already registered</c> —— 那是 <c>C359</c> 的既有形状
/// （两条变量挂在提示词服务自己的 fiber 上、不由工厂撤下）。本片不改它，
/// T5 只钉**单向**卸载后果 + 独立世界正对照，不硬凑「撤回→重挂载」的对称档。
/// </para>
/// </remarks>
public sealed class AgentLoopFactoryInjectionTests
{
    /// <summary>上游 <c>static inject</c> 数组的逐字快照（连顺序都是判据）。</summary>
    private static readonly string[] UpstreamInject =
    [
        "agents",
        "sessions",
        "llm",
        "tools",
        "systemPrompt",
        "sessionProjections",
    ];

    /// <summary>本仓六个 <c>ServiceName</c> 常量，按上游顺序排。</summary>
    private static readonly string[] ServiceNames =
    [
        AgentRegistry.ServiceName,
        SessionStore.ServiceName,
        LlmRuntime.ServiceName,
        ToolRuntime.ServiceName,
        PromptService.ServiceName,
        SessionProjectionRegistry.ServiceName,
    ];

    private sealed record World(Context Ctx, Fiber? Tools);

    /// <summary>挂六个真服务、可选装载配置。<c>llm</c>／<c>systemPrompt</c> 由构造期 Provide。</summary>
    private static async Task<World> StartAsync(
        bool withTools = true,
        bool loadConfig = true,
        long? maxParallel = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
        _ = new LlmRuntime(ctx);
        _ = new PromptService(ctx, new SystemPromptConfig());

        Fiber? tools = null;
        if (withTools)
        {
            tools = ctx.Plugin(ToolRuntime.Plugin);
            await tools.AwaitAsync();
        }

        if (loadConfig)
        {
            var raw = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (maxParallel is not null)
            {
                raw["maxParallelToolCalls"] = maxParallel.Value;
            }

            await ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync();
        }

        return new World(ctx, tools);
    }

    private static AgentLoop? Factory(Context ctx) => ctx.Get<AgentLoop>(AgentLoop.ServiceName);

    /// <summary>工厂槽是不是空着：空 → <c>FREE</c>；被占 → 逐字的重复注册消息。</summary>
    private static async Task<string> SlotAsync(AgentRegistry agents)
    {
        try
        {
            var slot = agents.SetFactory(new ProbeFactory());
            await slot.DisposeAsync();
            return "FREE";
        }
        catch (Exception error)
        {
            return error.Message;
        }
    }

    /// <summary>① 六个 inject 名逐字一致；只缺 <c>tools</c> 时不装配，补齐后同一 fiber 自动装配。</summary>
    /// <remarks>
    /// <b>只判声明数组是结构恒真</b>：把 <c>Inject</c> 写对但根本不接进 <c>Plugin</c> 也全绿；
    /// 只判「缺 tools 不装配」时「整条装配被废掉」也全绿 ⇒ 两半必须一起判，
    /// 且补齐后的正对照要落在**同一个** fiber 上（另起一个世界会把「依赖重新评估」放跑）。
    /// 这一格正是 §418 用来判「改装配牵动夹具」的那条：既有夹具缺的只有 <c>tools</c>。
    /// </remarks>
    [Fact]
    public async Task TheFactoryPluginDeclaresTheSixUpstreamInjectNamesAndWaitsForTools()
    {
        Assert.Equal(UpstreamInject, ServiceNames);
        Assert.Equal(UpstreamInject, AgentLoop.FactoryPlugin.Inject.Keys.ToArray());
        Assert.All(AgentLoop.FactoryPlugin.Inject.Values, value => Assert.Null(value));

        var world = await StartAsync(withTools: false);
        var fiber = world.Ctx.Plugin(AgentLoop.FactoryPlugin);
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Pending, fiber.State);
        Assert.Null(Factory(world.Ctx));

        // 正对照：只补 tools，不加任何新插件调用，同一个 fiber 应当自己从 Pending 走到 Active。
        await world.Ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Active, fiber.State);
        Assert.NotNull(Factory(world.Ctx));
    }

    /// <summary>② 六个服务**逐个**恰好只缺一个都不装配；六个都在时 callback 真跑并严格读服务。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：只判 <c>tools</c> 那一档时「依赖表只认一个名字」也全绿。
    /// 六档用占位对象造「恰好缺一个」，于是每档都单独证明那一个名字是硬依赖，
    /// 且 callback 一次都没跑（<c>agentLoop</c> 服务始终为 null）。
    /// 正对照把六个占位全摆上并装载配置：callback 必须跑，且因占位类型不对
    /// fail-loud 抛 <c>agent-loop requires the sessions service</c> ——
    /// 少了它，「把整条装配废掉」会让六档全绿。
    /// </remarks>
    [Fact]
    public async Task EachInjectedServiceIsAHardRequirementAndAllSixTogetherActivateTheCallback()
    {
        var observed = new List<string>();
        foreach (var missing in ServiceNames)
        {
            var ctx = new Context();
            foreach (var name in ServiceNames)
            {
                if (name != missing)
                {
                    ctx.Provide(name, new object());
                }
            }

            var fiber = ctx.Plugin(AgentLoop.FactoryPlugin);
            await fiber.AwaitAsync();

            Assert.Equal(FiberState.Pending, fiber.State);
            Assert.Null(Factory(ctx));
            observed.Add(missing);
        }

        Assert.Equal(ServiceNames, observed);

        var all = new Context();
        foreach (var name in ServiceNames)
        {
            all.Provide(name, new object());
        }

        await all.Plugin(AgentLoop.Plugin, new Dictionary<string, object?>()).AwaitAsync();
        var allFiber = all.Plugin(AgentLoop.FactoryPlugin);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => allFiber.AwaitAsync());

        Assert.Equal("agent-loop requires the sessions service", error.Message);
        Assert.Equal(FiberState.Failed, allFiber.State);
        Assert.Null(Factory(all));
    }

    /// <summary>③ 装配出的工厂读的是已装载配置，并经 ctx 里那两个注册表真造出代理。</summary>
    /// <remarks>
    /// <b>缺省 10／显式 4 两档都要跑完</b>：只判缺省档时「一律写 10」也全绿；
    /// 只判显式档时「根本没读配置服务」也可能碰巧全绿。
    /// <c>CreateAsync</c> 之后两张表里都得有那个 id —— 钉的是「工厂用的是 ctx 里的
    /// <c>sessions</c>／<c>agents</c> 实例」，不是另造了一套私有表。
    /// </remarks>
    [Fact]
    public async Task TheAssembledFactoryReadsItsConfigAndDrivesTheContextServices()
    {
        var values = new List<int>();
        foreach (var (raw, expected) in new (long?, int)[] { (null, 10), (4L, 4) })
        {
            var world = await StartAsync(maxParallel: raw);
            await world.Ctx.Plugin(AgentLoop.FactoryPlugin).AwaitAsync();

            var loop = Factory(world.Ctx);
            Assert.NotNull(loop);
            values.Add(loop.Config.MaxParallelToolCalls);

            var id = new SessionId("factory-" + expected);
            _ = await loop.CreateAsync(id);
            Assert.NotNull(world.Ctx.Get<SessionStore>(SessionStore.ServiceName)!.Get(id));
            Assert.NotNull(world.Ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Get(id));
        }

        Assert.Equal(new[] { 10, 4 }, values);
    }

    /// <summary>④ 没装载配置时六服务齐备也不装配，fail-loud 而不回落到默认配置。</summary>
    /// <remarks>
    /// 配置**不在** inject 里（上游六个名字里没有 <c>agentLoopConfig</c>），
    /// 所以这一格是 <c>AgentLoop</c> 层独有的硬前提：依赖全齐也必须拒绝。
    /// 正对照另起一个装载了配置的世界，钉住「不是整条装载被废掉」。
    /// </remarks>
    [Fact]
    public async Task AnUnloadedConfigFailsLoudEvenWhenAllSixServicesArePresent()
    {
        var unloaded = await StartAsync(loadConfig: false);
        var fiber = unloaded.Ctx.Plugin(AgentLoop.FactoryPlugin);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fiber.AwaitAsync());

        Assert.Equal(
            "agent-loop config has not been loaded; load AgentLoop.Plugin first",
            error.Message);
        Assert.Equal(FiberState.Failed, fiber.State);
        Assert.Null(Factory(unloaded.Ctx));

        var loaded = await StartAsync();
        var loadedFiber = loaded.Ctx.Plugin(AgentLoop.FactoryPlugin);
        await loadedFiber.AwaitAsync();

        Assert.Equal(FiberState.Active, loadedFiber.State);
        Assert.NotNull(Factory(loaded.Ctx));
    }

    /// <summary>⑤ 撤回一个 inject 服务 → 工厂服务撤下、fiber 退回 Pending、工厂槽释放。</summary>
    /// <remarks>
    /// <b>三条后果方向都要钉</b>：只判「服务 null」时「插件还活着但把服务藏了」也全绿；
    /// 只判 Pending 时「服务没撤」也全绿；工厂槽那条则钉住 <c>loop.DisposeAsync()</c> 真跑过。
    /// 正对照是不撤回的独立世界，证明这不是一个全局开关。
    /// ⚠️ 探针实测：撤回后**重挂载**会撞 <c>prompt variable "provider" is already registered</c>
    /// （<c>C359</c> 的既有形状，两条变量挂在提示词服务自己的 fiber 上），按实测不补对称档。
    /// </remarks>
    [Fact]
    public async Task WithdrawingAnInjectedServiceUnloadsTheFactoryAndReleasesTheFactorySlot()
    {
        var world = await StartAsync();
        var agents = world.Ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var fiber = world.Ctx.Plugin(AgentLoop.FactoryPlugin);
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Active, fiber.State);
        Assert.NotNull(Factory(world.Ctx));
        Assert.Equal("an agent factory is already registered", await SlotAsync(agents));

        await world.Tools!.DisposeAsync();
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Pending, fiber.State);
        Assert.Null(Factory(world.Ctx));
        Assert.Equal("FREE", await SlotAsync(agents));

        var control = await StartAsync();
        var controlFiber = control.Ctx.Plugin(AgentLoop.FactoryPlugin);
        await controlFiber.AwaitAsync();

        Assert.Equal(FiberState.Active, controlFiber.State);
        Assert.NotNull(Factory(control.Ctx));
    }

    /// <summary>只用来占/探工厂槽，两个入口都不会被调用。</summary>
    private sealed class ProbeFactory : AgentFactory
    {
        public Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options) =>
            throw new NotSupportedException();

        public Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options) =>
            throw new NotSupportedException();
    }
}
