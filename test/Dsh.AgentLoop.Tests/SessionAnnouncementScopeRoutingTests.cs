namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 差异账 <c>C361</c> 的收口：用户 <b>§378 授权对称化</b>之后，会话公告与代理公告
/// 按同一个 agent 键路由，在 <c>AgentLoop</c> 工厂真入口与 <c>SessionStore.Create</c>
/// 真入口上逐格钉住（上游 <c>scope-lifecycle.spec.ts:363</c> 的
/// <c>setup-listener:session/created</c> 那一格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一族判据在 §378 被整体改判，旧版按 §337 保留作历史。</b>
/// 旧版三条钉的是「不对称」：① <c>ASetupScopeHearsTheAgentAnnouncementButNotTheSessionAnnouncement</c>
/// 断言 <c>setup-listener:session/created</c> 缺席；②
/// <c>TheStoreContextAloneDecidesWhetherAScopedListenerHearsTheSessionAnnouncement</c>
/// 断言「存储挂在无标签根 ⇒ 只有 root 命中，挂在带标签层 ⇒ root + scope」；
/// ③ <c>TheCallerContextCannotRerouteTheSessionAnnouncement</c> 明确钉住
/// 「<c>caller</c> 只决定 <c>EmitCtx</c>、不是路由键」。三条的旧结论都由
/// <c>SessionStore.Enter</c> 的 <c>ScopedCarrier.Target(session, ScopeGraph.Of(_ctx))</c>
/// 造成：存储所在根 ctx 无标签 ⇒ 会话公告是无键载体，而 <c>AgentEvents.Carrier(agent)</c>
/// 用主体自己作键。§317 探针的五档实测（含「全新世界里把存储挂在带标签作用域上就命中」）
/// 判的是**旧实现**的形状，不是本片契约。
/// </para>
/// <para>
/// <b>§378 的生产改动（两处，用户授权后才落码）。</b>
/// <c>SessionStore.Enter</c> 的 carrier 键改成「发起 enter 的 caller 的作用域」——
/// <c>caller is null ? null : ScopeGraph.Of(caller)</c>，与上游
/// <c>agent.ctx.sessions.enter(session)</c> 同形；<c>AgentLoop</c> 发布闭包
/// <c>_sessions.Enter(session, agent.Ctx)</c> 把代理作用域递进去。
/// <c>Scope.Mint(loopCtx, agent)</c> 的键就是 agent 自己，于是
/// <c>ScopedCarrier.Target(session, ScopeGraph.Of(agent.Ctx))</c> 与
/// <c>ScopedCarrier.Target(agent, agent)</c> 的键逐字相同 ⇒ 两条公告对称。
/// <c>EmitCtx</c> 仍是 <c>caller ?? _ctx</c>：分发上下文与路由身份是两件事。
/// ⚠️ <b>没有 fallback 到存储自己的作用域</b>：caller 缺席就是无键载体，
/// 哪怕存储挂在带标签层也不借它的标签（T3 的第三格专门钉这一条）。
/// </para>
/// <para>
/// <b>⚠️ 判重逐一点名（按观察点，不按字段名）。</b>
/// <c>AgentLoopFactoryTests...AnnouncesInOrder</c> 与
/// <c>ResumeSetupTests...PublishesInOrder</c> 判的是<b>七格顺序与提交点</b>，
/// 不读载体、不改 caller 档位；本文件 T1 另有「自定义 Emit 在册」「两个对象真进册」
/// 「载体键就是 agent」三格正对照。T2／T3 走 <c>SessionStore.Create</c> 的另一条真入口，
/// 判的是 <c>caller</c> 三档与「store 挂载层不再决定键」，与那两条顺序判据不重叠。
/// <c>Dsh.Session.Tests/SessionDispatchCarrierTests</c>（§269）与
/// <c>SessionFlushCarrierLifecycleTests</c>（§270）用手工 <c>Scope.Mint</c> 的 owner 作用域
/// 判「同一 carrier 被 created／event／disposed／flush 复用」，§378 把它们的 caller
/// 从根 ctx 更新成 owner.Ctx（上游 <c>scope.ctx.sessions.create()</c> 的等价物）；
/// 它们不经过工厂、不判 agent 键，也不判「store 挂哪层」。
/// <c>Dsh.Scope.Tests/ScopeGraphTests</c> 判的是载体原语自己的准入规则（单元判据）。
/// </para>
/// <para>
/// <b>期望值只抄上游字面量</b>（<c>'setup-listener:session/created'</c>／
/// <c>'setup-listener:agent/created'</c>／<c>'session/created'</c>／<c>'agent/created'</c>）；
/// T2／T3 的 <c>root</c>／<c>scope</c>／<c>grand</c> 是夹具自己的观察标签，
/// 按实测逐位写形状，不照抄上游消息序列。否定断言一律配「监听器确实在册」的
/// 自定义 <c>Emit</c> 正对照，以及「会话真的进册」的动作后果断言。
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

    /// <summary>造一个独立世界；<paramref name="storeInScope"/> 决定存储挂在哪一层（不再决定路由）。</summary>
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
    /// <b>两条公告都命中</b>；配「监听器确实在册」「两个对象真的发布」
    /// 与「两条公告用同一个 agent 键」三格正对照。
    /// </summary>
    [Fact]
    public async Task ASetupScopeHearsBothAnnouncementsInTheUpstreamOrder()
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
                "setup-listener:session/created",
                "agent/created",
                "setup-listener:agent/created",
            ],
            order);
        Assert.Single(order, entry => entry == "setup-listener:probe");
        Assert.Single(order, entry => entry == "setup-listener:session/created");
        Assert.Single(order, entry => entry == "setup-listener:agent/created");
        Assert.Single(order, entry => entry == "session/created");
        Assert.Single(order, entry => entry == "agent/created");

        // 两次公告真的都发了、两个对象真的进册（否定断言不能靠「公告被废掉」成立）。
        var agent = stack.Agents.Get(Sid("routing-factory"));
        Assert.NotNull(agent);
        Assert.NotNull(stack.Sessions.Get(Sid("routing-factory")));

        // 对称化的形状：代理公告的键是主体自己，setup 作用域的标签也是同一个主体；
        // 会话公告的键由 agent.Ctx 递给 SessionStore.Enter，于是两条走同一个键。
        Assert.Same(agent, AgentEvents.Carrier(agent).Key);
        Assert.NotNull(setupCtx);
        Assert.Same(agent, ScopeGraph.Of(setupCtx));

        await handle.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// <c>caller</c> 现在就是路由键：null／scope／grand 三档逐位不同，
    /// 且键越深越多祖先命中（事件沿链向上，绝不向下）。
    /// </summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：三档各造一个独立世界、各跑完一次 <c>Create</c>，
    /// 再用 <c>SequenceEqual</c> 逐位证明三份结果互不相同；只判第一档会漏掉
    /// 「更深一层的 caller 也把祖先一起带进来」这一格。
    /// </remarks>
    [Fact]
    public void TheCallerScopeDecidesWhichScopedListenersHearTheAnnouncement()
    {
        var viaNone = StartWorld(storeInScope: false);
        var viaScope = StartWorld(storeInScope: false);
        var viaGrand = StartWorld(storeInScope: false);

        var first = viaNone.Store.Create(null, Sid("routing-caller-null"));
        var second = viaScope.Store.Create(viaScope.Scoped, Sid("routing-caller-scope"));
        var third = viaGrand.Store.Create(viaGrand.Grand, Sid("routing-caller-grand"));

        Assert.Equal(["root"], viaNone.Seen);
        Assert.Equal(["root", "scope"], viaScope.Seen);
        Assert.Equal(["root", "scope", "grand"], viaGrand.Seen);
        Assert.False(viaNone.Seen.SequenceEqual(viaScope.Seen));
        Assert.False(viaScope.Seen.SequenceEqual(viaGrand.Seen));
        Assert.False(viaNone.Seen.SequenceEqual(viaGrand.Seen));

        // 公告真的发了、会话真的进册（排除「整条公告链被废掉」的假绿）。
        Assert.NotNull(viaNone.Store.Get(first.Id));
        Assert.NotNull(viaScope.Store.Get(second.Id));
        Assert.NotNull(viaGrand.Store.Get(third.Id));

        // 作用域键与父链：grand 的键挂在 scope 之下，于是以 grand 为键时
        // scope 与 root 都在祖先链上；以 scope 为键时 grand 不在。
        Assert.Null(ScopeGraph.Of(viaNone.Root));
        Assert.Same(viaScope.ScopeKey, ScopeGraph.Of(viaScope.Scoped));
        Assert.Same(viaGrand.ScopeKey, ScopeGraph.ParentOf(ScopeGraph.Of(viaGrand.Grand)!));

        // 正对照：三档的作用域监听器都在册；「注册被丢掉」不会全绿。
        EmitProbes(viaNone);
        EmitProbes(viaScope);
        EmitProbes(viaGrand);
        foreach (var world in new[] { viaNone, viaScope, viaGrand })
        {
            Assert.Contains("probe:scope", world.Seen);
            Assert.Contains("probe:grand", world.Seen);
        }
    }

    /// <summary>
    /// 形状差已消除：同一个带标签 caller 下，存储挂在无标签根与挂在带标签层
    /// 结果逐位相同；<c>caller</c> 缺席时<b>绝不</b>退回存储自己的标签。
    /// </summary>
    /// <remarks>
    /// <b>第三格是「纯 caller」的牙齿。</b> 生产若写成
    /// <c>ScopeGraph.Of(caller ?? _ctx)</c>，挂在带标签层的 store 会借到 scope 标签，
    /// 于是 <c>bare.Seen</c> 多出 <c>scope</c> —— 这正是 <c>C361</c> 旧形状差的残留。
    /// </remarks>
    [Fact]
    public void TheStoreContextNoLongerDecidesTheRoutingKey()
    {
        var unscoped = StartWorld(storeInScope: false);
        var scoped = StartWorld(storeInScope: true);

        var first = unscoped.Store.Create(unscoped.Scoped, Sid("routing-store-root"));
        var second = scoped.Store.Create(scoped.Scoped, Sid("routing-store-scope"));

        Assert.Equal(["root", "scope"], unscoped.Seen);
        Assert.Equal(["root", "scope"], scoped.Seen);
        Assert.True(unscoped.Seen.SequenceEqual(scoped.Seen));
        Assert.DoesNotContain("grand", unscoped.Seen);
        Assert.DoesNotContain("grand", scoped.Seen);

        // 关键一格：caller 缺席 ⇒ 无键载体，哪怕 store 挂在带标签作用域也不借它的标签。
        var bare = StartWorld(storeInScope: true);
        var third = bare.Store.Create(null, Sid("routing-store-bare"));
        Assert.Equal(["root"], bare.Seen);
        Assert.DoesNotContain("scope", bare.Seen);
        Assert.DoesNotContain("grand", bare.Seen);

        Assert.NotNull(unscoped.Store.Get(first.Id));
        Assert.NotNull(scoped.Store.Get(second.Id));
        Assert.NotNull(bare.Store.Get(third.Id));

        // 两个世界的差别确实只有存储所在的那一层（作用域标签真的打上了）。
        Assert.Null(ScopeGraph.Of(unscoped.Root));
        Assert.Same(scoped.ScopeKey, ScopeGraph.Of(scoped.Scoped));
        Assert.Same(bare.ScopeKey, ScopeGraph.Of(bare.Scoped));

        // 正对照：三档的作用域监听器都在册。
        EmitProbes(unscoped);
        EmitProbes(scoped);
        EmitProbes(bare);
        foreach (var world in new[] { unscoped, scoped, bare })
        {
            Assert.Contains("probe:scope", world.Seen);
            Assert.Contains("probe:grand", world.Seen);
        }
    }
}
