namespace Dsh.AgentLoop.Tests;

using System.Collections;
using System.Reflection;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 一次成功的 <c>resume</c> 会在调用方 fiber 上挂一条带标签的生命周期 effect，
/// 而 <c>handle.Dispose()</c> 只把这一族的 effect 销毁、不碰工厂与服务的 effect
/// （上游 <c>packages/core/agent-loop/tests/resume.spec.ts</c> 的 <c>:705</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第二十六次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §308 收口 <c>:979</c> resume 档后余账 3 条，账面把 <c>resume :705</c> 记成
/// <c>C363</c>「效果树枚举」并维持「真·结构性差异」。<b>这是跨格串格</b>（§307 同款）：
/// <c>C363</c> 记的是另一条 <c>it</c> —— <c>loopFiber.getEffects()</c> 里
/// <c>agentLoop.resume(main)</c> 那一项<b>下面挂着</b> <c>ctx.plugin()</c> 子项、
/// 顶层再没有别的 <c>ctx.plugin()</c>；而 <c>:705</c> 判的是
/// <c>ctx.fiber.getEffects().map(e =&gt; e.label)</c> 这条<b>顶层标签列表</b>：
/// resume 之后含 <c>agentLoop.lifecycle(&lt;id&gt;)</c>，
/// <c>handle.dispose()</c> 之后那条标签一条不剩。前者要<b>子项树</b>，后者只要<b>标签</b>。
/// </para>
/// <para>
/// <b>⚠️ 旧理由「本仓 EffectHandle 查不到标签」已被生产代码证伪：</b>
/// <c>IEffectHandle.Label</c> 是公开属性，<c>Context.Effect(Func&lt;Effect&gt;, string label)</c>
/// 收标签，<c>AgentLoop.cs</c> 注册时真的传了
/// <c>$"agentLoop.lifecycle({id})"</c>。<c>Fiber</c> 没有公开的 <c>getEffects()</c>，
/// 但它的 <c>_disposables</c> 是 <b>public <c>DisposableList&lt;T&gt; : IEnumerable&lt;T&gt;</c></b>
/// 的私有字段 ⇒ 测试侧用一次反射探针读那份列表，就是上游 <c>getEffects()</c> 的夹具等价物
/// （§247 反射探针先例），<b>不给生产补一棵效果树、不新增差异号</b>。
/// ⇒ <b>「没有公开 getEffects()」≠「无法枚举 effect」</b>。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305），实测把第二格改钉成等价后果：</b>
/// <c>EffectHandle.DisposeAsync()</c> 只执行清理条目并置 <c>_disposing</c>，
/// <b>不把自己从 <c>Fiber._disposables</c> 移除</b> —— 于是上游
/// <c>filter(...).toEqual([])</c>（标签消失）在本仓结构上不成立，标签逐位不变。
/// 但清理的后果是可观察的：dispose 之后<b>恰好那一条</b> <c>lifecycle(id)</c> 句柄
/// 进入 disposed，连同 <c>resume-load(id)</c>／<c>ctx.plugin()</c>／<c>scope(id)</c>
/// 这一族全部销毁，而 <c>agentLoop.transactions()</c>／<c>setFactory()</c>／
/// 调用方自己的 <c>ctx.on("agent/error")</c> 仍 active、句柄总数不变。
/// ⇒ 改钉「<b>只销毁这一族</b>」而不是照抄「标签消失」，不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ConfiguredStartupTests.DisposingTheLoopTearsDownTheDeferredResumeBeforeTheBackendArrives</c>
/// 是 <c>C363</c> 退一步改钉的「一个已拆掉的工厂在后端到达后什么都不发布」，
/// 账本自己记着「所有权闸门把后果兜住了，于是这条判据今天在变异下是绿的」
/// ⇒ 那半条<b>没有牙齿</b>，且判的是<b>配置驱动的延后恢复</b>；
/// ② <c>ResumeAfterCompensatedFailureTests</c>（§308）虽也走 <c>ResumeAsync</c> 真入口并
/// <c>handle.Dispose()</c>，但只判「盘上日志仍在」，<b>从不读 effect 标签</b>，
/// 也不判第二次 resume；③ <c>ResumeRoundTripTests</c>／<c>PhysicalResumeTests</c> 判
/// 头／公告／修复后缀／撕裂尾部；④ <c>ResumeRepairTests</c> 判末回合未闭合要补 closer。
/// ⇒ 全仓没有「调用方 fiber 的标签列表 → dispose 后只销毁这一族 → 同 id 可再 resume」这条链。
/// </para>
/// <para>
/// <b>形状差（写明等价物、不新增号）：</b> <c>ctx.fiber.getEffects()</c> ⇒
/// 反射探针读 <c>Fiber._disposables</c>（<c>IEnumerable</c>）并按
/// <c>IEffectHandle.Label</c> 过滤；<c>effect.label</c> 是公开属性，
/// 「已退役」读 <c>EffectHandle._disposing</c>（同一份反射探针的第二个私有字段）；
/// <c>mountPersistentHarness(root, MockAdapter([textResponse('next')]))</c>
/// ⇒ <c>ScriptedPersistence</c> 内存后端 ＋ <c>AgentLoop</c> 真入口（<c>C362</c> 既有口径）；
/// <c>ctx.agents.resume({resumeSessionId})</c> ⇒
/// <c>AgentRegistry.ResumeAsync(ctx, new ResumeAgentOptions {...})</c>；
/// <c>persistSession(id)</c> 的两条平衡 completed 日志 ⇒ 逐字同形的两条 seed；
/// <c>expect.arrayContaining(...)</c> ⇒ 逐位钉「恰好一条且 active」＋「别的 id 一条都没有」；
/// <c>filter(...).toEqual([])</c> ⇒ 改钉「那一条 disposed、别的 active、总数不变」。
/// </para>
/// <para>
/// <b>⚠️ 补格（否定断言必配成功路径正对照，§297／§302／§304–§308）：</b>
/// 只判「dispose 之后没有 active 的 lifecycle」时「整条恢复链被废掉」也会绿 ⇒
/// T3 必须让<b>同一个 id 再 resume 一次并真的跑完下一趟</b>
/// （请求恰好一趟、Idle、零 <c>agent/error</c>、盘上前三条逐字）；
/// T1／T2 都先判「探针读到的是非空真列表」（<c>transactions()</c> 等仍在），
/// 免得空集合把存在性断言假绿；T3 用 <c>Assert.Collection</c> 逐位钉
/// 「旧句柄 disposed、新句柄 active」的顺序，两个计数一起错也红。
/// </para>
/// </remarks>
public sealed class ResumeLifecycleEffectRetirementTests
{
    private const string SessionName = "resume-retired-effects-s";
    private const string NextPrompt = "next";

    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    private static SessionId Sid(string value) => new(value);

