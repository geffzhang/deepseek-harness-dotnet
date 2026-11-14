namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// <c>C264</c> 的**入口判据**：<c>AgentLoopConfigSchema.Parse</c> 现在由
/// <see cref="AgentLoop.Plugin"/> 接进装载路径（上游 <c>static Config</c> 的装载期），
/// 规范化结果经新构造重载进 <see cref="AgentLoop.Config"/>。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者</b>：上游 <c>packages/core/agent-loop/src/index.ts:345</c> 的
/// <c>static Config</c> 与 <c>constructor(ctx, config)</c>——「加载时先过 schema 再进
/// 构造函数（空串 <c>sessionId</c> 因此在发布任何代理之前就被拒）」。
/// 本仓 <c>AgentLoopConfigSchemaTests</c> 的 16 条是<b>单元判据</b>（直接驱动
/// <c>Parse</c>），按 §198 不等于入口判据；这里四条全部走
/// <c>ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync()</c> 真入口。
/// </para>
/// <para>
/// <b>⚠️ 探针实测（不照抄 <c>SandboxPolicyService.Plugin</c> 先例）</b>：若把
/// <c>Node</c> 挂给内核的 <c>Fiber.ResolveConfig</c>，<c>.Volatile()</c> 字段会被包成
/// <c>VolatileRef</c>，<c>Parse</c> 二次校验必报
/// <c>expected number but got [object Object]</c>；坏配置又会在 callback 之前被
/// <c>ValidationException</c> 拦下。本片的装载入口把校验＋规范化整趟交给 <c>Parse</c>，
/// 所以坏配置在 <c>AwaitAsync()</c> 里抛 <c>InvalidOperationException: invalid config: …</c>。
/// </para>
/// <para>
/// <b>形状差仍在，<c>C264</c> 保持 <c>gap</c></b>：上游 <c>static inject</c> 的六个服务
/// 由 Cordis 解析、<c>ctx.plugin(AgentLoop, config)</c> 一步装好工厂；本仓只落了
    /// 「配置装载」这一支，依赖仍由调用方显式交进构造函数。
    /// ⚠️ **§420 时效标注**：上面「形状差仍在／保持 <c>gap</c>」是 §369 时点快照，
    /// 按 §337 逐字保留。§420 已把 <c>Plugin</c> 与 <c>FactoryPlugin</c> 合成一个
    /// 声明式入口（<c>static Config</c> ＋ 六个 <c>static inject</c> ＋ 一步造工厂），
    /// <c>C264</c> 改记 <c>resolved</c>。本类四条判据的夹具补了 <c>tools</c>、
    /// 坏配置异常改成内核的 <c>ValidationException</c>、成功路径改从
    /// <c>agentLoop</c> 服务读工厂（一步入口已占住工厂槽，再 <c>new AgentLoop(...)</c> 会撞）。
    /// </para>
    /// </remarks>
public sealed class AgentLoopConfigLoadTests
{
    private sealed record Stack(
        Context Ctx,
        SessionStore Sessions,
        AgentRegistry Agents,
        SessionProjectionRegistry Projections,
        ILlmCallSource Llm,
        PromptService Prompt);

    private static async Task<Stack> StartAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        // 不注册模型适配器：本片四条的 agents 要么为空、要么只判装载后的配置形状，
        // 不等 fire-and-forget 的配置驱动启动（§239 的失败由 reporter 咽下）。
        var llm = new LlmRuntime(ctx);
        var prompt = new PromptService(ctx, new SystemPromptConfig());

