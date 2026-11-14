namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 代理工厂：把"会话 ＋ 作用域 ＋ 驱动器"装成一条可发布的生命周期（上游 <c>AgentLoop</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的唯一理由是"生命周期要有个共用的终点"。</b> 一个活代理的拆除动作在它
/// 出现在任何注册表里之前就已经存在（构造期间卸载要能回滚），所以"遍历注册表"拆不干净。
/// 这个类把三件事收在一处：造会话、造驱动器、造<b>一个</b>记忆化的反向拆除。
/// </para>
/// <para>
/// <b>发布是两次公告，不是一次。</b> 会话与代理各有自己的注册表，两个都要先 <c>Enter</c>
/// 再 <c>Announce</c>；公告是串行的，而且中间要重新验活（一个监听器可能在上一条公告里
/// 把工厂拆了）。上游在这条路上写了三个 <c>assertLive()</c>，本仓逐字照抄位置。
/// </para>
/// <para>
/// <b>本仓的"卸载"是 <see cref="DisposeAsync"/>，不是 fiber 卸载（<c>C358</c>）。</b>
/// 上游这是插件类：`AgentLoop` 的 fiber 一卸载，它注册的那些 effect 按逆序拆掉、最后
/// 落进 <c>ownership.dispose()</c>。本仓没有"服务即插件"那层（服务是被 <c>Plugin</c>
/// 显式装进来的普通对象），所以卸载点显式化成一个方法。**顺序照抄上游的逆序**：
/// 先撤工厂槽，再拆账（投影的撤销已经包在账的后面）。
/// </para>
/// <para>
/// <b>配置驱动的启动就在构造函数里，而且是同步发起的。</b> 上游构造函数最后那段
/// <c>for (const { id, sessionId, cwd, resumeSessionId, ... } of this.config.agents)</c>
/// 逐条起工作：没有 <c>resumeSessionId</c> 的走"创建或按精确身份恢复"，有的走
/// <b>延后恢复</b>（挂一个 <c>ctx.inject(['sessionPersistence'], …)</c> 的 effect，
/// 等持久化后端出现再恢复）。两条路都是 fire-and-forget——启动不许把构造拖住，
/// 失败经 <see cref="ConfiguredStartupFailureReporter"/> 咽下去（§239）。
/// </para>
/// </remarks>
/// <seealso cref="PreparedAgent"/>
public sealed class AgentLoop : AgentFactory, IAsyncDisposable
{
    /// <summary><see cref="Plugin"/> 装载后提供的规范化配置服务名。</summary>
    public const string ConfigServiceName = "agentLoopConfig";

    /// <summary><see cref="FactoryPlugin"/> 装配完成后提供的工厂服务名（上游 <c>super(ctx, 'agentLoop')</c>）。</summary>
    public const string ServiceName = "agentLoop";

