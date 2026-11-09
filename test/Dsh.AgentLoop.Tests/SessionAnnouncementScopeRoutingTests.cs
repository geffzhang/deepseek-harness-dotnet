namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 差异账 <c>C361</c> 的行为判据欠账：会话公告与代理公告的**路由键不对称**，
/// 在 <c>AgentLoop</c> 工厂真入口与 <c>SessionStore.Create</c> 真入口上逐格钉住
/// （上游 <c>scope-lifecycle.spec.ts:363</c> 的 <c>setup-listener:session/created</c> 那一格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片（§198 第三十四次回头重判，差异账 <c>gap</c> 逐格复核第六片）。</b>
/// §316 后 <c>differences.jsonl</c> 仍是 <b>404 条 = 361 accepted／29 gap／14 resolved</b>，
/// 逐格过完 29 条。<c>C361</c> 的 <c>decision</c> 明写
/// 「等有第二个消费者需要它时再做」——§314 刚刚把这句话判为过时（<c>C359</c> 的
/// <c>test</c> 也自承「记为观察面」）；而 §312 又把它归到
/// 「收口要改生产代码，与『<c>src</c> 0 改动』冲突」的一类 —— <b>但 §312 自己随后
/// 就用「改钉它唯一可观察的后果」收口了 <c>C363</c>，一行 <c>src</c> 都没动</b>。
/// 按 §198「旧判断被证伪后回头重判它压住的其它族」，这正是该回头的一族；
/// <c>test</c> 字段还明写「判据只钉本仓确实保证的那五格，并在注释里写明少的第六格」
/// ⇒ 账本明留观察面。
/// </para>
/// <para>
/// <b>⚠️ 判重逐一点名。</b>
/// <c>AgentLoopFactoryTests.KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder</c>
/// 已经把「顺序里没有 <c>setup-listener:session/created</c>」写进期望，但它是**一条否定断言**：
/// 只判这一格缺席，没有判「那两个作用域监听器确实在册」、没有判
/// 「换一个存储的挂载世界，同一条公告就会命中」、也没有判
/// 「<c>caller</c> 不是路由键」。<c>Dsh.Scope.Tests/ScopeGraphTests</c> 判的是
/// <c>ScopedCarrier</c>／<c>ScopeGraph</c> 的**单元**准入规则（「单元判据 ≠ 入口判据」）；
/// <c>AgentLoopFactoryTests</c> 其余 18 条判的是注册、装配、回滚与拆解顺序。
/// 全仓没有把 <c>what</c> 里那句「按存储自己的作用域铸」钉成真入口可观察后果的判据。
/// </para>
/// <para>
/// <b>探针先于判据（§305）五档实测</b>（临时 <c>_Probe317.cs</c>，跑完即删、未进交付 diff）：
/// ① 工厂真入口 <c>order = root:session/created, root:agent/created, scope:agent/created</c>，
/// <c>scope:session/created</c> 缺席，而同一 <c>agentCtx</c> 上自定义 <c>Emit</c> 命中
/// ⇒ 监听器确实在册；② <c>ScopeGraph.Of(root)</c> 实测是 <c>null</c>
/// ⇒ 会话公告是**无键载体**，不是差异账旧句写的「代理作用域是它的子作用域」；
/// <c>AgentEvents.Carrier(agent).Key</c> 才是 agent 自己；③ 全新世界里把
/// <c>SessionStore</c> 挂在带标签作用域 ctx 上，<c>session/created</c> 立刻命中
/// （<c>seen = root,scope</c>），更深一层永不命中（事件只沿链向上）；
/// ④ <c>caller</c> 传作用域 ctx／null／更深一层三档，路由逐位不变；
/// ⑤ <c>new SessionStore(child)</c> 在已注册 <c>sessions</c> 的世界里会抛
/// <c>service "sessions" has been registered at &lt;root&gt;</c>
/// ⇒ 正对照必须用**全新世界**，不照抄已有夹具（§314 同款）。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）。</b>
/// 上游两条公告都走 <c>scopeTarget</c>、两边 <c>scopeOf</c> 恰好对称，于是
/// <c>agentCtx</c> 上的两个监听器都听得见；本仓
/// <c>SessionStore.Enter</c> 用 <c>ScopedCarrier.Target(session, ScopeGraph.Of(_ctx))</c>
/// （存储所在根 ctx 无标签 ⇒ 无键载体），而 <c>AgentEvents.Carrier</c> 用
/// <c>ScopedCarrier.Target(agent, agent)</c>（按代理键的载体）。
/// 形状差仍在 ⇒ <c>C361</c> **保持 <c>gap</c>**，本片只收口
/// 「没人把 cause 钉成可观察后果」的欠账，不虚报形状一比一
/// （<c>C363</c>／<c>C324</c>／<c>C357</c> 同口径）。
/// 期望值只抄上游字面量（<c>'setup-listener:session/created'</c>／
/// <c>'setup-listener:agent/created'</c>／<c>'session/created'</c>／<c>'agent/created'</c>）。
/// </para>
/// </remarks>
public sealed class SessionAnnouncementScopeRoutingTests
{
    /// <summary>证明「作用域监听器确实在册」的自定义事件名（不是生产事件）。</summary>
    private const string ProbeEvent = "scope-lifecycle.probe";

