namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// <c>C264</c> 的**一步装配判据**：<see cref="AgentLoop.Plugin"/> 同时声明上游的
/// <c>static Config</c> 与六个 <c>static inject</c>，一次激活就把校验、依赖解析、
/// 工厂构造与两个服务注册全做完。
/// </summary>
/// <remarks>
/// <para>
/// <b>本文件由 §419 的五条改写而来（§420，用户授权「合成一个」）。</b> §419 那五条判的是
/// 「先 <c>AgentLoop.Plugin</c> 装载配置、再 <c>FactoryPlugin</c> 装工厂」的**两步**链条；
/// §420 把两个入口合成一个，其中「未装载配置时 fail-loud」那一格不再存在（配置就是这个
/// Plugin 的入参），改钉「坏配置由内核在 callback 之前拦下、不留半装状态」。
/// 五条仍然全部走 <c>ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync()</c> 真入口，
/// 观察点换成一步装配独有的后果，不与 §419 重复报数，也不重测
/// <c>ServiceReadinessTests</c> 的通用 inject 机制。
/// </para>
/// <para>
/// <b>裁决者</b>：上游 <c>packages/core/agent-loop/src/index.ts:342</c> 的
/// <c>static inject = ['agents','sessions','llm','tools','systemPrompt','sessionProjections']</c>、
/// <c>:345</c> 的 <c>static Config</c> 与 <c>constructor(ctx, config)</c> 里的
/// <c>super(ctx, 'agentLoop')</c>。
/// </para>
/// <para>
/// <b>⚠️ 探针实证（§305）</b>：把 <c>Node</c> 挂给内核后，callback 里再调
/// <c>Parse</c> 会二次撞 <c>VolatileRef</c>；改成读内核已校验的字典
/// （<c>AgentLoopConfigSchema.FromResolved</c>）才可行。坏配置由内核的
/// <c>ValidationException</c> 在 callback 之前拦下，与上游 <c>static Config</c> 同形。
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

    /// <summary>挂六个真服务。<c>llm</c>／<c>systemPrompt</c> 由构造期 Provide。</summary>
    private static async Task<World> StartAsync(bool withTools = true)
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

        return new World(ctx, tools);
    }

    private static IDictionary<string, object?> Raw(long? maxParallel = null)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (maxParallel is not null)
        {
            data["maxParallelToolCalls"] = maxParallel.Value;
        }

        return data;
    }

    private static IDictionary<string, object?> Bad() => new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["agents"] = new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "main",
                ["sessionId"] = "",
            },
        },
    };

    private static AgentLoop? Factory(Context ctx) => ctx.Get<AgentLoop>(AgentLoop.ServiceName);

    private static AgentLoopConfig? Loaded(Context ctx) =>
        ctx.Get<AgentLoopConfig>(AgentLoop.ConfigServiceName);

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

    /// <summary>① 一次 Plugin 就把两个服务与工厂槽全部装好；缺省 10／显式 4 两档逐位。</summary>
    /// <remarks>
    /// <b>「一步」的牙齿在装配前那一档</b>：挂 Plugin 之前两个服务都 null、工厂槽空着；
    /// 只挂一次、<c>AwaitAsync()</c> 回来之后三者同时到位。少了装配前那档，
    /// 「其实还有第二步」也全绿。两档配置是属性组合：只判缺省档时「一律写 10」也绿。
    /// </remarks>
    [Fact]
    public async Task OnePluginAssemblyProvidesBothServicesAndOccupiesTheFactorySlot()
    {
        var values = new List<int>();
        foreach (var (raw, expected) in new (IDictionary<string, object?> Raw, int)[]
        {
            (Raw(), 10),
            (Raw(4L), 4),
        })
        {
            var world = await StartAsync();
            var agents = world.Ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;

            Assert.Null(Factory(world.Ctx));
            Assert.Null(Loaded(world.Ctx));
            Assert.Equal("FREE", await SlotAsync(agents));

            var fiber = world.Ctx.Plugin(AgentLoop.Plugin, raw);
            await fiber.AwaitAsync();

            Assert.Equal(FiberState.Active, fiber.State);
            var loop = Factory(world.Ctx);
            Assert.NotNull(loop);
            Assert.NotNull(Loaded(world.Ctx));
            Assert.Equal(expected, loop.Config.MaxParallelToolCalls);
            Assert.Equal("an agent factory is already registered", await SlotAsync(agents));
            values.Add(loop.Config.MaxParallelToolCalls);
        }

        Assert.Equal(new[] { 10, 4 }, values);
    }

    /// <summary>② 六个 inject 名逐字／同序；只缺 <c>tools</c> 时整条停在 Pending，补齐后自动激活。</summary>
    /// <remarks>
    /// <b>只判声明数组是结构恒真</b>：写对名字但没接进 <c>Plugin</c> 也全绿；
    /// 只判「缺 tools 不装配」时「整条装配废掉」也全绿。正对照必须落在**同一个** fiber 上，
    /// 且两个服务要同时出现 —— 这钉住的是「配置与工厂同属一次激活」，不是两步里的第二步。
    /// </remarks>
    [Fact]
    public async Task TheSixUpstreamInjectNamesAreDeclaredInOrderAndToolsIsAReadyGate()
    {
        Assert.Equal(UpstreamInject, ServiceNames);
        Assert.Equal(UpstreamInject, AgentLoop.Plugin.Inject.Keys.ToArray());
        Assert.All(AgentLoop.Plugin.Inject.Values, value => Assert.Null(value));
        Assert.NotNull(AgentLoop.Plugin.Config);

        var world = await StartAsync(withTools: false);
        var fiber = world.Ctx.Plugin(AgentLoop.Plugin, Raw());
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Pending, fiber.State);
        Assert.Null(Factory(world.Ctx));
        Assert.Null(Loaded(world.Ctx));

        await world.Ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Active, fiber.State);
        Assert.NotNull(Factory(world.Ctx));
        Assert.NotNull(Loaded(world.Ctx));
    }

    /// <summary>③ 六个服务逐个恰好只缺一个都不装配；六个都在时 callback 真跑并严格读服务。</summary>
    /// <remarks>
    /// 六档用占位对象造「恰好缺一个」，每档单独证明那一个名字是硬依赖，且 callback
    /// 一次都没跑（两个服务始终 null）。正对照把六个占位全摆上：callback 必须跑，
    /// 且因占位类型不对 fail-loud 抛 <c>agent-loop requires the sessions service</c>；
    /// 少了它「把整条装配废掉」会让六档全绿。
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

            var fiber = ctx.Plugin(AgentLoop.Plugin, Raw());
            await fiber.AwaitAsync();

            Assert.Equal(FiberState.Pending, fiber.State);
            Assert.Null(Factory(ctx));
            Assert.Null(Loaded(ctx));
            observed.Add(missing);
        }

        Assert.Equal(ServiceNames, observed);

        var all = new Context();
        foreach (var name in ServiceNames)
        {
            all.Provide(name, new object());
        }

        var allFiber = all.Plugin(AgentLoop.Plugin, Raw());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => allFiber.AwaitAsync());

        Assert.Equal("agent-loop requires the sessions service", error.Message);
        Assert.Equal(FiberState.Failed, allFiber.State);
        Assert.Null(Factory(all));
    }

    /// <summary>④ 坏配置由内核在 callback 之前拦下，两个服务与工厂槽都不留半装状态。</summary>
    /// <remarks>
    /// 声明式 <c>Config</c> 与上游 <c>static Config</c> 同形：校验发生在装载期、
    /// 异常是 <c>ValidationException</c> 而不是 callback 里 <c>Parse</c> 的
    /// <c>InvalidOperationException</c>。正对照另起一个世界用合法配置，
    /// 钉住「不是整条装载被废掉」。
    /// </remarks>
    [Fact]
    public async Task TheDeclaredConfigRejectsBadInputBeforeTheCallbackWithoutLeavingHalfState()
    {
        var bad = await StartAsync();
        var agents = bad.Ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var fiber = bad.Ctx.Plugin(AgentLoop.Plugin, Bad());
        var error = await Assert.ThrowsAsync<ValidationException>(() => fiber.AwaitAsync());

        Assert.StartsWith("invalid config:", error.Message, StringComparison.Ordinal);
        Assert.Contains("expected string length >= 1", error.Message, StringComparison.Ordinal);
        Assert.Equal(FiberState.Failed, fiber.State);
        Assert.Null(Factory(bad.Ctx));
        Assert.Null(Loaded(bad.Ctx));
        Assert.Equal("FREE", await SlotAsync(agents));

        var good = await StartAsync();
        var goodFiber = good.Ctx.Plugin(AgentLoop.Plugin, Raw());
        await goodFiber.AwaitAsync();

        Assert.Equal(FiberState.Active, goodFiber.State);
        Assert.NotNull(Factory(good.Ctx));
        Assert.NotNull(Loaded(good.Ctx));
    }

    /// <summary>⑤ 撤回一个 inject 服务 → 两个服务一起撤、fiber 退回 Pending、工厂槽释放。</summary>
    /// <remarks>
    /// <b>两个服务都要判</b>：只判工厂服务时「配置服务没跟着走」也全绿 —— 那正是两步
    /// 装配最容易漏的一格。工厂槽那条钉住 <c>loop.DisposeAsync()</c> 真跑过。
    /// 正对照是不撤回的独立世界，证明这不是全局开关。
    /// ⚠️ §419 探针实测：撤回后**重挂载**会撞
    /// <c>prompt variable "provider" is already registered</c>（<c>C359</c> 既有形状），
    /// 本片不改它，只钉单向卸载后果。
    /// </remarks>
    [Fact]
    public async Task WithdrawingAnInjectedServiceUnloadsBothServicesAndReleasesTheFactorySlot()
    {
        var world = await StartAsync();
        var agents = world.Ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var fiber = world.Ctx.Plugin(AgentLoop.Plugin, Raw());
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Active, fiber.State);
        Assert.NotNull(Factory(world.Ctx));
        Assert.NotNull(Loaded(world.Ctx));
        Assert.Equal("an agent factory is already registered", await SlotAsync(agents));

        await world.Tools!.DisposeAsync();
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Pending, fiber.State);
        Assert.Null(Factory(world.Ctx));
        Assert.Null(Loaded(world.Ctx));
        Assert.Equal("FREE", await SlotAsync(agents));

        var control = await StartAsync();
        var controlFiber = control.Ctx.Plugin(AgentLoop.Plugin, Raw());
        await controlFiber.AwaitAsync();

        Assert.Equal(FiberState.Active, controlFiber.State);
        Assert.NotNull(Factory(control.Ctx));
        Assert.NotNull(Loaded(control.Ctx));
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