    /// <summary>装载入口：把原始配置过 <see cref="AgentLoopConfigSchema.Parse"/> 后提供成服务。</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ **§369 / <c>C264</c>**：先例是 <c>SandboxPolicyService.Plugin</c>，但**不能照抄把
    /// <c>Node</c> 挂给内核**。临时探针从 <c>ctx.Plugin(...)</c> 真入口实测：
    /// <c>Fiber.ResolveConfig</c> 会把 <c>.Volatile()</c> 字段包成 <c>VolatileRef</c> 再交给
    /// callback，<c>Parse</c> 二次校验必然报 <c>expected number but got [object Object]</c>；
    /// 而坏配置又会在 callback 之前被内核的 <c>ValidationException</c> 拦下，
    /// 「装载期由 schema 拒绝」与「规范化后交进构造」变成两条互不相干的路径。
    /// </para>
    /// <para>
    /// 所以这里把校验＋规范化<b>整趟</b>交给 <c>Parse</c>：
    /// <c>ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync()</c> 就是上游
    /// <c>static Config</c> 装载期那一步，坏配置在那里抛 <c>invalid config: …</c>，
    /// 好配置才 <c>Provide</c> 成 <see cref="ConfigServiceName"/>，由新构造重载读走。
    /// 上游 <c>static inject</c> 的六个服务是给构造函数解析依赖用的；本入口只装载配置，
    /// 依赖仍由调用方显式交进 <see cref="AgentLoop"/>，因此不声明 inject。
    /// ⚠️ **§419 时效标注**：上面「因此不声明 inject」说的是**本入口自己**的形状，
    /// 按 §337 逐字保留作历史；§419 另开 <see cref="FactoryPlugin"/> 声明六个 inject、
    /// 从 ctx 读依赖装工厂。这一份 <see cref="Plugin"/> 仍是零 inject 的配置装载入口，
    /// §369 四条真入口判据逐字未改。
    /// </para>
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            ctx.Provide(ConfigServiceName, AgentLoopConfigSchema.Parse(config));
            return Effect.None.Instance;
        },
        "agent-loop");

    /// <summary>
    /// 工厂装配入口：声明上游 <c>static inject</c> 的六个服务，等它们全部就绪后从上下文读出依赖、
    /// 造出 <see cref="AgentLoop"/> 并注册成 <see cref="ServiceName"/> 服务（§419 / <c>C264</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>裁决者</b>：上游 <c>packages/core/agent-loop/src/index.ts:342</c> 逐字写着
    /// <c>static inject = ['agents','sessions','llm','tools','systemPrompt','sessionProjections']</c>，
    /// <c>constructor(ctx, config)</c> 里 <c>super(ctx, 'agentLoop')</c> 把实例注册成服务。
    /// 本仓六个 <c>ServiceName</c> 常量与上游数组<b>逐字一致且同序</b>；这里按同一份依赖表
    /// 把它们交给 <c>Dsh.Cordis</c> 解析：缺席的任何一个都会让 fiber 停在 PENDING，
    /// callback 根本不跑。
    /// </para>
    /// <para>
    /// <b>为什么是第二个入口，而不是给 <see cref="Plugin"/> 加 inject。</b>
    /// <see cref="Plugin"/> 是 §369 的「配置装载」半边：它把原始配置过
    /// <see cref="AgentLoopConfigSchema.Parse"/> 后提供成 <see cref="ConfigServiceName"/>，
    /// 四条既有真入口判据直接走它，且那些夹具里<b>没有</b> <c>tools</c> 服务。
    /// 给那一份声明加 inject 会让四条判据一起挂住，却带不来任何新的可观察后果。
    /// 这里另开一个入口，于是「先装载配置、再等六服务装工厂」两步各自可钉；
    /// 与上游「一个插件同时带 <c>Config</c> 与 <c>inject</c>、<c>ctx.plugin(AgentLoop, config)</c>
    /// 一步装好」的<b>两步 vs 一步</b>形状差按实测留在 <c>C264</c>，不冒充等价物。
    /// </para>
    /// <para>
    /// <b>依赖从 ctx 读，不改 29 处 <c>new AgentLoop(...)</c> 调用点。</b>
    /// 五个构造依赖按服务名严格取一次；<c>tools</c> 只作就绪闸门——上游也是把它交给
    /// 驱动器链（<c>tool-calls.ts</c> 的 <c>ctx.tools</c>）消费，不是构造函数参数；
    /// 本仓 <c>Dsh.AgentLoop</c> 对 <c>tools</c> 零消费，按 §356 不硬造一个假读取。
    /// 配置不在 inject 里：没装载时即使六服务齐备也要 <b>fail-loud</b>，
    /// 而不是悄悄用一份默认配置继续装。
    /// </para>
    /// <para>
    /// <b>寿命跟着插件 fiber。</b> <c>ctx.Provide</c> 与构造里的两处 <c>ctx.Effect</c> 都挂在
    /// 本插件的子上下文上；返回的 disposer 在卸载时拆掉工厂（撤工厂槽、拆账、撤投影）。
    /// </para>
    /// </remarks>
    public static readonly Plugin FactoryPlugin = new(
        static (ctx, _) =>
        {
            var config = ctx.Get<AgentLoopConfig>(ConfigServiceName, strict: false)
                ?? throw new InvalidOperationException(
                    "agent-loop config has not been loaded; load AgentLoop.Plugin first");
            var sessions = ctx.Get<SessionStore>(SessionStore.ServiceName)
                ?? throw new InvalidOperationException("agent-loop requires the sessions service");
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
                ?? throw new InvalidOperationException("agent-loop requires the agents service");
            var projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
                ?? throw new InvalidOperationException("agent-loop requires the sessionProjections service");
            var llm = ctx.Get<ILlmCallSource>(LlmRuntime.ServiceName)
                ?? throw new InvalidOperationException("agent-loop requires the llm service");
            var systemPrompt = ctx.Get<PromptService>(PromptService.ServiceName)
                ?? throw new InvalidOperationException("agent-loop requires the systemPrompt service");

            var loop = new AgentLoop(ctx, config, sessions, agents, projections, llm, systemPrompt);
            ctx.Provide(ServiceName, loop);
            return new Effect.Disposer(() => loop.DisposeAsync());
        },
        ServiceName,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [AgentRegistry.ServiceName] = null,
            [SessionStore.ServiceName] = null,
            [LlmRuntime.ServiceName] = null,
            [ToolRuntime.ServiceName] = null,
            [PromptService.ServiceName] = null,
            [SessionProjectionRegistry.ServiceName] = null,
        });

    private readonly Context _ctx;
    private readonly SessionStore _sessions;
    private readonly AgentRegistry _agents;
    private readonly SessionProjectionRegistry _projections;
    private readonly ILlmCallSource _llm;
    private readonly PromptService _systemPrompt;
    private readonly FactoryOwnership _ownership;
    private readonly AgentLoopConfig _config;
    private readonly IEffectHandle _transactions;
    private readonly IEffectHandle _factorySlot;

    /// <summary>配置启动失败的上报器（§185 的类，§239 的调用点）。</summary>
    private readonly ConfiguredStartupFailureReporter _startupReporter;

    /// <summary>每条"延后恢复"配置项挂下的 effect（撤 fiber 用，按注册序倒着拆）。</summary>
    private readonly List<IEffectHandle> _resumeEffects = [];

    /// <summary>用 <see cref="Plugin"/> 装载并校验过的配置装一个工厂。</summary>
    /// <param name="ctx">工厂自己的上下文；已装载的配置从这里读。</param>
    /// <param name="sessions">会话存储。</param>
    /// <param name="agents">代理注册表。</param>
    /// <param name="projections">投影注册表。</param>
    /// <param name="llm">模型服务那扇门。</param>
    /// <param name="systemPrompt">提示词装配器。</param>
    /// <exception cref="InvalidOperationException">还没装载配置。</exception>
    /// <remarks>
    /// ⚠️ **§369 / <c>C264</c>**：这条重载是「加载时先过 schema 再进构造函数」的接缝。
    /// 旧构造（下面那个）仍直接收一份已规范化的 <see cref="AgentLoopConfig"/>，
    /// 逐字不动——判据要能分别钉住两条路，不能把校验悄悄塞进旧构造里。
    /// </remarks>
    public AgentLoop(
        Context ctx,
        SessionStore sessions,
        AgentRegistry agents,
        SessionProjectionRegistry projections,
        ILlmCallSource llm,
        PromptService systemPrompt)
        : this(ctx, LoadedConfig(ctx), sessions, agents, projections, llm, systemPrompt)
    {
    }

    private static AgentLoopConfig LoadedConfig(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Get<AgentLoopConfig>(ConfigServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "agent-loop config has not been loaded; load AgentLoop.Plugin first");
    }

    /// <summary>装一个工厂。</summary>
    /// <param name="ctx">工厂自己的上下文；注册与生命周期都挂在它的 fiber 上。</param>
    /// <param name="config">已经解析并校验过的循环配置。</param>
    /// <param name="sessions">会话存储。</param>
    /// <param name="agents">代理注册表。</param>
    /// <param name="projections">投影注册表。</param>
    /// <param name="llm">模型服务那扇门（交给每一个驱动器）。</param>
    /// <param name="systemPrompt">提示词装配器（交给每一个驱动器，并挂两条变量）。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>依赖是显式交进来的，不是从上下文里取的。</b> 上游写的是 <c>static inject = [...]</c>，
    /// 由 Cordis 在装载时解析；本仓这层装载管线还停在 <c>C264</c>（<c>AgentLoopConfigSchema.Parse</c>
    /// 没有调用方），所以照 <see cref="ReactLoopAgent"/> 的先例把服务作为参数。
    /// ⚠️ **§369 时效标注**：上面「<c>Parse</c> 没有调用方」是 §239 时点的快照，按 §337 保留作历史。
    /// §369 已由 <see cref="Plugin"/> 把 <c>Parse</c> 接进装载路径，并给出从已装载配置构造的重载；
    /// 但「依赖显式交进来、不是从上下文里取」仍是本仓构造的形状（上游 <c>static inject</c>
    /// 那整套 <c>ctx.plugin(AgentLoop, config)</c> 工厂装载没有落地），<c>C264</c> 因此保持 <c>gap</c>。
    /// ⚠️ **§419 时效标注**：上面「工厂装载没有落地／<c>C264</c> 保持 <c>gap</c>」是
    /// §369–§418 的时点快照，按 §337 逐字保留；§419 已落 <see cref="FactoryPlugin"/>
    /// （六个 inject ＋ 从 ctx 读依赖装工厂），<c>C264</c> 随之改记 <c>accepted</c>，
    /// 「两步 vs 一步」的剩余形状差逐字写在差异账里。但**这个构造函数本身**仍收显式依赖，
    /// 没有改成从 ctx 读——29 处 <c>new AgentLoop(...)</c> 调用点一字未动。
    /// 上游那个 <c>runtime: { ctx }</c> 的"普通持有者"在这一版**不需要**：
    /// 它的用途是躲开 Cordis 把 <c>this.ctx</c> 按调用方重新绑定，而本仓的服务就是它自己的对象
    /// （<c>C247</c> 同一条理由）。
    /// </para>
    /// <para>
    /// <b>配置在<b>所有</b>校验通过之后才登记效果。</b> 上游注释点了这句：
    /// 一个被拒的构造函数不该留下投影单元。照抄——<see cref="AgentLoopAdmission.ValidateConfiguredAgents"/>
    /// 在建账之前跑。
    /// </para>
    /// <para>
    /// <b>投影的撤销顺序是"账先拆、投影后撤"，靠的是组内逆序。</b> 上游把三件事 yield 进
    /// <b>同一个</b> effect：先 <c>yield unregisterTurnBoundary</c>、再 <c>yield unregisterInbox</c>、
    /// 最后 <c>yield () =&gt; ownership.dispose().finally(() =&gt; { unregisterInbox(); unregisterTurnBoundary() })</c>。
    /// 组内逆序 ⇒ 那个合并项<b>先</b>跑（账拆完，活代理都收干了），然后才是两次撤销。
    /// 写成"先撤投影、再拆账"会让活代理的收干过程读不到投影——而收干恰恰要读它。
    /// </para>
    /// </remarks>
    public AgentLoop(
        Context ctx,
        AgentLoopConfig config,
        SessionStore sessions,
        AgentRegistry agents,
        SessionProjectionRegistry projections,
        ILlmCallSource llm,
        PromptService systemPrompt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(projections);
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentNullException.ThrowIfNull(systemPrompt);

        _ctx = ctx;
        _sessions = sessions;
        _agents = agents;
        _projections = projections;
        _llm = llm;
        _systemPrompt = systemPrompt;

        _config = new AgentLoopConfig
        {
            Agents = AgentLoopAdmission.ApplyLauncherIdentities(
                config.Agents,
                ctx.Get<IReadOnlyDictionary<string, LauncherAgentIdentity>>(
                    AgentLoopAdmission.ConfiguredAgentIdentitiesKey,
                    strict: false)),
            MaxParallelToolCalls = config.MaxParallelToolCalls,
        };
        AgentLoopAdmission.ValidateConfiguredAgents(_config.Agents);

        _ownership = new FactoryOwnership(ctx.Fiber);

        _transactions = ctx.Effect(
            () =>
            {
                var unregisterTurnBoundary = _projections.Register(TurnBoundaryProjectionUnit.Instance);
                var unregisterInbox = _projections.Register(InboxProjectionUnit.Instance);
                return new Effect.Disposers(
                [
                    () =>
                    {
                        unregisterTurnBoundary();
                        return ValueTask.CompletedTask;
                    },
                    () =>
                    {
                        unregisterInbox();
                        return ValueTask.CompletedTask;
                    },
                    () => new ValueTask(DisposeOwnershipAsync(unregisterInbox, unregisterTurnBoundary)),
                ]);
            },
            "agentLoop.transactions()");

        _factorySlot = ctx.Effect(
            () =>
            {
                var slot = _agents.SetFactory(this);
                return new Effect.Disposer(() => slot.DisposeAsync());
            },
            "agentLoop.setFactory()");

        // 上游这两行**没有** yield：它们挂在提示词服务自己的 fiber 上，不由工厂撤下。
        // 本仓 `Variable` 的缺省调用方也是那个服务，于是寿命同样跟着它（C359）。
        _ = _systemPrompt.Variable("provider", static context => (context.Agent as IAgent)?.Options.Provider);
        _ = _systemPrompt.Variable("model", static context => (context.Agent as IAgent)?.Options.Model);

        // ⚠️ 上游把这段写在构造函数里，**在**三处 effect 之后：于是 fiber 卸载时
        // resume 那几条 effect 先拆、再撤工厂槽、最后拆账（组内逆序）。
        // 本仓没有 fiber 卸载，顺序由 DisposeAsync 显式照抄（C358）。
        _startupReporter = new ConfiguredStartupFailureReporter(ctx, _ownership);
        StartConfiguredAgents();
    }

    /// <summary>工厂自己产出的、已经发布出去的配置（判据与内省用）。</summary>
    public AgentLoopConfig Config => _config;

    /// <summary>装工厂时拿到的那个上下文（判据与内省用）。</summary>
    public Context Context => _ctx;

    /// <summary>在调用方给的会话 id 上创建一条代理（上游 <c>AgentLoop.create</c>）。</summary>
    /// <param name="id">会话与代理共用的身份。</param>
    /// <param name="options">这一条代理的循环选项。</param>
    /// <param name="meta">新会话的工作区元数据。</param>
    /// <returns>发布完成之后的活代理。</returns>
    /// <remarks>
    /// <para>
    /// <b>它是同步配置启动的那条路，不是给消费者的 API。</b> 消费者走
    /// <see cref="CreateAgentAsync"/>（它多出装配回调与只用于创建期的信号）。
    /// 上游注释把两条的分工写清了：这一条由构造函数驱动，所以身份是**铸造**出来的，
    /// 不存在"同 id 撞车"那件事。
    /// </para>
    /// <para>
    /// <b>这里的 <c>using</c> 是准备期的全部。</b> 会话由 <see cref="SessionStore.Prepare"/>
    /// 造出来但**不进**注册表；<see cref="SessionPreparation"/> 在发布提交点之后释放，
    /// 失败时在离开方法时释放——两条路都不会留下半个条目（判据
    /// <c>CreateLeavesNoLifecycleStateWhenSessionPreparationFails</c>）。
    /// </para>
    /// </remarks>
    public async Task<IAgent> CreateAsync(
        SessionId id,
        AgentOptions? options = null,
        SessionCreationMeta? meta = null)
    {
        using var preparation = SessionPreparation.Create(
            _sessions.Prepare(null, id, new CreateSessionOptions { Meta = meta }));

        var stored = await CreateStoredSessionAsync(preparation.Session, signal: null).ConfigureAwait(false);

        PreparedAgent prepared;
        try
        {
            prepared = Prepare(_ctx, id, options ?? new AgentOptions(), preparation.Session, null, stored?.Handle, null);
        }
        catch (Exception)
        {
            await CloseQuietlyAsync(stored).ConfigureAwait(false);
            throw;
        }

        return (await InitializeAgentAsync(
            prepared,
            async () =>
            {
                await AppendUnstoredSuffixAsync(stored, preparation.Session).ConfigureAwait(false);
                return await prepared.Publish(SessionStartSource.Startup).ConfigureAwait(false);
            }).ConfigureAwait(false)).Agent;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>会话由工厂造，身份由调用方给。</b> 上游注释：调用方提供注册表与日志共用的那个
    /// 活身份（例如 ACP 生成的一个），工厂在它下面造会话与代理。
    /// </remarks>
    public async Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(options);

        var preparation = SessionPreparation.Create(_sessions.Prepare(
            null,
            options.SessionId,
            new CreateSessionOptions
            {
                Seed = options.Seed,
                Meta = options.Meta,
                InheritedEventCount = options.InheritedEventCount,
            }));

        // ⚠️ 续体先记进账、再等它：`trackWrapper` 收的是"公开 create/resume 的续体"，
        // 工厂拆解时**等**它结算。写成"等完再记"会让一次正在飞的创建在拆解时看不见。
        var published = CreateAgentCoreAsync(ownerCtx, options, preparation);
        _ownership.TrackWrapper(published);

        return await published.ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">还没有装载会话持久化后端。</exception>
    /// <remarks>
    /// <b>"没有后端"是一句可以直接读的话，不是空引用。</b> 上游那句话逐字是
    /// <c>cannot resume: session persistence is not configured (load a dsh-session-persistence backend)</c>，
    /// 判据比的就是它——因为"恢复不了"最常见的现场原因就是"忘了装后端"。
    /// </remarks>
    public Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(options);

        var persistence = Persistence()
            ?? throw new InvalidOperationException(
                "cannot resume: session persistence is not configured (load a dsh-session-persistence backend)");

        return ResumeWithAsync(ownerCtx, persistence, options);
    }

    /// <summary>拆掉这个工厂：先撤工厂槽，再拆账（账里包含投影的撤销与每一个活代理）。</summary>
    /// <returns>拆完。</returns>
    /// <exception cref="AgentLoopAggregateException">两条以上失败。</exception>
    /// <remarks>
    /// <b>顺序就是上游的组内逆序。</b> 上游注册了三个 effect（transactions、setFactory、两条变量），
    /// 再加上每条"延后恢复"配置项各一个 <c>agentLoop.resume(&lt;id&gt;)</c>；fiber 卸载时按逆序拆，
    /// 而 <c>transactions</c> 自己的三个条目也是逆序——合起来是"先撤 resume 那几条、
    /// 再撤工厂槽、再拆账、账拆完再撤两个投影"。
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        // 先拆"延后恢复"那几条（条目自身倒序）：它们各持一个 inject 子 fiber，
        // 而那个子 fiber 里的恢复一旦在拆解之后才开始发布，就会往一个已经关掉的世界里装。
        for (var index = _resumeEffects.Count - 1; index >= 0; index--)
        {
            await _resumeEffects[index].DisposeAsync().ConfigureAwait(false);
        }

        await _factorySlot.DisposeAsync().ConfigureAwait(false);
        await _transactions.DisposeAsync().ConfigureAwait(false);
    }

    // ── 配置驱动的启动（上游构造函数末尾那段 for 循环，§239） ──────────────────

    /// <summary>逐条发起配置里的声明式代理（上游构造函数末尾的 <c>for (… of this.config.agents)</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>两条路，分岔只看 <c>resumeSessionId</c>。</b> 没有它（或它是空串）走"创建或按精确身份恢复"：
    /// 这是一条**立刻**开始的工作，登记进 <see cref="FactoryOwnership.TrackStartup"/>。
    /// 有它则走延后恢复：挂一个 <c>ctx.inject(['sessionPersistence'], …)</c> 的 effect，
    /// 等后端出现再恢复——上游注释说的是"deferred resume"，因为配置先于后端装载是常态。
    /// </para>
    /// <para>
    /// <b>没有 <c>sessionId</c> 时 id 是**铸造**出来的</b>（<c>${id}-session-${randomUUID()}</c>）：
    /// 一个固定 id 会让第二轮启动撞上"已经存在"，于是这条配置只能跑一次。
    /// 有 <c>sessionId</c> 时才去问后端在不在：在就"恢复或创建"，不在就纯创建。
    /// </para>
    /// <para>
    /// <b>两条路都不许把构造拖住，也不许抛。</b> 上游用 <c>.then(…, onError)</c> 与
    /// <c>.catch(…)</c> 把失败收进上报器；一个坏配置不该让整个插件装载失败。
    /// </para>
    /// </remarks>
    private void StartConfiguredAgents()
    {
        foreach (var agent in _config.Agents)
        {
            var meta = agent.Cwd is null ? null : new SessionCreationMeta { Cwd = agent.Cwd };

            if (agent.ResumeSessionId is null or { IsEmpty: true })
            {
                var configuredId = agent.SessionId
                    ?? new SessionId($"{agent.ConfigId}-session-{Guid.NewGuid():D}");

                // 上游只在**给了精确 id** 时才去看后端：没有 id 就没有"恢复"可言。
                var persistence = agent.SessionId is null
                    ? null
                    : _ctx.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false);

                _ownership.TrackStartup(persistence is null
                    ? CreateConfiguredQuietlyAsync(agent, configuredId, meta)
                    : RestoreConfiguredQuietlyAsync(_ctx, persistence, agent, configuredId, meta));
                continue;
            }

            var resumeId = agent.ResumeSessionId.Value;
            _resumeEffects.Add(_ctx.Effect(
                () =>
                {
                    var fiber = _ctx.Inject(
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            [SessionPersistence.ServiceName] = null,
                        },
                        (childCtx, _) =>
                        {
                            // 上游 `void this.resumeWith(...).catch(...)`：不等、不抛。
                            _ = ResumeConfiguredQuietlyAsync(_ctx, childCtx, agent, resumeId);
                            return Effect.None.Instance;
                        },
                        $"agentLoop.resume({agent.ConfigId})");

                    return new Effect.Disposer(() => new ValueTask(fiber.DisposeAsync()));
                },
                $"agentLoop.resume({agent.ConfigId})"));
        }
    }

    /// <summary>纯创建那条路的收口：失败上报，绝不外抛（上游 <c>create(...).then(noop, report)</c>）。</summary>
    /// <param name="agent">配置里那一条。</param>
    /// <param name="id">铸造或精确的会话身份。</param>
    /// <param name="meta">会话元数据（<c>cwd</c>）。</param>
    /// <returns>工作结束（永不失败）。</returns>
    private async Task CreateConfiguredQuietlyAsync(
        ConfiguredAgent agent,
        SessionId id,
        SessionCreationMeta? meta)
    {
        try
        {
            _ = await CreateAsync(id, agent.Options, meta).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Restore, id, error);
        }
    }

    /// <summary>"恢复或创建"那条路的收口（上游 <c>restoreOrCreateConfigured(...).catch(report)</c>）。</summary>
    /// <param name="ownerCtx">调用方上下文。</param>
    /// <param name="persistence">持久化后端。</param>
    /// <param name="agent">配置里那一条。</param>
    /// <param name="id">精确的会话身份。</param>
    /// <param name="meta">会话元数据。</param>
    /// <returns>工作结束（永不失败）。</returns>
    private async Task RestoreConfiguredQuietlyAsync(
        Context ownerCtx,
        SessionPersistence persistence,
        ConfiguredAgent agent,
        SessionId id,
        SessionCreationMeta? meta)
    {
        try
        {
            await RestoreOrCreateConfiguredAsync(ownerCtx, persistence, id, agent.Options, meta)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Restore, id, error);
        }
    }

    /// <summary>延后恢复那条路的收口（上游 <c>resumeWith(...).catch(report)</c>，动作是 <c>resume</c>）。</summary>
    /// <param name="ownerCtx">调用方上下文。</param>
    /// <param name="childCtx">inject 出来的子上下文（后端从它取）。</param>
    /// <param name="agent">配置里那一条。</param>
    /// <param name="resumeId">要恢复的持久化身份。</param>
    /// <returns>工作结束（永不失败）。</returns>
    private async Task ResumeConfiguredQuietlyAsync(
        Context ownerCtx,
        Context childCtx,
        ConfiguredAgent agent,
        SessionId resumeId)
    {
        try
        {
            // inject 保证了这条依赖在场：缺席时回调根本不会被调用（上游 `childCtx.sessionPersistence`）。
            var persistence = childCtx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            _ = await ResumeWithAsync(ownerCtx, persistence, new ResumeAgentOptions
            {
                ResumeSessionId = resumeId,
                AgentOptions = agent.Options,
            }).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Resume, resumeId, error);
        }
    }

    /// <summary>在重挂载时恢复一个已物化的精确身份，首次使用时则创建它（上游 <c>restoreOrCreateConfigured</c>）。</summary>
    /// <param name="ownerCtx">调用方上下文。</param>
    /// <param name="persistence">持久化后端。</param>
    /// <param name="sessionId">精确的会话身份。</param>
    /// <param name="agentOptions">循环选项。</param>
    /// <param name="meta">会话元数据。</param>
    /// <returns>工作结束。</returns>
    /// <exception cref="Exception">后端失败、所有权冲突或日志损坏——只有"真的没有这个会话"才回落创建。</exception>
    /// <remarks>
    /// <para>
    /// <b>先等同一个 id 的旧生命周期排空。</b> 重挂载（插件被换掉、或第二份配置）撞上的可能是
    /// 一个**正在收干**的旧条目：它已经从注册表摘掉之前，<c>enter</c> 会把它当作活得对手。
    /// 于是这里先等"两个注册表都查不到它"。
    /// </para>
    /// <para>
    /// <b>只有 <see cref="SessionPersistenceNotFoundException"/> 才回落创建。</b> 上游注释点了这句：
    /// 损坏、所有权冲突、后端故障都要**保持喧闹**——把"打不开"读成"没有"会让一次数据故障
    /// 悄悄变成一个空会话。
    /// </para>
    /// </remarks>
    private async Task RestoreOrCreateConfiguredAsync(
        Context ownerCtx,
        SessionPersistence persistence,
        SessionId sessionId,
        AgentOptions agentOptions,
        SessionCreationMeta? meta)
    {
        await WaitForDrainingConfiguredIdentityAsync(ownerCtx, sessionId).ConfigureAwait(false);
        if (!_ownership.IsActive())
        {
            return;
        }

        try
        {
            _ = await ResumeWithAsync(ownerCtx, persistence, new ResumeAgentOptions
            {
                ResumeSessionId = sessionId,
                AgentOptions = agentOptions,
            }).ConfigureAwait(false);
            return;
        }
        catch (Exception error)
        {
            if (!_ownership.IsActive())
            {
                return;
            }

            if (error is not SessionPersistenceNotFoundException)
            {
                throw;
            }
        }

        _ = await CreateAsync(sessionId, agentOptions, meta).ConfigureAwait(false);
    }

    /// <summary>等一个还在收干的同 id 生命周期把登记摘完（上游 <c>waitForDrainingConfiguredIdentity</c>）。</summary>
    /// <param name="ownerCtx">调用方上下文（监听器挂在它上面）。</param>
    /// <param name="sessionId">要等的身份。</param>
    /// <returns>两个注册表都查不到它时完成；工厂开始拆解也完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>只在"还有条目占着这个 id"时才等。</b> 一个**活得好好的**占位者不是收干，是一次冲突——
    /// 那件事交给下面的 create/resume 自己去报，等它只会永远等下去。
    /// </para>
    /// <para>
    /// <b>两个事件都要听，而且先查一次。</b> "两条都摘掉"可能发生在挂监听器**之前**
    /// （两个条目本来就是分开摘的），所以挂完立刻补查一次，否则那一次永远等不到。
    /// </para>
    /// </remarks>
    private async Task WaitForDrainingConfiguredIdentityAsync(Context ownerCtx, SessionId sessionId)
    {
        if (_agents.Get(sessionId) is null && _sessions.Get(sessionId) is null)
        {
            return;
        }

        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void CheckReleased()
        {
            if (_agents.Get(sessionId) is null && _sessions.Get(sessionId) is null)
            {
                released.TrySetResult();
            }
        }

        var disposeAgent = ownerCtx.On(AgentEventNames.Disposed, _ =>
        {
            CheckReleased();
            return null;
        });
        var disposeSession = ownerCtx.On(SessionStore.DisposedEvent, _ =>
        {
            CheckReleased();
            return null;
        });
        try
        {
            CheckReleased();
            await _ownership.WaitWhileActive(released.Task).ConfigureAwait(false);
        }
        finally
        {
            await disposeAgent.DisposeAsync().ConfigureAwait(false);
            await disposeSession.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>装一条代理的驱动器、作用域与一个记忆化的反向拆除（上游 <c>prepare</c>）。</summary>
    /// <param name="ownerCtx">结构性拥有这条生命周期的调用方上下文。</param>
    /// <param name="id">会话与代理共用的身份。</param>
    /// <param name="options">循环选项。</param>
    /// <param name="session">已准备好、未发布的会话。</param>
    /// <param name="callerSignal">只用于创建期的调用方信号。</param>
    /// <param name="handle">已经取得的写句柄（没有持久化后端时为空）。</param>
    /// <param name="parentAgent">运行时父代理。</param>
    /// <returns>未发布的一条生命周期。</returns>
    /// <exception cref="InvalidOperationException">工厂已经不活跃。</exception>
    /// <exception cref="ArgumentException">输出 token 上限不合法。</exception>
    /// <remarks>
    /// <para>
    /// <b>拆除动作先于任何资源存在。</b> 上游注释：把"停驱动器 → 收作用域 → 关句柄 → 摘登记 → 放账"
    /// 这个反向拆除<b>先</b>登记到工厂与 owner fiber 上，于是构造期间到达的一次卸载
    /// 撞到的是一个能用的拆除器，而不是一个泄漏。
    /// </para>
    /// <para>
    /// <b>停用融合三个所有者，每个带自己的原因。</b> 调用方的取消、owner fiber 的卸载、
    /// 工厂的拆解，三者各有各的理由，而 <c>assertLive()</c> 抛的是**先到的那一个**。
    /// 把三者合成一个布尔会丢掉"为什么"，而那条理由是判据（<c>rejects.toBe(reason)</c>）。
    /// </para>
    /// <para>
    /// <b>失败的收尾收集起来，不吞。</b> 注册表、作用域、账本三处都要跑到静默，
    /// 然后把失败的**那几条**抛出去，让每一个竞争的拥有者都看到同一份结果——
    /// 边跑边抛会让后面的清理不再发生（上游注释："never swallowed"）。
    /// </para>
    /// </remarks>
    private PreparedAgent Prepare(
        Context ownerCtx,
        SessionId id,
        AgentOptions options,
        Session session,
        AbortSignal? callerSignal,
        ISessionHandle? handle,
        IAgent? parentAgent)
    {
        AgentLoopAdmission.AssertAgentOptions(options);
        ownerCtx.Fiber.AssertActive();

        // 每个调用方都是从"Cordis 已经要求活工厂 fiber"的服务方法里同步走到这里的，
        // 或者在自己的等待之后重新验过所有权（resume 的装载屏障）。所以这一句是不可达的兜底。
        if (!_ownership.IsActive())
        {
            throw new InvalidOperationException("agent loop is not active");
        }

        if (callerSignal is { IsAborted: true })
        {
            throw AbortRaces.ToAbortError(callerSignal, id);
        }

        var loopCtx = _ctx;

        var abort = new AbortController();
        void OnCallerAbort() => abort.Abort(
            callerSignal!.Reason is Exception reason
                ? reason
                : new AgentCreationAbortedException(id, callerSignal.Reason));
        void OnFactoryTeardown() => abort.Abort(
            _ownership.Signal.Reason is Exception reason
                ? reason
                : new InvalidOperationException("agent loop is not active"));

        // ⚠️ 两个登记都要**留句柄**：拆除时要摘掉它们（上游的 `{ once: true }` 与显式
        // `removeEventListener` 是同一件事的两半）。只挂不摘会让一个已经拆掉的代理
        // 继续被调用方的信号引用着，而那种泄漏在判据里长得像"取消没生效"。
        var callerRegistration = callerSignal?.Token.Register(OnCallerAbort) ?? default;
        var factoryRegistration = _ownership.Signal.Token.Register(OnFactoryTeardown);

        ReactLoopAgent? machine = null;
        Action? detachSession = null;
        Action? detachAgent = null;
        Task? disposing = null;
        TaskCompletionSource? publication = null;
        var machineReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? untrack = null;
        IEffectHandle? unfollowOwner = null;
        IEffectHandle? unfollowScope = null;

        async Task TeardownAsync()
        {
            abort.Abort(new InvalidOperationException(
                _ownership.IsActive()
                    ? $"agent \"{id}\" lifecycle disposed"
                    : "agent loop is not active"));
            callerRegistration.Dispose();
            factoryRegistration.Dispose();

            // 收尾失败要收集、不能吞：注册表、作用域、账本三处都要跑到静默，
            // 然后由 CollectedFailures 决定抛一条还是聚合。
            var failures = new List<Exception>();
            try
            {
                // 创建期的监听器通过它们的等待把这个会话与作用域**留着**。
                if (publication is not null)
                {
                    await publication.Task.ConfigureAwait(false);
                }

                // 拆解**就是**一次 disposed 原因的取消，后面跟着静默。此后送进来的新活儿
                // 是发送方的 bug：注册表马上就要丢掉这个代理，不该还有人握着它。
                if (machine is null)
                {
                    await machineReady.Task.ConfigureAwait(false);
                }

                if (machine is not null)
                {
                    machine.Cancel(new DisposedAgentCancel());
                    await machine.WhenIdleAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }

            try
            {
                if (machine is not null)
                {
                    await machine.Scope.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }

            // 关句柄会把已经路由进它的那些事件排干。后端的直播监听器必须挂到驱动器
            // 停机之后才能收到全部收尾事件。最后一次排干失败**留在这里**，不是记一条警告。
            try
            {
                if (handle is not null)
                {
                    await handle.CloseAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }

            try
            {
                detachAgent?.Invoke();
                detachSession?.Invoke();
            }
            finally
            {
                untrack?.Invoke();
            }

            CollectedFailures.Throw(failures, $"agent \"{id}\" disposal failed");
        }

        Task Teardown() => disposing ??= TeardownAsync();

        async Task DisposeLifecycleAsync()
        {
            try
            {
                await Teardown().ConfigureAwait(false);
            }
            finally
            {
                // 两个"不再跟随"的登记要**一起**摘：owner 卸载与作用域收养是两条边，
                // 先摘一条再等另一条会让"这个作用域还挂在工厂 fiber 上"与
                // "这个代理已经从账上删了"同时成立。
                if (unfollowOwner is not null)
                {
                    await unfollowOwner.DisposeAsync().ConfigureAwait(false);
                }

                if (unfollowScope is not null)
                {
                    await unfollowScope.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        untrack = _ownership.Track(DisposeLifecycleAsync);

        try
        {
            unfollowOwner = ownerCtx.Effect(
                () =>
                {
                    var created = machine = new ReactLoopAgent(
                        loopCtx,
                        id,
                        options,
                        session,
                        _projections,
                        _config,
                        _llm,
                        _systemPrompt);
                    machineReady.TrySetResult();

                    // 在**原** fiber 上收养这个作用域，它就不可能比 teardown 先卸载。
                    // 已经处在卸载中的循环自己拥有那个临时作用域。
                    if (!InactiveFiberStates.Contains(loopCtx.Fiber.State))
                    {
                        unfollowScope = loopCtx.Effect(
                            () => new Effect.Disposers(
                            [
                                created.Scope.RawDispose,
                                () => new ValueTask(Teardown()),
                            ]),
                            $"agentLoop.scope({id})");
                    }

                    return new Effect.Disposer(() => new ValueTask(AbortSetupAsync()));

                    async Task AbortSetupAsync()
                    {
                        abort.Abort(new InvalidOperationException(
                            $"agent \"{id}\" setup aborted: owner disposed during setup"));
                        try
                        {
                            await Teardown().ConfigureAwait(false);
                        }
                        finally
                        {
                            if (unfollowScope is not null)
                            {
                                await unfollowScope.DisposeAsync().ConfigureAwait(false);
                            }
                        }
                    }
                },
                $"agentLoop.lifecycle({id})");
        }
        catch (Exception)
        {
            machineReady.TrySetResult();
            untrack();
            callerRegistration.Dispose();
            factoryRegistration.Dispose();
            throw;
        }

        void AssertLive()
        {
            if (!abort.Signal.IsAborted)
            {
                return;
            }

            // 每一个融合进来的中止源都带一个 Error 原因：onCallerAbort 与 raceAbort 会把
            // 非异常的调用方原因包一层，工厂与生命周期这两个所有者中止时构造的就是 Error。
            throw abort.Signal.Reason as Exception
                ?? new InvalidOperationException(abort.Signal.Reason?.ToString() ?? "agent setup aborted");
        }

        try
        {
            if (machine is null)
            {
                throw new InvalidOperationException($"agent \"{id}\" lifecycle did not construct its driver");
            }

            var agent = machine;
            AssertLive();

            return new PreparedAgent
            {
                Agent = agent,
                Signal = abort.Signal,
                Publish = async source =>
                {
                    publication = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        AssertLive();
                        // `agent.ctx.sessions.enter(session)`：把代理作用域递给存储，
                        // 让会话公告与代理公告按同一个键路由（§378 / C361 对称化）。
                        detachSession = _sessions.Enter(session, agent.Ctx);

                        // 挂载中的后端按会话 id 把已公告的直播事件路由进活写句柄；
                        // 循环只拥有那个句柄本身。
                        detachAgent = _agents.Enter(agent, parentAgent);
                        _sessions.Announce(session);
                        AssertLive();
                        await _agents.AnnounceAsync(agent, source, abort.Signal.Token).ConfigureAwait(false);
                        AssertLive();
                        return new AgentHandle(agent, DisposeLifecycleAsync);
                    }
                    finally
                    {
                        publication.TrySetResult();
                        publication = null;
                    }
                },
                Dispose = DisposeLifecycleAsync,
            };
        }
        catch (Exception)
        {
            machineReady.TrySetResult();

            // 回滚吞掉拆除的拒绝：装配失败才是主因。
            _ = DisposeLifecycleAsync().ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>把一次公开创建的续体跑到发布为止（上游 <c>createAgent</c> 的匿名续体）。</summary>
    /// <param name="ownerCtx">调用方上下文。</param>
    /// <param name="options">创建选项。</param>
    /// <param name="preparation">已准备好的会话。</param>
    /// <returns>发布之后的句柄。</returns>
    private async Task<AgentHandle> CreateAgentCoreAsync(
        Context ownerCtx,
        CreateAgentOptions options,
        SessionPreparation preparation)
    {
        StoredSession? stored;
        try
        {
            // raceAbortCall 把"事先已经中止"与"创建中途中止"归一，
            // 并且关掉一个**在中止之后才**开出来的句柄。
            stored = options.Signal is null
                ? await CreateStoredSessionAsync(preparation.Session, signal: null).ConfigureAwait(false)
                : await AbortRaces.CallAsync(
                    () => CreateStoredSessionAsync(preparation.Session, options.Signal),
                    options.Signal,
                    options.SessionId,
                    abandoned => _ = CloseQuietlyAsync(abandoned)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            preparation.Dispose();
            throw;
        }

        return await SetupAndPublishAsync(
            ownerCtx,
            options.SessionId,
            preparation,
            options.AgentOptions ?? new AgentOptions(),
            options.Setup,
            options.Signal,
            SessionStartSource.Startup,
            stored,
            options.ParentAgent).ConfigureAwait(false);
    }

    /// <summary>围着一个已经取得的会话装一条代理，跑装配，然后发布它。</summary>
    /// <param name="ownerCtx">调用方上下文。</param>
    /// <param name="id">会话与代理共用的身份。</param>
    /// <param name="preparation">已准备好的会话（本方法接管它的释放）。</param>
    /// <param name="agentOptions">循环选项。</param>
    /// <param name="setup">可选的装配回调。</param>
    /// <param name="signal">只用于创建期的信号。</param>
    /// <param name="source">公告里带进去的起点。</param>
    /// <param name="stored">已经取得的写句柄。</param>
    /// <param name="parentAgent">运行时父代理。</param>
    /// <returns>发布之后的句柄。</returns>
    /// <remarks>
    /// <b>装配在发布<b>之前</b>，而且提交点就钉在那一格。</b> 于是订阅者永远看不到
    /// "配了一半的世界"：作用域里的工具、提示词分区、变量、监听器、等待过的子插件
    /// 全都已经存在，才轮到 <c>session/created</c> 与 <c>agent/created</c>。
    /// </remarks>
    private async Task<AgentHandle> SetupAndPublishAsync(
        Context ownerCtx,
        SessionId id,
        SessionPreparation preparation,
        AgentOptions agentOptions,
        AgentSetup? setup,
        AbortSignal? signal,
        SessionStartSource source,
        StoredSession? stored,
        IAgent? parentAgent)
    {
        using var owned = preparation;
        var session = owned.Session;

        PreparedAgent prepared;
        try
        {
            prepared = Prepare(ownerCtx, id, agentOptions, session, signal, stored?.Handle, parentAgent);
        }
        catch (Exception)
        {
            await CloseQuietlyAsync(stored).ConfigureAwait(false);
            throw;
        }

        return await InitializeAgentAsync(
            prepared,
            async () =>
            {
                var setupCommit = setup is null
                    ? null
                    : await AbortRaces.RaceAsync(setup(prepared.Agent.Ctx, prepared.Agent), prepared.Signal, id)
                        .ConfigureAwait(false);
                setupCommit?.Commit();
                await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);
                return await prepared.Publish(source).ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    /// <summary>在一个维护相位里跑装配与发布，任何失败都回滚（上游 <c>initializeAgent</c>）。</summary>
    /// <param name="prepared">未发布的生命周期。</param>
    /// <param name="initialize">装配 ＋ 发布。</param>
    /// <returns>发布之后的句柄。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么在维护相位里跑。</b> 发布之前发出去的任何活动都要能被"还没开始"挡住；
    /// 维护相位就是那个"认领了相位但公开状态仍是 idle"的窗口——创建监听器在它里面
    /// 排进来的输入会留在队列里等它结算，而不是抢在发布之前跑起来。
    /// </para>
    /// <para>
    /// <b>失败时先取消（保留收件箱），再抛。</b> 上游注释：拆除负责收件箱的清理，
    /// 而它可能已经把自己的投影摘掉了——所以这里那次取消带 <c>keepInbox: true</c>。
    /// </para>
    /// </remarks>
    private async Task<AgentHandle> InitializeAgentAsync(PreparedAgent prepared, Func<Task<AgentHandle>> initialize)
    {
        try
        {
            return await prepared.Agent.RunMaintenanceAsync(async _ =>
            {
                try
                {
                    return await initialize().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    prepared.Agent.Cancel(new DisposedAgentCancel(), new CancelOptions { KeepInbox = true });
                    throw;
                }
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 回滚吞掉拆除的拒绝（例如最后一次关句柄失败）：装配失败才是调用方必须看见的那一个。
            await prepared.Dispose().ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>在有持久化后端时取得一个新会话的写所有权（上游 <c>createStoredSession</c>）。</summary>
    /// <param name="session">未发布的会话。</param>
    /// <param name="signal">转给后端创建的取消信号。</param>
    /// <returns>独占的句柄与落盘游标；没有后端时为空。</returns>
    /// <remarks>
    /// <b>这里什么都不追加。</b> 构造期的播种标记**不会**经 <c>session/event</c> 重新发出来，
    /// 所以它们由 <see cref="AppendUnstoredSuffixAsync"/> 在发布提交点上补；
    /// 于是"校验或装配失败的会话"关掉的是一个**没有物化**的句柄，不留任何残留——
    /// 同一个 id 还能再造一次（判据 <c>CreateLeavesNoLifecycleStateWhenSessionPreparationFails</c>
    /// 的后半条）。
    /// </remarks>
    private async Task<StoredSession?> CreateStoredSessionAsync(Session session, AbortSignal? signal)
    {
        var persistence = Persistence();
        if (persistence is null)
        {
            return null;
        }

        var handle = signal is null
            ? await persistence.CreateAsync(session.Header, session.InheritedEventCount).ConfigureAwait(false)
            : await persistence.CreateAsync(session.Header, session.InheritedEventCount, signal.Token).ConfigureAwait(false);

        return new StoredSession(handle);
    }

    /// <summary>把上一次落盘之后又长出来的那一段存下去（上游 <c>appendUnstoredSuffix</c>）。</summary>
    /// <param name="stored">会话的句柄与游标；为空时什么都不做。</param>
    /// <param name="session">未发布的会话。</param>
    /// <returns>补完。</returns>
    /// <remarks>
    /// <b>按"存了多少"推进，不按 <c>session.Seq</c> 推进。</b> 上游注释点了这一条：
    /// 一次 <c>await</c> 期间又追加的事件必须留到下一次补——把游标写成语义序号
    /// 会让那条事件永久消失，而进程内每一处读都还看得见它。
    /// </remarks>
    private static async Task AppendUnstoredSuffixAsync(StoredSession? stored, Session session)
    {
        if (stored is null)
        {
            return;
        }

        var suffix = session.SnapshotEvents(new SessionLogOffset(stored.StoredCount));
        if (suffix.Count > 0)
        {
            await stored.Handle.AppendAsync(suffix).ConfigureAwait(false);
        }

        stored.StoredCount += suffix.Count;
    }

    /// <summary>从已持久化的会话里恢复一条代理（上游 <c>resumeWith</c>）。</summary>
    /// <param name="ownerCtx">拥有装载、装配与活生命周期的调用方上下文。</param>
    /// <param name="persistence">持久化后端。</param>
    /// <param name="options">恢复选项。</param>
    /// <returns>发布之后的句柄。</returns>
    /// <remarks>
    /// <para>
    /// <b>先拿写所有权。</b> 上游注释：这排除了同 id 的并发恢复（进程内一个活代理的句柄
    /// 就占着那份所有权）。读后端里的东西排在它后面。
    /// </para>
    /// <para>
    /// <b>语义崩溃修复是代理层的活。</b> 持久化交回的是**物理上合法**的日志；一个被打断的
    /// 末回合要在这里补上合成的收口（缺工具的错误、<c>step/end</c>、<c>turn/end</c>），
    /// 而且和普通批次一样经同一个句柄追加。
    /// </para>
    /// <para>
    /// <b>三个源融合成一个信号，而且都在第一次等待之前挂好。</b> 打开与读可能比它们的
    /// owner 活得久，所以要能对着"调用方取消、owner 卸载、工厂拆解"三件事醒来——
    /// 一个永不结算的后端不该把身份钉住。
    /// </para>
    /// </remarks>
    private async Task<AgentHandle> ResumeWithAsync(
        Context ownerCtx,
        SessionPersistence persistence,
        ResumeAgentOptions options)
    {
        var id = options.ResumeSessionId;

        var published = ResumeWithCoreAsync(ownerCtx, persistence, options, id);
        _ownership.TrackWrapper(published);
        return await published.ConfigureAwait(false);
    }

    /// <summary>恢复的续体本体（公开入口与配置路径共用）。</summary>
    /// <param name="ownerCtx">调用方上下文。</param>
    /// <param name="persistence">持久化后端。</param>
    /// <param name="options">恢复选项。</param>
    /// <param name="id">要恢复的持久化身份。</param>
    /// <returns>发布之后的句柄。</returns>
    private async Task<AgentHandle> ResumeWithCoreAsync(
        Context ownerCtx,
        SessionPersistence persistence,
        ResumeAgentOptions options,
        SessionId id)
    {
        // 打开与读可能比它们的 owner 活得久：拿"调用方取消、owner 卸载、工厂拆解"三源
        // 融合出来的信号等它们，于是永不结算的后端钉不住这个身份。
        var ownerAbort = new AbortController();
        var unfollowOwner = ownerCtx.Effect(
            () => new Effect.Disposer(() =>
            {
                ownerAbort.Abort(new InvalidOperationException(
                    $"agent \"{id}\" setup aborted: owner disposed during setup"));
                return ValueTask.CompletedTask;
            }),
            $"agentLoop.resume-load({id})");

        using var fused = Fuse(options.Signal, ownerAbort.Signal, _ownership.Signal);

        ISessionHandle? handle = null;
        StoredSession? stored = null;
        SessionPreparation? preparation = null;
        try
        {
            try
            {
                // 先拿写所有权，排除同 id 的并发恢复（进程内一个活代理的句柄就占着那份所有权）。
                handle = await AbortRaces.CallAsync(
                    () => persistence.OpenAsync(id, SessionAccess.Write, fused.Signal.Token),
                    fused.Signal,
                    id,
                    abandoned => _ = CloseQuietlyAsync(abandoned)).ConfigureAwait(false);

                // 语义崩溃修复是代理层的活：持久化交回物理上合法的日志；一个被打断的末回合
                // 在这里补上合成的收口（缺工具的错误、step/end、turn/end），经同一个句柄
                // 当成普通批次追加。
                var coldRead = await handle.ReadAsync(0, null, fused.Signal.Token).ConfigureAwait(false);
                fused.Signal.ThrowIfAborted();

                var persisted = coldRead.Events;
                var closers = SessionRepair.InterruptedTurnClosers(persisted);
                if (closers.Count > 0)
                {
                    await handle.AppendAsync(closers).ConfigureAwait(false);
                }

                var seed = new List<SessionEvent>(persisted.Count + closers.Count);
                seed.AddRange(persisted);
                seed.AddRange(closers);

                preparation = SessionPreparation.Create(_sessions.Prepare(
                    _ctx,
                    id,
                    new RestoredSessionOptions
                    {
                        Seed = seed,
                        Meta = handle.Header,
                        InheritedEventCount = handle.InheritedEventCount,
                        EventState = coldRead.EventState,
                    }));
                stored = new StoredSession(handle, persisted.Count + closers.Count);
                await AppendUnstoredSuffixAsync(stored, preparation.Session).ConfigureAwait(false);
            }
            finally
            {
                await unfollowOwner.DisposeAsync().ConfigureAwait(false);
            }

            ownerCtx.Fiber.AssertActive();
            if (!_ownership.IsActive())
            {
                throw new InvalidOperationException("agent loop is not active");
            }

            var owned = stored;
            handle = null; // 所有权交给 setupAndPublish/prepare
            return await SetupAndPublishAsync(
                ownerCtx,
                id,
                preparation,
                options.AgentOptions ?? new AgentOptions(),
                options.Setup,
                options.Signal,
                SessionStartSource.Resume,
                owned,
                options.ParentAgent).ConfigureAwait(false);
        }
        finally
        {
            preparation?.Dispose();
            if (handle is not null)
            {
                await CloseQuietlyAsync(handle).ConfigureAwait(false);
            }
        }
    }

    /// <summary>把三到四个中止源融合成一个信号，带一个"用完了把它全摘掉"的句柄。</summary>
    /// <param name="sources">要融合的信号（可为空）。</param>
    /// <returns>融合信号；<b>用完必须释放</b>。</returns>
    private static AbortFusion Fuse(params AbortSignal?[] sources) => new(sources);

    /// <summary>取持久化后端；没装载时为 <see langword="null"/>。</summary>
    /// <returns>后端或空。</returns>
    private SessionPersistence? Persistence() =>
        _ctx.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false);

    /// <summary>关一个句柄并吞掉失败（上游每一处 <c>.close().catch(() => {})</c>）。</summary>
    /// <param name="stored">句柄载体；为空时什么都不做。</param>
    /// <returns>关完。</returns>
    private static Task CloseQuietlyAsync(StoredSession? stored) =>
        stored is null ? Task.CompletedTask : CloseQuietlyAsync(stored.Handle);

    /// <summary>关一个句柄并吞掉失败。</summary>
    /// <param name="handle">句柄。</param>
    /// <returns>关完。</returns>
    private static async Task CloseQuietlyAsync(ISessionHandle handle)
    {
        try
        {
            await handle.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 有意为之：关不掉的那一次不该盖住主因（上游 `catch(() => {})`）。
        }
    }

    /// <summary>拆账，然后把两个投影撤掉（上游那个 <c>finally</c>）。</summary>
    /// <param name="unregisterInbox">收件箱投影的撤销。</param>
    /// <param name="unregisterTurnBoundary">回合边界投影的撤销。</param>
    /// <returns>拆完。</returns>
    /// <remarks>
    /// <b>撤销写在 <c>finally</c> 里，是因为 <c>ownership.dispose()</c> 可能拒绝。</b>
    /// 上游注释：Cordis 在一条拒绝之后会跳过后面的清理项，而 <c>finally</c> 保证投影仍然被放掉。
    /// 本仓的 <see cref="EffectHandle"/> 同样是"首个失败即停"，所以这条照抄。
    /// </remarks>
    private async Task DisposeOwnershipAsync(Action unregisterInbox, Action unregisterTurnBoundary)
    {
        try
        {
            await _ownership.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            unregisterInbox();
            unregisterTurnBoundary();
        }
    }

    /// <summary>把若干个中止源融合成一个（上游 <c>AbortSignal.any([...])</c> 的可变长形态）。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不复用 <see cref="AbortSignal.Any(AbortSignal, AbortSignal)"/>。</b> 那个是二元的，
    /// 而恢复这条路要融合三个源。嵌套两次会**丢掉**内层那对注册的撤销句柄
    /// （<see cref="AbortSignalLink"/> 是个结构体，临时值没人 <c>Dispose</c>），
    /// 于是每次恢复都在两个源上留一个永不摘下的回调——正是 <c>Any</c> 的注释警告过的那种泄漏。
    /// </para>
    /// <para>
    /// <b>已经中止的一侧立刻传过去。</b> 与 <c>Any</c> 同一条纪律：那一段不改变结果
    /// （<c>Register</c> 在已取消的令牌上会同步回调），只是省掉用不上的注册。
    /// </para>
    /// </remarks>
    private sealed class AbortFusion : IDisposable
    {
        private readonly List<CancellationTokenRegistration> _registrations = [];
        private readonly AbortController _composite = new();

        /// <summary>融合一组信号。</summary>
        /// <param name="sources">信号；<see langword="null"/> 项被跳过。</param>
        public AbortFusion(IEnumerable<AbortSignal?> sources)
        {
            foreach (var source in sources)
            {
                if (source is null)
                {
                    continue;
                }

                if (source.IsAborted)
                {
                    _composite.Abort(source.Reason ?? new OperationCanceledException());
                    continue;
                }

                var captured = source;
                _registrations.Add(captured.Token.Register(
                    () => _composite.Abort(captured.Reason ?? new OperationCanceledException())));
            }
        }

        /// <summary>融合出来的信号。</summary>
        public AbortSignal Signal => _composite.Signal;

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (var registration in _registrations)
            {
                registration.Dispose();
            }

            _registrations.Clear();
        }
    }
}