    private static SessionId Sid(string value) => new(value);

    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    /// <summary>工厂真入口那一套服务（与 <c>AgentLoopFactoryTests.StartAsync</c> 同形）。</summary>
    private sealed record FactoryStack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents);

    /// <summary>一个「根 + 一层作用域 + 更深一层」的世界，以及它收下的公告。</summary>
    private sealed record StoreWorld(
        Context Root,
        Context Scoped,
        Context Grand,
        object ScopeKey,
        SessionStore Store,
        List<string> Seen);

    private static async Task<FactoryStack> StartFactoryAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));
        var llm = new LlmRuntime(ctx);
        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(ctx, new AgentLoopConfig(), sessions, agents, projections, llm, prompt);
        return new FactoryStack(ctx, loop, sessions, agents);
    }

    /// <summary>造一个独立世界；<paramref name="storeInScope"/> 决定存储挂在哪一层。</summary>
    private static StoreWorld StartWorld(bool storeInScope)
    {
        var root = new Context();
        var scope = Scope.Mint(root, new object());
        var grand = Scope.Mint(scope.Ctx, new object(), scope.Key);
        var store = new SessionStore(storeInScope ? scope.Ctx : root);
        var seen = new List<string>();

        _ = root.On(SessionStore.CreatedEvent, _ =>
        {
            lock (seen) { seen.Add("root"); }
            return null;
        });
        _ = scope.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            lock (seen) { seen.Add("scope"); }
            return null;
        });
        _ = grand.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            lock (seen) { seen.Add("grand"); }
            return null;
        });

        _ = scope.Ctx.On(ProbeEvent, _ =>
        {
            lock (seen) { seen.Add("probe:scope"); }
            return null;
        });
        _ = grand.Ctx.On(ProbeEvent, _ =>
        {
            lock (seen) { seen.Add("probe:grand"); }
            return null;
        });

        return new StoreWorld(root, scope.Ctx, grand.Ctx, scope.Key, store, seen);
    }

    /// <summary>发两条自定义事件，证明作用域监听器确实注册成功（否定断言的正对照）。</summary>
    private static void EmitProbes(StoreWorld world)
    {
        world.Scoped.Emit(ProbeEvent);
        world.Grand.Emit(ProbeEvent);
    }

    /// <summary>
    /// 上游 <c>:363</c> 的第六格：同一批 <c>agentCtx</c> 监听器，
    /// <c>agent/created</c> 命中而 <c>session/created</c> 不命中；
    /// 配「监听器确实在册」与「两个对象真的发布了」两条正对照。
    /// </summary>
    [Fact]
    public async Task ASetupScopeHearsTheAgentAnnouncementButNotTheSessionAnnouncement()
    {
        var stack = await StartFactoryAsync();
        var order = new List<string>();
        Context? setupCtx = null;
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            order.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            order.Add("agent/created");
            return null;
        });

        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("routing-factory"),
            AgentOptions = Mock,
            Setup = (agentCtx, agent) =>
            {
                setupCtx = agentCtx;
                _ = agentCtx.On(SessionStore.CreatedEvent, _ =>
                {
                    order.Add("setup-listener:session/created");
                    return null;
                });
                _ = agentCtx.On(AgentEventNames.Created, _ =>
                {
                    order.Add("setup-listener:agent/created");
                    return null;
                });
                _ = agentCtx.On(ProbeEvent, _ =>
                {
                    order.Add("setup-listener:probe");
                    return null;
                });

                // ⚠️ 正对照：同一 agentCtx 上的监听器确实注册成功。
                // 少了这一条，「整条作用域注册被丢掉」也会全绿。
                agentCtx.Emit(ProbeEvent);
                return Task.FromResult<IAgentSetupCommit?>(null);
            },
        });

        Assert.Equal(
            [
                "setup-listener:probe",
                "session/created",
                "agent/created",
                "setup-listener:agent/created",
            ],
            order);
        Assert.DoesNotContain("setup-listener:session/created", order);
        Assert.Single(order, entry => entry == "setup-listener:probe");
        Assert.Single(order, entry => entry == "setup-listener:agent/created");
        Assert.Single(order, entry => entry == "session/created");
        Assert.Single(order, entry => entry == "agent/created");

        // 两次公告真的都发了、两个对象真的进册（否定断言不能靠「公告被废掉」成立）。
        var agent = stack.Agents.Get(Sid("routing-factory"));
        Assert.NotNull(agent);
        Assert.NotNull(stack.Sessions.Get(Sid("routing-factory")));

        // 载体形状：代理公告的路由键就是主体自己，与会话公告的「无键载体」相反。
        Assert.Same(agent, AgentEvents.Carrier(agent).Key);
        Assert.NotNull(setupCtx);
        Assert.Same(agent, ScopeGraph.Of(setupCtx));

        await handle.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 同一条 <c>session/created</c> 公告：存储挂在**无标签的根**上，作用域监听器听不见；
    /// 存储挂在**带标签的作用域**上，同一个监听器立刻听见。两档逐位对比，
    /// 把 <c>cause</c> 的「按存储自己的作用域铸」钉成唯一可观察的后果。
    /// </summary>
    [Fact]
    public void TheStoreContextAloneDecidesWhetherAScopedListenerHearsTheSessionAnnouncement()
    {
        var unscoped = StartWorld(storeInScope: false);
        var scoped = StartWorld(storeInScope: true);

        var first = unscoped.Store.Create(unscoped.Scoped, Sid("routing-store-root"));
        var second = scoped.Store.Create(scoped.Scoped, Sid("routing-store-scope"));

        Assert.Equal(["root"], unscoped.Seen);
        Assert.Equal(["root", "scope"], scoped.Seen);
        Assert.DoesNotContain("scope", unscoped.Seen);
        Assert.DoesNotContain("grand", unscoped.Seen);
        Assert.DoesNotContain("grand", scoped.Seen);

        // 公告真的发了、会话真的进册（排除「整条公告链被废掉」的假绿）。
        Assert.NotNull(unscoped.Store.Get(first.Id));
        Assert.NotNull(scoped.Store.Get(second.Id));

        // 两个世界的差别只在存储所在的那一层：根无标签 ⇒ 无键载体。
        Assert.Null(ScopeGraph.Of(unscoped.Root));
        Assert.Same(scoped.ScopeKey, ScopeGraph.Of(scoped.Scoped));
        Assert.Same(scoped.ScopeKey, ScopeGraph.ParentOf(ScopeGraph.Of(scoped.Grand)!));

        // 正对照：两档的作用域监听器都在册；「注册被丢掉」不会全绿。
        EmitProbes(unscoped);
        EmitProbes(scoped);
        Assert.Contains("probe:scope", unscoped.Seen);
        Assert.Contains("probe:grand", unscoped.Seen);
        Assert.Contains("probe:scope", scoped.Seen);
        Assert.Contains("probe:grand", scoped.Seen);
    }

    /// <summary>
    /// <c>Enter(session, caller)</c> 的 <c>caller</c> 只决定注册清理挂在谁的 fiber 上，
    /// **不是路由键**：传作用域 ctx／null／更深一层三档，公告命中逐位相同；
    /// 更深一层的监听器在任何装配下都不命中（事件只沿链向上）。
    /// </summary>
    [Fact]
    public void TheCallerContextCannotRerouteTheSessionAnnouncement()
    {
        var world = StartWorld(storeInScope: false);

        var viaScope = world.Store.Create(world.Scoped, Sid("routing-caller-scope"));
        var viaNone = world.Store.Create(null, Sid("routing-caller-null"));
        var viaGrand = world.Store.Create(world.Grand, Sid("routing-caller-grand"));

        Assert.Equal(["root", "root", "root"], world.Seen);
        Assert.DoesNotContain("scope", world.Seen);
        Assert.DoesNotContain("grand", world.Seen);
        Assert.NotNull(world.Store.Get(viaScope.Id));
        Assert.NotNull(world.Store.Get(viaNone.Id));
        Assert.NotNull(world.Store.Get(viaGrand.Id));

        // 方向：同一个存储挂在带标签层时，祖先听见、后代听不见。
        var scoped = StartWorld(storeInScope: true);
        _ = scoped.Store.Create(scoped.Grand, Sid("routing-caller-direction"));
        Assert.Equal(["root", "scope"], scoped.Seen);
        Assert.DoesNotContain("grand", scoped.Seen);

        // 正对照：两层的监听器都在册（否定断言不能靠「注册被丢掉」成立）。
        EmitProbes(world);
        EmitProbes(scoped);
        Assert.Contains("probe:scope", world.Seen);
        Assert.Contains("probe:grand", world.Seen);
        Assert.Contains("probe:scope", scoped.Seen);
        Assert.Contains("probe:grand", scoped.Seen);
    }

}
