namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Json;
using Dsh.Session.Persistence;
using Dsh.Session.Persistence.Jsonl;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 卸载打断**恢复**的三条边界：装配挂住时 owner 卸载、打开挂住时 owner 卸载、
/// 打开挂住时单独卸载工厂（上游 <c>resume.spec.ts</c> 的 <c>:776</c>／<c>:811</c>／<c>:866</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三条是一族：一条永不结算的等待，被三种不同的"上层没了"打断。</b>
/// 上游每条都先 <c>persistSession(sessionId)</c> 造真工件，再挂一个子作用域或拆掉工厂；
/// 三格共同的上游字面量是「两条公告<b>都</b>没发出」（<c>published</c> 数组）、
/// <b>两个注册表都为空</b>（<c>agents.get</c>／<c>sessions.get</c>）、
/// 以及被丢下的那个后端打开一旦迟到结算，<b>句柄关掉且旧事务不复活</b>。
/// 三条各自还钉一句不同的生产代码：T1 钉 <c>SetupAndPublishAsync</c> 里 owner effect 的
/// <c>AbortSetupAsync</c>；T2 钉 <c>ResumeWithCoreAsync</c> 里 owner effect 的 <c>ownerAbort</c>；
/// T3 钉 <c>FactoryOwnership.DisposeAsync</c> 的拆解信号与 <c>TrackWrapper</c> 的结算。
/// </para>
/// <para>
/// <b>⚠️ 本仓既有的三组同类判据都不是这三条的一比一。</b>
/// ① <c>AgentLoopFactoryTests.OwnerUnloadAbortsAPendingSetupAndPublishesNothing</c>（<c>:487</c>）
/// 与 <c>ALoopUnloadAbortsAPendingSetupAndReleasesBothIds</c>（<c>:542</c>）来自
/// <b>另一个上游 spec</b>，走的是 <c>create</c> 路径、后端是内存替身；
/// ② <c>ResumeCancellationTests</c> 覆盖的是 <c>creation and resume cancellation edges</c>
/// <c>:1100</c>–<c>:1300</c> 八条，其中 <c>:1290</c> 那条虽然也拆工厂，但用的是内存替身、
/// <b>先</b>等拒绝<b>再</b>等拆解、且只判「立刻被拒＋迟到句柄被关＋一个注册表为空」，
/// 没有两格公告、<c>sessions.get</c>、<c>/agent loop is not active/</c> 与 wrapper 结算顺序；
/// ③ <c>ConfiguredStartupTests</c> 的 <c>:335</c>／<c>:369</c> 属于
/// <c>config-session-id.spec.ts</c>。选片前先核注释里的行号属于哪个 spec（§251 的教训）。
/// </para>
/// <para>
/// <b>真工件 ＋ 只在 <c>open</c> 一格注入。</b> 上游用
/// <c>ctx.sessionPersistence.open = (…) =&gt; …</c> 直接改真后端；本仓
/// <c>JsonlSessionPersistence</c> 是 <c>sealed</c>、<c>OpenAsync</c> 非虚（<c>C362</c>／<c>C364</c>），
/// 于是照 §251 的办法：<see cref="InterceptingPersistence"/> 持有<b>离线真
/// <c>JsonlSessionService</c></b>（同一个 root、同一套格式编解码、同一批物理文件），
/// 只替换 <c>OpenAsync</c> 这一格，<c>CreateAsync</c>／<c>StatAsync</c>／<c>ListAsync</c>／
/// <c>FlushAsync</c> 全部转发。<b>T2 的重试必须真的从盘上读回那份工件</b>——内存替身
/// 会让「身份可立刻复用」变成替身自己说了算。<see cref="OpenHook"/> 把"第几次打开"
/// 交给判据（上游 <c>if (opens === 1) … else originalOpen(…)</c>），并用
/// <c>Opens</c> 当正对照（上游 <c>expect(opens).toBe(2)</c>）。生命周期 1 写好工件后
/// <b>拆掉整个 Context</b>，生命周期 2 才在同一个 root 上重挂（§244 起的老规矩）。
/// </para>
/// <para>
/// <b>⚠️ 上游的 <c>loopFiber.dispose()</c> 在本仓是 <c>Loop.DisposeAsync()</c>（<c>C358</c>）。</b>
/// T3 照上游「<b>只</b>拆 AgentLoop、ctx.fiber 还活着」的相位：先起拒绝观察，再
/// <c>await Promptly(disposal)</c>，最后才 <c>await rejection</c>。上游标题里的
/// "awaits wrapper settlement" 落在这里就是：<b>拆解自己必须结算</b>（后端打开还挂着，
/// 拆解不许等它），而且结算之后公开拒绝已经就位。T2 的 owner 子 fiber 则照
/// <c>AgentLoopFactoryTests.StartChildAsync</c> 开真插件 fiber。
/// </para>
/// <para>
/// <b>上游盲区，逐条补在判据里：</b>
/// ① T1 的 <c>gate.resolve(); await Promise.resolve(); expect(published).toEqual([])</c>
/// 在 C# 里不能用一次 <c>Task.Yield()</c> 建立顺序（§"再 yield 一次"的教训）；
/// 补一个由**装配回调自己**置位的 <c>setupSettled</c> 闸门并真的等它，
/// 于是「回调确实结算了」是正对照，后面那两格否定断言才不是"什么时候判都绿"；
/// ② T1／T2／T3 都补「迟到句柄<b>只</b>关一次」与「两个注册表<b>仍</b>为空」的
/// 结算后复查（上游 <c>:811</c> 有前半，<c>:776</c>／<c>:866</c> 只判公告）；
/// ③ T3 补「拆解返回时后端打开<b>还挂着</b>」——这是"拆解没有等它"的可执行版。
/// 三处都是同一动作的两个观察面，不是把期望值改宽。
/// </para>
/// <para>
/// <b>⚠️ 有界等待要真的有界。</b> <see cref="Promptly(Task)"/> 用 <c>Task.WhenAny</c>
/// 判赢家、输了立刻抛；三条都先等 <c>setupStarted</c>／<c>openStarted</c> 落地再卸载，
/// 否则"那条等待根本没发生"也会绿。
/// </para>
/// </remarks>
public sealed class UnloadInterruptionTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    private static SessionId Sid(string raw) => new(raw);

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// owner 卸载打断挂住的 <b>resume 装配</b>；回调迟到结算之后仍不许发布（上游 <c>:776</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游字面量：</b><c>await owner.dispose()</c> →
    /// <c>await expect(resuming).rejects.toThrow(/owner disposed during setup/)</c> →
    /// <c>expect(published).toEqual([])</c> → <c>expect(ctx.agents.get(sessionId)).toBeUndefined()</c> →
    /// <c>expect(ctx.sessions.get(sessionId)).toBeUndefined()</c> →
    /// <c>gate.resolve(undefined); await Promise.resolve(); expect(published).toEqual([])</c>。
    /// </para>
    /// <para>
    /// <b>为什么不是 <c>AgentLoopFactoryTests.OwnerUnloadAbortsAPendingSetupAndPublishesNothing</c>。</b>
    /// 那一条走 <c>create</c>；这一条走 <c>resume</c>——恢复多一整段装载
    /// （<c>ResumeWithCoreAsync</c> 的打开、冷读、修复、准备），而装配开始前那段
    /// <c>unfollowOwner</c> 已经摘掉了。于是 owner 卸载命中<strong>装配期</strong>那道
    /// <c>AbortSetupAsync</c> 而不是装载期那道 <c>ownerAbort</c>：变异 M1（改装配期文案）
    /// 只红这一条与那条 create 判据，变异 M2（改装载期文案）完全打不动它。
    /// </para>
    /// <para>
    /// <b>⚠️ 上游盲区补在这里。</b> 本仓 <see cref="AbortRaces.RaceAsync{T}"/> 跟上游
    /// <c>Promise.race</c> 一样不等落败的那一半，落败的装配任务上<b>没有</b>续体；
    /// 因此「回调结算之后仍不发布」这句在结构上不可能被违反（§"绿了先问裸夹具"）。
    /// 补一个由装配回调自己置位的 <c>setupSettled</c> 并等它：先证明迟到结算真的发生了，
    /// 再判公告与两个注册表，这句才不是"什么时候判都绿"的死断言。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task OwnerUnloadAbortsResumeSetupAndCannotPublishAfterTheCallbackSettles()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("resume-setup-owner-unload");
        await SeedStoredSessionAsync(root.Path, sessionId);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupSettled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new List<string>();
        var stack = await MountAsync(root.Path, configure: ctx => Subscribe(ctx, published));

        var (owner, ownerCtx) = await StartChildAsync(stack.Ctx);
        var resuming = stack.Agents.ResumeAsync(
            ownerCtx,
            new ResumeAgentOptions
            {
                ResumeSessionId = sessionId,
                AgentOptions = Mock,
                Setup = async (_, _) =>
                {
                    setupStarted.TrySetResult();
                    await gate.Task.ConfigureAwait(false);
                    setupSettled.TrySetResult();
                    return null;
                },
            });

        await Promptly(setupStarted.Task);
        await Promptly(owner.DisposeAsync());

        var failure = await CaptureAsync(resuming);
        Assert.Contains("owner disposed during setup", failure.Message, StringComparison.Ordinal);
        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        // 上游 `await Promise.resolve()` 的 C# 等价物：让落败的装配任务真的结算完，
        // 再复查一次。只 `Task.Yield()` 建立不了"晚于你"的顺序（见类头注）。
        gate.TrySetResult();
        await Promptly(setupSettled.Task);
        await Task.Delay(20);
        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// owner 卸载打断<b>永不结算的持久化打开</b>：身份立即可复用，迟到句柄只关掉、
    /// 不复活旧事务，也不许有第二次发布（上游 <c>:811</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游字面量逐格照抄：</b><c>const rejection = expect(promptly(resuming)).rejects.toThrow(/owner disposed during setup/)</c>
    /// → <c>await promptly(owner.dispose())</c> → <c>expect(published).toEqual([])</c> →
    /// 两个 <c>toBeUndefined()</c> → <b>在 await 拒绝之前</b>用同一个 id 重试
    /// <c>const retry = await promptly(ctx.agents.resume(…))</c> → <c>await rejection</c> →
    /// <c>expect(opens).toBe(2)</c> →
    /// <c>expect(published).toEqual(['session/created', 'agent/created'])</c> →
    /// <c>lateOpen.resolve(abandoned.handle); await expect.poll(() =&gt; close.calls.length).toBe(1)</c> →
    /// <c>expect(ctx.agents.get(sessionId)).toBe(retry.agent)</c> →
    /// <c>expect(ctx.sessions.get(sessionId)).toBe(retry.agent.session)</c> →
    /// <c>expect(published).toEqual(['session/created', 'agent/created'])</c>。
    /// </para>
    /// <para>
    /// <b>这条的牙齿在装载期的 owner effect 与 <see cref="AbortRaces.CallAsync{T}"/> 的
    /// 「放弃之后有人收拾」。</b> 第一次打开被替身握在 <c>lateOpen</c> 上（真后端<b>还没</b>
    /// 给出写所有权），owner 卸载把融合信号中止，于是公开续体立刻被拒、身份从没进过注册表；
    /// 第二次打开转发真 <c>JsonlSessionService</c>，从盘上读回生命周期 1 那份工件。
    /// 若把"打不开"错当成"要等它"，重试就拿不到写所有权；若把迟到句柄留在那儿不关，
    /// 它就会盖掉 retry 已经持有的身份。
    /// </para>
    /// <para>
    /// <b>为什么不是 <c>ResumeCancellationTests</c> 的 <c>:1290</c>。</b> 那一条拆的是
    /// <b>工厂</b>、用内存替身、没有重试、没有公告顺序、没有 <c>sessions.get</c>；
    /// 这一条拆的是 <b>owner 子作用域</b>，而且"同 id 抢回来"必须在<b>公开拒绝被 await 之前</b>
    /// 发生（上游注释：<c>owner.dispose() awaited transaction settlement</c>）。
    /// </para>
    /// <para>
    /// <b>补的两格：</b>迟到句柄<b>恰好</b>关一次（上游只判 <c>toBe(1)</c>，本仓按字面量
    /// <c>Assert.Equal(1, …)</c>），以及结算后两个注册表仍指向 <b>retry</b>（上游已有，
    /// 本仓用 <c>Assert.Same</c> 保住 <c>toBe</c> 的引用相等语义）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task OwnerUnloadAbortsANeverSettlingOpenReleasesTheIdentityAndBlocksLatePublication()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("resume-load-owner-unload");
        await SeedStoredSessionAsync(root.Path, sessionId);

        var openStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateOpen = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new List<string>();
        var stack = await MountAsync(
            root.Path,
            open: (call, id, forward) =>
            {
                Assert.Equal(sessionId, id);
                if (call != 1)
                {
                    return forward();
                }

                openStarted.TrySetResult();
                return lateOpen.Task;
            },
            configure: ctx => Subscribe(ctx, published));

        var (owner, ownerCtx) = await StartChildAsync(stack.Ctx);
        var resuming = stack.Agents.ResumeAsync(
            ownerCtx,
            new ResumeAgentOptions { ResumeSessionId = sessionId, AgentOptions = Mock });
        await Promptly(openStarted.Task);
        Assert.Equal(1, stack.Backend.Opens);

        var rejection = CaptureAsync(resuming);
        await Promptly(owner.DisposeAsync());

        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        // owner.dispose() 等过了事务结算 ⇒ 同一个身份在公开拒绝被 await 之前就能重用。
        var retry = await Promptly(stack.Agents.ResumeAsync(
            stack.Ctx,
            new ResumeAgentOptions { ResumeSessionId = sessionId, AgentOptions = Mock }));
        var failure = await Promptly(rejection);
        Assert.Contains("owner disposed during setup", failure.Message, StringComparison.Ordinal);
        Assert.Equal(2, stack.Backend.Opens);
        Assert.Equal(new[] { "session/created", "agent/created" }, published);

        // 被放弃的打开终于结算：句柄只关掉，旧事务不能借它复活。
        var abandoned = new LateHandle(sessionId);
        lateOpen.TrySetResult(abandoned);
        await Eventually(() => abandoned.CloseCalls > 0 ? abandoned : null);
        Assert.Equal(1, abandoned.CloseCalls);
        Assert.Same(retry.Agent, stack.Agents.Get(sessionId));
        Assert.Same(retry.Agent.Session, stack.Sessions.Get(sessionId));
        Assert.Equal(new[] { "session/created", "agent/created" }, published);

        await retry.Dispose();
        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 单独卸载 <b>AgentLoop</b> 打断永不结算的打开：拆解自己先结算、公开拒绝随后就位，
    /// 两个注册表为空、两条公告都没发出（上游 <c>:866</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游字面量与时序：</b><c>const loopFiber = await ctx.plugin(AgentLoop, { agents: [] })</c>
    /// → 后挂 <c>JsonlSessionPersistence</c> → <c>ctx.sessionPersistence.open = () =&gt; lateOpen.promise</c>
    /// → <c>const rejection = expect(promptly(resuming)).rejects.toThrow(/agent loop is not active/)</c>
    /// → <c>await promptly(loopFiber.dispose())</c> → <c>await rejection</c> →
    /// <c>expect(published).toEqual([])</c> ＋ 两个 <c>toBeUndefined()</c> →
    /// <c>lateOpen.resolve(abandoned.handle); await expect.poll(() =&gt; close.calls.length).toBe(1)</c>
    /// → <c>expect(published).toEqual([])</c>。
    /// <b>⚠️ 顺序是这半条的判据：</b>先 <c>await</c> 拆解、再 <c>await</c> 拒绝。
    /// </para>
    /// <para>
    /// <b>"awaits wrapper settlement" 在本仓落到哪一句。</b>
    /// <c>ResumeWithAsync</c> 先把续体登记进 <c>FactoryOwnership.TrackWrapper</c>，
    /// <c>DisposeAsync</c> 又 <c>await Task.WhenAll(pending)</c> 等它；而唤醒它的正是
    /// <c>FactoryOwnership.DisposeAsync</c> 开头那次带 <c>agent loop is not active</c> 的
    /// 拆解信号（经三源融合进 <c>AbortRaces.CallAsync</c>）。于是后端打开可以永远挂着，
    /// <b>拆解与公开拒绝都不许等它</b>。变异 M3 打拆解原因、M6 打 wrapper 的吞错，
    /// 分别把这两格钉红。
    /// </para>
    /// <para>
    /// <b>补的两格（上游盲区）：</b>① <c>Assert.False(lateOpen.Task.IsCompleted)</c>
    /// 在拆解前后各一次——「拆解没有等那个挂住的后端」的可执行版；
    /// ② 句柄关闭之后<b>再</b>复查一次两个注册表与公告数组（上游只复查公告）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task LoopUnloadAbortsANeverSettlingOpenAndAwaitsWrapperSettlement()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("resume-load-factory-unload");
        await SeedStoredSessionAsync(root.Path, sessionId);

        var openStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateOpen = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new List<string>();
        var stack = await MountAsync(
            root.Path,
            open: (_, id, _) =>
            {
                Assert.Equal(sessionId, id);
                openStarted.TrySetResult();
                return lateOpen.Task;
            },
            configure: ctx => Subscribe(ctx, published));

        var resuming = stack.Agents.ResumeAsync(
            stack.Ctx,
            new ResumeAgentOptions { ResumeSessionId = sessionId, AgentOptions = Mock });
        await Promptly(openStarted.Task);
        Assert.Equal(1, stack.Backend.Opens);
        Assert.False(lateOpen.Task.IsCompleted);

        var rejection = CaptureAsync(resuming);
        await Promptly(stack.Loop.DisposeAsync().AsTask());
        Assert.False(lateOpen.Task.IsCompleted, "disposal must not wait for the hung backend open");

        var failure = await Promptly(rejection);
        Assert.Contains("agent loop is not active", failure.Message, StringComparison.Ordinal);
        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        // 被放弃的打开终于结算：只关句柄，什么都不能借它复活。
        var abandoned = new LateHandle(sessionId);
        lateOpen.TrySetResult(abandoned);
        await Eventually(() => abandoned.CloseCalls > 0 ? abandoned : null);
        Assert.Equal(1, abandoned.CloseCalls);
        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        await stack.Ctx.Fiber.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>第 <c>call</c> 次（从 1 起）打开的注入；<c>forward</c> 转发离线真服务。</summary>
    private delegate Task<ISessionHandle> OpenHook(
        int call,
        SessionId id,
        Func<Task<ISessionHandle>> forward);

    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        InterceptingPersistence Backend);

    /// <summary>在上游那两条公告上各挂一个只记名字的监听器。</summary>
    private static void Subscribe(Context ctx, List<string> published)
    {
        _ = ctx.On(SessionStore.CreatedEvent, _ =>
        {
            published.Add("session/created");
            return null;
        });
        _ = ctx.On(AgentEventNames.Created, _ =>
        {
            published.Add("agent/created");
            return null;
        });
    }

    /// <summary>等价于上游 <c>persistSession</c>：真 JSONL 后端上物化一个平衡回合，然后拆掉整个 Context。</summary>
    /// <remarks>
    /// <b>先拆 Context 再重挂是硬要求</b>（§250）：写锁与 <c>session/event</c> 活路由都挂在第一个
    /// <c>Context</c> 上，不拆就在第二个生命周期里静默失效。
    /// </remarks>
    private static async Task SeedStoredSessionAsync(string root, SessionId id)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var backend = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(root), new CatalogFormat());

        var session = sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await backend.CreateAsync(session.Header);
        await handle.AppendAsync(
        [
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
        ]);
        await handle.CloseAsync();

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>按上游 <c>mountPersistentHarness</c> 的顺序装一整套服务，但把后端换成拦截替身。</summary>
    /// <param name="root">生命周期 1 写好工件的那个目录。</param>
    /// <param name="open"><c>OpenAsync</c> 的注入；为空时每次都转发真服务。</param>
    /// <param name="configure">工厂构造<b>之前</b>的挂钩（公告监听器必须在这里挂）。</param>
    /// <returns>装好的栈。</returns>
    private static async Task<Stack> MountAsync(
        string root,
        OpenHook? open = null,
        Action<Context>? configure = null)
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
        _ = llm.RegisterAdapter(["mock"], new TextAdapter("next"));

        // 构造即 Provide，所以本片只挂这**一个** sessionPersistence：它自己转发真服务。
        var backend = new InterceptingPersistence(ctx, root, open);
        configure?.Invoke(ctx);

        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = [] },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        return new Stack(ctx, loop, sessions, agents, backend);
    }

    /// <summary>开一个真插件 fiber，返回它和它的上下文（"访问 agents 的那一层"）。</summary>
    private static async Task<(Fiber Fiber, Context Inner)> StartChildAsync(Context ctx)
    {
        Context? inner = null;
        var fiber = ctx.Plugin(
            new Plugin(
                (child, _) =>
                {
                    inner = child;
                    return Effect.None.Instance;
                },
                "unload-interruption-tests.caller"));
        await fiber.AwaitAsync();
        return (fiber, Assert.IsType<Context>(inner));
    }

    /// <summary>立刻说一句话然后正常收尾的假适配器。</summary>
    private sealed class TextAdapter(string reply) : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new TextDeltaChunk(0, reply);
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    /// <summary>一条用例一个目录（上游 <c>mkdtemp</c> ＋ <c>afterEach</c> 的合体）。</summary>
    private sealed class TempRoot : IDisposable
    {
        private TempRoot(string path) => Path = path;

        /// <summary>目录的绝对路径。</summary>
        public string Path { get; }

        /// <summary>建一个临时目录。</summary>
        /// <returns>句柄。</returns>
        public static TempRoot Create()
        {
            var path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "dsh-unload-interruption-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return new TempRoot(path);
        }

        /// <summary>删掉整个目录；清理失败不算用例失败。</summary>
        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// 真 <c>JsonlSessionService</c> 的转发替身：只在 <c>OpenAsync</c> 一格给上游
    /// <c>ctx.sessionPersistence.open = …</c> 一个落点（<c>C362</c>／<c>C364</c> 的边界，见类头注）。
    /// </summary>
    /// <remarks>
    /// <b><c>Opens</c> 是判据的正对照，不是装饰</b>：T2 的 <c>toBe(2)</c> 与三条的
    /// 「打开确实发生过」都靠它；没有它，"卸载时那条等待根本没进门"也会绿。
    /// </remarks>
    private sealed class InterceptingPersistence : SessionPersistence
    {
        private readonly JsonlSessionService _service;
        private readonly OpenHook? _open;
        private int _opens;

        public InterceptingPersistence(Context ctx, string root, OpenHook? open)
            : base(ctx)
        {
            _open = open;
            _service = new JsonlSessionService(
                JsonlPhysicalFileSystem.Instance,
                root,
                JsonlCompression.None,
                new CatalogFormat(),
                "unload-interruption");
        }

        /// <summary><c>OpenAsync</c> 被调用过几次。</summary>
        public int Opens => System.Threading.Volatile.Read(ref _opens);

        /// <inheritdoc />
        public override async Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default) =>
            await _service.CreateAsync(header, inheritedEventCount, cancellationToken).ConfigureAwait(false);

        /// <inheritdoc />
        public override Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default)
        {
            var call = System.Threading.Interlocked.Increment(ref _opens);

            // ⚠️ `Task<T>` 不协变：真服务返回的是 `Task<JsonlSessionHandle>`，
            // 必须 async 包一层才能当 `Task<ISessionHandle>` 交出去。
            async Task<ISessionHandle> Forward() =>
                await _service.OpenAsync(id, access, cancellationToken).ConfigureAwait(false);
            return _open is null ? Forward() : _open(call, id, Forward);
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken = default) =>
            _service.FlushAllAsync();

        /// <inheritdoc />
        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default) =>
            _service.StatAsync(id, cancellationToken);

        /// <inheritdoc />
        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default) =>
            _service.ListAsync(cancellationToken);
    }

    /// <summary>
    /// 上游 <c>abandonedHandleStub()</c>：「<c>only close() is ever reachable</c>」的迟到句柄。
    /// </summary>
    /// <remarks>
    /// 只兑现 <see cref="CloseAsync"/>；其余成员一律显式不支持。若哪天生产代码在
    /// 放弃路径上多读了一个成员，测试会立刻看见，而不是被一个"恰好够用"的假实现兜住。
    /// </remarks>
    private sealed class LateHandle(SessionId id) : ISessionHandle
    {
        /// <summary>关过几次。</summary>
        public int CloseCalls { get; private set; }

        /// <inheritdoc />
        public SessionId Id => id;

        /// <inheritdoc />
        public SessionHeader Header => throw new NotSupportedException("abandoned handle: header is unreachable");

        /// <inheritdoc />
        public SessionLogOffset InheritedEventCount =>
            throw new NotSupportedException("abandoned handle: inherited count is unreachable");

        /// <inheritdoc />
        public SessionAccess Access => SessionAccess.Write;

        /// <inheritdoc />
        public Task<SessionHandleReadResult> ReadAsync(
            long offset = 0,
            long? length = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("abandoned handle: read is unreachable");

        /// <inheritdoc />
        public Task AppendAsync(
            IReadOnlyList<SessionEvent> events,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("abandoned handle: append is unreachable");

        /// <inheritdoc />
        public Task FlushAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("abandoned handle: flush is unreachable");

        /// <inheritdoc />
        public Task CloseAsync()
        {
            CloseCalls++;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync() => new(CloseAsync());
    }

    /// <summary>把真实格式目录接到后端上（<c>C367</c>）。与 <c>EarlyFactoryTests.CatalogFormat</c> 同形。</summary>
    private sealed class CatalogFormat : IJsonlGenerationFormatAdapter
    {
        /// <inheritdoc />
        public int CurrentVersion { get; } = (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;

        /// <inheritdoc />
        public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
            ChildrenCatalog.Create([]).CreateRestore(
                header,
                new SessionFormatRestoreOptions(SessionFormatRecovery.Recoverable, SessionFormatValidation.Transformed));

        /// <inheritdoc />
        public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);

        /// <inheritdoc />
        public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event);
    }

    /// <summary>立刻起一个拒绝观察（上游 <c>const rejection = expect(promptly(resuming)).rejects…</c>）。</summary>
    private static async Task<Exception> CaptureAsync(Task<AgentHandle> task)
    {
        try
        {
            await Promptly(task).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return error;
        }

        throw new InvalidOperationException("resume unexpectedly succeeded");
    }

    /// <summary>有界地等一个条件成立（上游 <c>expect.poll</c>）。</summary>
    private static async Task<T> Eventually<T>(Func<T?> probe)
        where T : class
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (probe() is { } value)
            {
                return value;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("condition did not hold within 5s");
    }

    /// <summary>有界地等一个任务；超时立刻抛，绝不继续 await 一个不完成的任务。</summary>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (!ReferenceEquals(winner, task))
        {
            throw new TimeoutException("lifecycle task did not settle within 5 seconds");
        }

        await task.ConfigureAwait(false);
    }

    /// <summary>有界地等一个带结果的任务；超时立刻抛。</summary>
    private static async Task<T> Promptly<T>(Task<T> task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (!ReferenceEquals(winner, task))
        {
            throw new TimeoutException("lifecycle task did not settle within 5 seconds");
        }

        return await task.ConfigureAwait(false);
    }
}