        // ⚠️ §420：ToolRuntime.Plugin 依赖 systemPrompt，必须等 prompt 服务先 Provide 再挂；
        // 否则它停在 PENDING，随后 AgentLoop.Plugin 的六服务就绪判定会缺 tools。
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        return new Stack(ctx, sessions, agents, projections, llm, prompt);
    }

    private static IDictionary<string, object?> Raw(
        object? maxParallel = null,
        IReadOnlyList<object?>? agents = null)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (maxParallel is not null)
        {
            data["maxParallelToolCalls"] = maxParallel;
        }

        if (agents is not null)
        {
            data["agents"] = agents;
        }

        return data;
    }

    private static Dictionary<string, object?> Agent(string id, string? sessionId = null) =>
        new(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["sessionId"] = sessionId,
        };

    private static AgentLoopConfig? Loaded(Context ctx) =>
        ctx.Get<AgentLoopConfig>(AgentLoop.ConfigServiceName, strict: false);

    private static AgentLoop FromLoaded(Stack stack) => new(
        stack.Ctx, stack.Sessions, stack.Agents, stack.Projections, stack.Llm, stack.Prompt);

    /// <summary>
    /// §420：一步入口已经造好工厂并占住工厂槽，成功路径只能从服务里读，
    /// 再 <c>new AgentLoop(...)</c> 会撞「an agent factory is already registered」。
    /// </summary>
    private static AgentLoop LoadedFactory(Stack stack) =>
        stack.Ctx.Get<AgentLoop>(AgentLoop.ServiceName)
        ?? throw new InvalidOperationException("agent-loop factory has not been assembled");

    /// <summary>坏配置在<b>装载期</b>被拒，配置服务根本没提供出来。</summary>
    /// <remarks>
    /// 正对照是同一份 ctx 换合法配置后能装载成功；少了它，「把整条装载废掉」也全绿。
    /// 「发布任何代理之前」按实测钉等价后果：<c>Loaded(ctx)</c> 为 null 且新构造重载
    /// 会抛「还没装载」，于是构造根本走不到 <c>ValidateConfiguredAgents</c> 那一步。
    /// </remarks>
    [Fact]
    public async Task AnInvalidConfigIsRejectedDuringPluginLoadBeforeTheConstructorRuns()
    {
        var stack = await StartAsync();
        var bad = Raw(agents: new List<object?> { Agent("main", "") });

        // §420：声明式 Config 由内核在 callback 之前校验，异常类型从 Parse 的
        // InvalidOperationException 变成 ValidationException（与上游 static Config 同形）。
        var error = await Assert.ThrowsAsync<ValidationException>(
            () => stack.Ctx.Plugin(AgentLoop.Plugin, bad).AwaitAsync());
        Assert.StartsWith("invalid config:", error.Message, StringComparison.Ordinal);
        Assert.Contains("expected string length >= 1", error.Message, StringComparison.Ordinal);
        Assert.Null(Loaded(stack.Ctx));

        var unloaded = Assert.Throws<InvalidOperationException>(() => FromLoaded(stack));
        Assert.Equal(
            "agent-loop config has not been loaded; load AgentLoop.Plugin first",
            unloaded.Message);

        // 正对照：同一份世界里合法配置能装载，并把规范化结果提供出来。
        await stack.Ctx.Plugin(AgentLoop.Plugin, Raw()).AwaitAsync();
        Assert.NotNull(Loaded(stack.Ctx));
    }

    /// <summary>缺省与显式两档各自跑完，逐位钉进 <see cref="AgentLoop.Config"/>。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：只判缺省档时，「装载层一律写 10」也全绿；
    /// 只判显式档时，「装载层根本没调 Parse」也可能碰巧全绿。
    /// </remarks>
    [Fact]
    public async Task TheLoadedParallelCountReachesTheConstructorInBothShapes()
    {
        var actual = new List<int>();
        foreach (var (raw, expectedAgents) in new (IDictionary<string, object?> Raw, int)[]
        {
            (Raw(), 0),
            (Raw(maxParallel: 4L), 0),
        })
        {
            var stack = await StartAsync();
            await stack.Ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync();

            var provided = Loaded(stack.Ctx);
            Assert.NotNull(provided);
            var loop = LoadedFactory(stack);
            actual.Add(loop.Config.MaxParallelToolCalls);
            Assert.Equal(expectedAgents, loop.Config.Agents.Count);
        }

        Assert.Equal(new[] { 10, 4 }, actual.ToArray());
    }

    /// <summary>装载后的 agents 逐位保真；空表档是不写键的正对照。</summary>
    /// <remarks>
    /// 两档逐位对比，且两条记录分别钉 <c>ConfigId</c> 与 <c>SessionId</c>；
    /// 只判条数时，「把两条合成一条」或「丢掉身份」都能全绿。
    /// </remarks>
    [Fact]
    public async Task LoadedAgentsKeepTheirIdentitiesAndOrder()
    {
        var two = await StartAsync();
        await two.Ctx.Plugin(AgentLoop.Plugin, Raw(agents: new List<object?>
        {
            Agent("main", "sess-main"),
            Agent("other"),
        })).AwaitAsync();

        var loaded = Assert.IsType<AgentLoopConfig>(Loaded(two.Ctx));
        Assert.Equal(2, loaded.Agents.Count);
        Assert.Equal("main", loaded.Agents[0].ConfigId);
        Assert.Equal(new SessionId("sess-main"), loaded.Agents[0].SessionId);
        Assert.Equal("other", loaded.Agents[1].ConfigId);
        Assert.Null(loaded.Agents[1].SessionId);

        // 正对照：没写 agents 时落到空列表，不是 null、也不是上一条的残留。
        var none = await StartAsync();
        await none.Ctx.Plugin(AgentLoop.Plugin, Raw()).AwaitAsync();
        var empty = Assert.IsType<AgentLoopConfig>(Loaded(none.Ctx));
        Assert.Empty(empty.Agents);
    }

    /// <summary>旧构造仍收显式配置、不读装载服务；新重载在没装载时必须抛。</summary>
    /// <remarks>
    /// <b>两条路要分别钉住</b>：只判新重载时，「把校验偷偷塞进旧构造」也全绿；
    /// 只判旧构造时，「新重载退化成默认配置」也全绿。
    /// </remarks>
    [Fact]
    public async Task TheLegacyConstructorKeepsItsExplicitConfigAndTheNewOverloadRequiresALoad()
    {
        var stack = await StartAsync();

        var legacy = new AgentLoop(
            stack.Ctx,
            new AgentLoopConfig { MaxParallelToolCalls = 7 },
            stack.Sessions,
            stack.Agents,
            stack.Projections,
            stack.Llm,
            stack.Prompt);
        Assert.Equal(7, legacy.Config.MaxParallelToolCalls);
        Assert.Null(Loaded(stack.Ctx));

        var unloaded = Assert.Throws<InvalidOperationException>(() => FromLoaded(stack));
        Assert.Equal(
            "agent-loop config has not been loaded; load AgentLoop.Plugin first",
            unloaded.Message);

        // 成功路径正对照：装载之后同一条重载就能用。
        // ⚠️ 实测：同一个 Context 里 AgentRegistry.SetFactory 只允许一个工厂
        // （"an agent factory is already registered"），所以这一档另起一个世界，
        // 不把「重复注册」和「装载没生效」混成一个结论。
        var reloaded = await StartAsync();
        await reloaded.Ctx.Plugin(AgentLoop.Plugin, Raw(maxParallel: 3L)).AwaitAsync();
        Assert.Equal(3, LoadedFactory(reloaded).Config.MaxParallelToolCalls);
    }
}