    private static string LifecycleLabel(SessionId id) => $"agentLoop.lifecycle({id.Value})";

    private static string ScopeLabel(SessionId id) => $"agentLoop.scope({id.Value})";

    private static string ResumeLoadLabel(SessionId id) => $"agentLoop.resume-load({id.Value})";

    /// <summary>
    /// T1：<c>ResumeAsync</c> 成功之后，调用方 fiber 的标签列表里恰好一条
    /// <b>active</b> 的 <c>agentLoop.lifecycle(&lt;id&gt;)</c>，别的 id 一条都没有
    /// （上游 <c>expect.arrayContaining(...)</c> 那一格）。
    /// </summary>
    [Fact]
    public async Task AResumedSessionRegistersItsCallerOwnedLifecycleEffect()
    {
        var stack = await StartAsync();
        var id = Sid(SessionName);
        await SeedStoredAsync(stack, id);

        // 正对照：探针读到的是一份非空真列表，不是空集合把存在性断言假绿。
        var before = Effects(stack.Ctx);
        Assert.Single(
            before, row => row.Label == "agentLoop.transactions()" && !row.Disposed);
        Assert.DoesNotContain(before, row => row.Label == LifecycleLabel(id));

        var handle = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });

        var after = Effects(stack.Ctx);
        Assert.Single(after, row => row.Label == LifecycleLabel(id) && !row.Disposed);
        Assert.DoesNotContain(
            after,
            row => row.Label.StartsWith("agentLoop.lifecycle(", StringComparison.Ordinal)
                && row.Label != LifecycleLabel(id));
        Assert.Single(after, row => row.Label == ScopeLabel(id) && !row.Disposed);
        Assert.Single(after, row => row.Label == ResumeLoadLabel(id) && row.Disposed);
        Assert.Single(
            after, row => row.Label == "agentLoop.transactions()" && !row.Disposed);
        Assert.IsType<ReactLoopAgent>(handle.Agent);

        await handle.Dispose();
    }

    /// <summary>
    /// T2：<c>handle.Dispose()</c> 只把这一族的 effect 销毁 —— 那条
    /// <c>lifecycle(id)</c> 句柄进入 disposed，工厂与调用方的 effect 仍 active、
    /// 句柄总数不变（上游 <c>filter(...).toEqual([])</c> 的等价后果）。
    /// </summary>
    [Fact]
    public async Task DisposingTheResumeHandleRetiresOnlyItsLifecycleEffect()
    {
        var stack = await StartAsync();
        var id = Sid(SessionName);
        await SeedStoredAsync(stack, id);

        var handle = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });

        var before = Effects(stack.Ctx);
        Assert.Single(before, row => row.Label == LifecycleLabel(id) && !row.Disposed);

        await handle.Dispose();

        var after = Effects(stack.Ctx);
        Assert.Equal(before.Count, after.Count);
        Assert.Single(after, row => row.Label == LifecycleLabel(id) && row.Disposed);
        Assert.DoesNotContain(
            after, row => row.Label == LifecycleLabel(id) && !row.Disposed);
        Assert.Single(after, row => row.Label == ScopeLabel(id) && row.Disposed);
        Assert.Single(
            after, row => row.Label == "agentLoop.transactions()" && !row.Disposed);
        Assert.Single(
            after, row => row.Label == "agentLoop.setFactory()" && !row.Disposed);
        Assert.DoesNotContain(
            after,
            row => row.Label == "ctx.on(\"agent/error\")" && row.Disposed);
    }

    /// <summary>
    /// T3：退役是可重复的 —— 同一个 id 第二次 <c>ResumeAsync</c> 又挂上一条
    /// <b>新的 active</b> 生命周期 effect（旧的仍 disposed），
    /// 第二次恢复真的读到同一份盘上日志并跑完下一趟
    /// （否定断言必配成功路径正对照）。
    /// </summary>
    [Fact]
    public async Task ARetiredLifecycleEffectLetsTheSameSessionResumeAgain()
    {
        var stack = await StartAsync();
        var id = Sid(SessionName);
        await SeedStoredAsync(stack, id);

        var first = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        await first.Dispose();

        var retired = Effects(stack.Ctx);
        Assert.Single(retired, row => row.Label == LifecycleLabel(id) && row.Disposed);

        var second = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });

        var renewed = Effects(stack.Ctx)
            .Where(row => row.Label == LifecycleLabel(id))
            .ToList();
        Assert.Collection(
            renewed,
            older => Assert.True(older.Disposed),
            newer => Assert.False(newer.Disposed));

        // 成功路径正对照：第二次恢复不是「整条链被废掉」，下一趟真的跑完。
        var live = Assert.IsType<ReactLoopAgent>(second.Agent);
        live.Followup(Messages.CreateUserMessage([new TextBlock(NextPrompt)]));
        await WaitBoundedAsync(live.WhenIdleAsync());

        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(new[] { NextPrompt }, UserTexts(stack.Adapter.Requests[0]));
        Assert.Equal(AgentStatus.Idle, live.Status);
        Assert.Empty(stack.Errors);
        Assert.Equal(
            new[] { "turn/start", "turn/end", "session/end-seed" },
            (await ReadStoredAsync(stack, id)).Take(3).Select(entry => entry.Type).ToArray());

        await second.Dispose();
        var closed = Effects(stack.Ctx)
            .Where(row => row.Label == LifecycleLabel(id))
            .ToList();
        Assert.Collection(
            closed,
            older => Assert.True(older.Disposed),
            newer => Assert.True(newer.Disposed));
    }

    /// <summary>一条 effect 的观测行：标签 ＋ 是否已执行销毁。</summary>
    /// <param name="Label">标签。</param>
    /// <param name="Disposed">是否已进入销毁。</param>
    private sealed record EffectRow(string Label, bool Disposed);

    /// <summary>
    /// 上游 <c>ctx.fiber.getEffects().map(e =&gt; e.label)</c> 的夹具等价物：
    /// 反射读 <c>Fiber._disposables</c>（public <c>DisposableList&lt;T&gt; : IEnumerable&lt;T&gt;</c>
    /// 的私有字段），按公开的 <c>IEffectHandle.Label</c> 取标签，
    /// 再读 <c>EffectHandle._disposing</c> 取「已退役」状态。
    /// </summary>
    /// <param name="ctx">调用方上下文。</param>
    /// <returns>当前 fiber 上所有 effect 句柄的观测行（注册顺序）。</returns>
    private static List<EffectRow> Effects(Context ctx)
    {
        var field = typeof(Fiber).GetField(
            "_disposables", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var slots = Assert.IsAssignableFrom<IEnumerable>(field.GetValue(ctx.Fiber));
        var rows = new List<EffectRow>();
        foreach (var slot in slots)
        {
            if (slot is not IEffectHandle handle)
            {
                continue;
            }

            var state = slot.GetType().GetField(
                "_disposing", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(state);
            rows.Add(new EffectRow(handle.Label, state.GetValue(slot) is true));
        }

        return rows;
    }

    /// <summary>把一趟请求里的用户消息压成逐字序列（下一趟真的说过 <c>next</c>）。</summary>
    /// <param name="request">那趟请求。</param>
    /// <returns>用户文本。</returns>
    private static List<string> UserTexts(GenerateOptions request) =>
    [.. request.Messages
        .Where(message => message.Role == "user")
        .SelectMany(message => message.Content)
        .OfType<TextBlock>()
        .Select(block => block.Text)];

    /// <summary>上游 <c>persistSession(id)</c> 的两条平衡 completed 物理日志。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="id">会话 id。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task SeedStoredAsync(Stack stack, SessionId id)
    {
        var session = stack.Sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync(
        [
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
        ]);
        await handle.CloseAsync();
    }

    /// <summary>用一个读句柄读回物理日志（等价上游 <c>readStoredEvents</c>）。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="id">会话 id。</param>
    /// <returns>物理日志。</returns>
    private static async Task<IReadOnlyList<SessionEvent>> ReadStoredAsync(Stack stack, SessionId id)
    {
        var read = await stack.Backend.OpenAsync(id, SessionAccess.Read);
        var result = await read.ReadAsync();
        await read.CloseAsync();
        return result.Events;
    }

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」。</summary>
    /// <param name="pending">要等的任务。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var won = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(20)))
            .ConfigureAwait(false);
        if (won != pending)
        {
            throw new TimeoutException("the resumed agent never returned to idle");
        }

        await pending.ConfigureAwait(false);
    }

    /// <summary>装好的一套。</summary>
    /// <param name="Ctx">调用方上下文。</param>
    /// <param name="Loop">代理循环（真入口）。</param>
    /// <param name="Sessions">会话存储。</param>
    /// <param name="Agents">代理注册表。</param>
    /// <param name="Backend">内存持久化后端。</param>
    /// <param name="Adapter">记下每趟请求的假适配器。</param>
    /// <param name="Errors">收集到的 <c>agent/error</c>。</param>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        ScriptedPersistence Backend,
        ScriptedAdapter Adapter,
        List<Exception> Errors);

    /// <summary>装一整套服务、内存后端与 <c>AgentLoop</c> 真入口。</summary>
    /// <returns>装好的一套。</returns>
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
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var adapter = new ScriptedAdapter();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var backend = new ScriptedPersistence(ctx);
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = [] },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        var errors = new List<Exception>();
        _ = ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            lock (errors)
            {
                errors.Add(payload.Error);
            }

            return null;
        });

        return new Stack(ctx, loop, sessions, agents, backend, adapter, errors);
    }

    /// <summary>上游 <c>MockAdapter([textResponse('next')])</c> 的等价物。</summary>
    private sealed class ScriptedAdapter : LlmAdapter
    {
        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            Yield(options);

        /// <summary>记下请求，再交一趟普通文本回复。</summary>
        /// <param name="options">这趟请求。</param>
        /// <returns>异步流。</returns>
        private async IAsyncEnumerable<StreamChunk> Yield(GenerateOptions options)
        {
            lock (Requests)
            {
                Requests.Add(options);
            }

            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, "next");
            yield return new BlockEndChunk(0, new TextBlock("next"));
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask;
        }
    }

    /// <summary>内存持久化后端：物理日志、写所有权、活事件路由（<c>C362</c> 既有口径）。</summary>
    private sealed class ScriptedPersistence : SessionPersistence
    {
        private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FakeHandle> _writers = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public ScriptedPersistence(Context ctx)
            : base(ctx)
        {
            _ = ctx.On(SessionStore.EventEvent, OnLiveEvent);
            _ = ctx.On(SessionStore.FlushEvent, OnFlush);
        }

        /// <inheritdoc />
        public override Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_sessions.ContainsKey(header.Id.Value))
                {
                    throw new SessionAlreadyExistsException(header.Id);
                }

                _sessions[header.Id.Value] = new Entry(
                    header, inheritedEventCount ?? new SessionLogOffset(0));
                return Task.FromResult<ISessionHandle>(NewHandleLocked(header.Id, SessionAccess.Write));
            }
        }

        /// <inheritdoc />
        public override Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_sessions.TryGetValue(id.Value, out var entry))
                {
                    throw new SessionPersistenceNotFoundException(id);
                }

                if (access == SessionAccess.Write
                    && _writers.TryGetValue(id.Value, out var owner)
                    && !owner.Closed)
                {
                    throw new SessionAlreadyOwnedException(id);
                }

                return Task.FromResult<ISessionHandle>(NewHandleLocked(id, access));
            }
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        /// <inheritdoc />
        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult<SessionPersistenceSnapshot?>(
                    _sessions.TryGetValue(id.Value, out var entry)
                        ? new SessionPersistenceSnapshot(
                            entry.Header,
                            new SessionPersistenceRevision(entry.Events.Count.ToString()))
                        : null);
            }
        }

        /// <inheritdoc />
        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                IReadOnlyList<SessionPersistenceSnapshot> list = _sessions.Values
                    .Select(entry => new SessionPersistenceSnapshot(
                        entry.Header,
                        new SessionPersistenceRevision(entry.Events.Count.ToString())))
                    .ToList();
                return Task.FromResult(list);
            }
        }

        private static object? OnFlush(object?[] args) => Task.CompletedTask;

        private object? OnLiveEvent(object?[] args)
        {
            if (args.Length < 2 || args[0] is not Session session || args[1] is not SessionEvent @event)
            {
                return null;
            }

            FakeHandle? writer;
            lock (_gate)
            {
                _writers.TryGetValue(session.Id.Value, out writer);
            }

            writer?.AppendAsync([@event]).GetAwaiter().GetResult();
            return null;
        }

        private FakeHandle NewHandleLocked(SessionId id, SessionAccess access)
        {
            if (!_sessions.TryGetValue(id.Value, out var entry))
            {
                entry = _sessions[id.Value] = new Entry(
                    new SessionHeader
                    {
                        Id = id,
                        CreatedAt = 1_700_000_000_000,
                        Cwd = "/w",
                        IsSeeded = false,
                    },
                    new SessionLogOffset(0));
            }

            var handle = new FakeHandle(this, entry, access);
            if (access == SessionAccess.Write)
            {
                _writers[id.Value] = handle;
            }

            return handle;
        }

        internal sealed class Entry(SessionHeader header, SessionLogOffset inherited)
        {
            public SessionHeader Header { get; } = header;

            public SessionLogOffset Inherited { get; } = inherited;

            public List<SessionEvent> Events { get; } = [];
        }

        /// <summary>一条打开通道：读一律给物理日志，写负责追加与释放所有权。</summary>
        public sealed class FakeHandle : ISessionHandle
        {
            private readonly ScriptedPersistence _owner;
            private readonly Entry _entry;

            internal FakeHandle(ScriptedPersistence owner, Entry entry, SessionAccess access)
            {
                _owner = owner;
                _entry = entry;
                Access = access;
            }

            public bool Closed { get; private set; }

            /// <inheritdoc />
            public SessionId Id => _entry.Header.Id;

            /// <inheritdoc />
            public SessionHeader Header => _entry.Header;

            /// <inheritdoc />
            public SessionLogOffset InheritedEventCount => _entry.Inherited;

            /// <inheritdoc />
            public SessionAccess Access { get; }

            /// <inheritdoc />
            public Task<SessionHandleReadResult> ReadAsync(
                long offset = 0,
                long? length = null,
                CancellationToken cancellationToken = default)
            {
                lock (_owner._gate)
                {
                    var events = _entry.Events.Skip((int)offset);
                    if (length is { } take)
                    {
                        events = events.Take((int)take);
                    }

                    return Task.FromResult(new SessionHandleReadResult(
                        SessionSeedEventState.Detached, events.ToList()));
                }
            }

            /// <inheritdoc />
            public Task AppendAsync(
                IReadOnlyList<SessionEvent> events,
                CancellationToken cancellationToken = default)
            {
                lock (_owner._gate)
                {
                    _entry.Events.AddRange(events);
                }

                return Task.CompletedTask;
            }

            /// <inheritdoc />
            public Task FlushAsync(CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            /// <inheritdoc />
            public Task CloseAsync()
            {
                Closed = true;
                lock (_owner._gate)
                {
                    if (_owner._writers.TryGetValue(Id.Value, out var owner)
                        && ReferenceEquals(owner, this))
                    {
                        _owner._writers.Remove(Id.Value);
                    }
                }

                return Task.CompletedTask;
            }

            /// <inheritdoc />
            public ValueTask DisposeAsync() => new(CloseAsync());
        }
    }
}
