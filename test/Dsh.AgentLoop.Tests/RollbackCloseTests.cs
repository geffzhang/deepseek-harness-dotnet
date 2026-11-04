namespace Dsh.AgentLoop.Tests;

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
/// 回滚里的**句柄收口**：失败之后谁来关那个写句柄，以及"关不掉的那一次"不许盖住主因
/// （上游 <c>resume.spec.ts</c> 的 <c>:273</c>／<c>:322</c>／<c>:348</c>／<c>:383</c>／
/// <c>:412</c>／<c>:436</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一节判的不是"能不能回滚"，是"回滚时那条关句柄的路自己也会失败"。</b>
/// 上游六条用的是同一个机关：把句柄的 <c>close</c> 换成"先真关、再抛"
/// （<c>vi.spyOn(handle,'close').mockImplementation(async () => { closed = realClose(); await closed; throw new Error('close failed') })</c>）。
/// 两件事同时成立才算过：① 主因（追加失败／校验失败／发布失败／读失败）原样交给调用方；
/// ② 那次"关不掉"不许变成一个没有主人的异常，也不许把真实的那次关闭吞掉
/// （否则工厂拆解会撞上一个还没静下来的生命周期）。
/// </para>
/// <para>
/// <b>判断"关过了"用计数器 <see cref="FakeHandle.CloseCalls"/>，不用"重开成功"。</b>
/// 上游在这一组里两种都用了，而它们判的不是同一件事：重开成功只能证明**写所有权被放掉**，
/// 证明不了"那次 close 真的跑过"——一个只放所有权、不落盘的实现对后者也绿。
/// </para>
/// <para>
/// <b>一条替换点（`C365`）。</b> 上游 <c>:348</c> 用 <c>ctx.on('internal/plugin', …)</c>
/// 在**装配进行中**按下中止；本仓没有那个 cordis 内部事件。改法：在
/// <c>create</c> 返回句柄之后、<c>Prepare</c> 开始之前按下中止——两者的可观察后果相同
/// （句柄已存在、一个 id 都没发布、回滚要关它并且要吞掉关不掉的失败），
/// 不同的是"哪一道拒绝的"。**这条与 §240 的结论一致：判据钉后果，钉不到闸门。**
/// </para>
/// </remarks>
public sealed class RollbackCloseTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 种子追加失败会关掉那个新写句柄、并原样抛出去；关掉之后后端里什么都没留下
    /// （上游 <c>:273</c>）。
    /// </summary>
    /// <remarks>
    /// <b>"没留下"这一格用的是<b>重开失败</b>，不是"再创建一次能成"。</b> 上游这里判的是
    /// <c>open(sessionId,'write')</c> 报 <c>not found</c>：一个只在第一次成功追加时才物化的
    /// 后端，在追加失败之后**根本没有那个会话**。改成"再创建能成"会让"文件在、只是空的"照样绿，
    /// 而那正是上游要排除的那种残留。
    /// </remarks>
    [Fact]
    public async Task ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows()
    {
        var stack = await StartAsync();
        var sessionId = Sid("seed-append-fail");
        stack.Backend.AppendFailure = new InvalidOperationException("seed append failed");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = sessionId,
                Seed = Seed,
                AgentOptions = Mock,
            }));

        Assert.Equal("seed append failed", failure.Message);
        Assert.NotEmpty(stack.Backend.Handles);
        Assert.All(stack.Backend.Handles, handle => Assert.True(handle.CloseCalls > 0, "the fresh write handle must be closed"));
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        // 关掉的是一个**没物化**的创建：后端里没有这个会话，重开报 not found。
        await Assert.ThrowsAsync<SessionPersistenceNotFoundException>(
            () => stack.Backend.OpenAsync(sessionId, SessionAccess.Write));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 装配失败之后的回滚会吞掉"关不掉"的失败，两条创建入口都是（上游 <c>:322</c>）。
    /// </summary>
    /// <remarks>
    /// <b>两条入口各判一次，因为它们各自写了一遍关闭。</b> 配置那条在
    /// <c>AgentLoop.CreateAsync</c> 的 <c>catch</c> 里关，消费者那条在
    /// <c>SetupAndPublishAsync</c> 的 <c>catch</c> 里关；只判一条会让另一条"漏关也绿"。
    /// 触发点用 <c>maxTokens = -1</c>：它在句柄**已经存在**之后才抛（校验排在取得句柄之后），
    /// 于是回滚那条路真的会被走到。
    /// </remarks>
    [Fact]
    public async Task RollbackSwallowsARejectingCloseAfterAPrepareFailure()
    {
        var stack = await StartAsync();
        stack.Backend.CloseFailure = new InvalidOperationException("close failed");

        var configFailure = await Assert.ThrowsAsync<ArgumentException>(() =>
            stack.Loop.CreateAsync(Sid("close-reject-config"), new AgentOptions { MaxTokens = -1 }));
        Assert.Contains("agent maxTokens must be a positive safe integer", configFailure.Message, StringComparison.Ordinal);
        Assert.Null(stack.Agents.Get(Sid("close-reject-config")));

        var ownedFailure = await Assert.ThrowsAsync<ArgumentException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = Sid("close-reject-owned"),
                AgentOptions = new AgentOptions { MaxTokens = -1 },
            }));
        Assert.Contains("agent maxTokens must be a positive safe integer", ownedFailure.Message, StringComparison.Ordinal);
        Assert.Null(stack.Agents.Get(Sid("close-reject-owned")));

        // 两次回滚都真的去关过（关不掉被吞掉，但关闭本身发生过）。
        Assert.Equal(2, stack.Backend.Handles.Count);
        Assert.All(stack.Backend.Handles, handle => Assert.True(handle.CloseCalls > 0, "each rollback must close its handle"));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 装配途中被中止：调用方拿到的是**那个原因本身**，而回滚里"关不掉"的失败照样被吞
    /// （上游 <c>:348</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>身份比较，不是消息比较。</b> 上游是 <c>rejects.toBe(reason)</c>；本仓的原因本身
    /// 就是异常实例（<c>AbortSignal</c> 原样交回），所以 <see cref="Assert.Same"/> 成立
    /// ——这比 <c>Contains</c> 强：包一层的实现会在这里红。
    /// </para>
    /// <para>
    /// <b>"真关过"这一格是这一条的重点。</b> 上游 mock 的 <c>close</c> 是"先真关、再抛"，
    /// 于是回滚吞掉异常之后工厂拆解仍然看到一个静态的生命周期。如果实现把真正的关闭
    /// 也一起吞了，拆解就会等一个永远不结算的东西——那种失败形态是**挂住**，不是红。
    /// </para>
    /// <para>
    /// <b>关闭是从哪一条路来的，变异说得很清楚。</b> 这条判据的关闭**不在**回滚的
    /// <c>catch</c> 里，而在 <c>CallAsync</c> 的"被放弃的操作"回收里（`C365` 的替换让中止落在
    /// <c>create</c> 返回之前，于是 <c>RaceAsync</c> 先赢，句柄还没交给准备阶段）。
    /// 变异 M1（拆掉回滚里那次关闭）打不中它、M8（拆掉回收）才打得中——
    /// **所以它钉的是"放弃之后仍然有人收拾"，与 §240 那条同源**；
    /// "关不掉被吞"那半在 .NET 上不可观测（回收是 <c>_ = CloseQuietlyAsync(...)</c>，
    /// 续体没人 await）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AReentrantAbortDuringPreparationSwallowsARejectingClose()
    {
        var stack = await StartAsync();
        var sessionId = Sid("prepare-abort-close-reject");
        var reason = new InvalidOperationException("cancelled while preparing");
        var controller = new AbortController();
        stack.Backend.CloseFailure = new InvalidOperationException("close failed");
        stack.Backend.OnCreate = header =>
        {
            var handle = stack.Backend.NewHandle(header.Id, SessionAccess.Write);
            controller.Abort(reason);
            return Task.FromResult<ISessionHandle>(handle);
        };

        var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = sessionId,
                AgentOptions = Mock,
                Signal = controller.Signal,
            }));

        Assert.Same(reason, failure);
        Assert.Null(stack.Agents.Get(sessionId));

        var closed = await Eventually(() =>
            stack.Backend.Handles.Count > 0 && stack.Backend.Handles[0].CloseCalls > 0
                ? stack.Backend.Handles[0]
                : null);
        Assert.True(closed.Closed, "the real close must have completed, or teardown finds a live lifecycle");
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 配置创建的发布失败之后，回滚照样吞掉"关不掉"（上游 <c>:383</c>）。
    /// </summary>
    /// <remarks>
    /// <b>发布失败这一格用"订阅者抛"造出来。</b> 上游 spy 的是 <c>agents.announce</c>；
    /// 本仓的公告先把 <c>session/created</c> 发给订阅者，一个同步抛的订阅者就从
    /// <c>SessionStore.Announce</c> 里穿出来——与 spy 在同一个位置打断发布（§238 的
    /// <c>RollsBackWhenPublicationThrows</c> 用的也是这一招）。
    /// </remarks>
    [Fact]
    public async Task AConfigCreatePublishFailureSwallowsARejectingClose()
    {
        var stack = await StartAsync();
        var sessionId = Sid("config-publish-close-reject");
        stack.Backend.CloseFailure = new InvalidOperationException("close failed");
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
            throw new InvalidOperationException("session created refused"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => stack.Loop.CreateAsync(sessionId));

        Assert.Equal("session created refused", failure.Message);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        var closed = await Eventually(() =>
            stack.Backend.Handles.Count > 0 && stack.Backend.Handles[0].CloseCalls > 0
                ? stack.Backend.Handles[0]
                : null);
        Assert.True(closed.Closed, "the real close must have completed before the swallowed failure");
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 种子追加失败 ＋ 关不掉：主因仍然是追加失败（上游 <c>:412</c>）。
    /// </summary>
    /// <remarks>
    /// <b>与上一条判的是同一段回滚、不同的失败源。</b> 那一条的失败在发布点，
    /// 这一条的失败在提交点之前的追加里；两条都要"先关、再抛主因"，
    /// 但走的是 <c>InitializeAgentAsync</c> 的 catch 与 <c>Teardown</c> 两段不同的代码。
    /// </remarks>
    [Fact]
    public async Task ASeedAppendFailureSwallowsARejectingClose()
    {
        var stack = await StartAsync();
        var sessionId = Sid("seed-append-close-reject");
        stack.Backend.AppendFailure = new InvalidOperationException("seed append failed");
        stack.Backend.CloseFailure = new InvalidOperationException("close failed");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = sessionId,
                Seed = Seed,
                AgentOptions = Mock,
            }));

        Assert.Equal("seed append failed", failure.Message);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));
        Assert.All(stack.Backend.Handles, handle => Assert.True(handle.CloseCalls > 0, "the rollback must still close"));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 恢复的读失败 ＋ 关不掉：主因仍然是读失败，两个注册表都不留条目（上游 <c>:436</c>）。
    /// </summary>
    /// <remarks>
    /// <b>恢复的关闭写在 <c>finally</c> 里，不在 rollback 的 <c>catch</c> 里。</b>
    /// 这一条判的就是那一格：读抛出来之后先走 <c>finally</c> 关句柄，再让读的失败继续上浮
    /// ——顺序反过来，读的失败就会被关句柄的失败顶掉。
    /// </remarks>
    [Fact]
    public async Task AResumeReadFailureSwallowsARejectingClose()
    {
        var stack = await StartAsync();
        var sessionId = Sid("resume-read-close-reject");
        await SeedAsync(stack, sessionId);
        stack.Backend.ReadFailure = new InvalidOperationException("stored read failed");
        stack.Backend.CloseFailure = new InvalidOperationException("close failed");
        var handlesBefore = stack.Backend.Handles.Count;

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
            {
                ResumeSessionId = sessionId,
                AgentOptions = Mock,
            }));

        Assert.Equal("stored read failed", failure.Message);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        // 打开出来的那个句柄是这一条唯一的新句柄；它必须被关过（关不掉被吞）。
        var opened = stack.Backend.Handles.Skip(handlesBefore).ToList();
        Assert.Single(opened);
        Assert.True(opened[0].CloseCalls > 0, "the resume handle must be closed from the finally block");
        await stack.Loop.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static SessionEvent[] Seed =>
    [
        new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
        new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
    ];

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>装好的栈。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        ScriptedPersistence Backend);

    /// <summary>装一整套服务、一个内存后端与一份空配置的工厂。</summary>
    /// <returns>装好的栈。</returns>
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

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new TextAdapter("ok"));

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

        return new Stack(ctx, loop, sessions, agents, backend);
    }

    /// <summary>种一个**已物化**的会话（一次成功的追加把它写进后端）。</summary>
    /// <param name="stack">装好的栈。</param>
    /// <param name="sessionId">会话身份。</param>
    /// <returns>种完。</returns>
    private static async Task SeedAsync(Stack stack, SessionId sessionId)
    {
        var session = stack.Sessions.Prepare(
            null,
            sessionId,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync(Seed);
        await handle.CloseAsync();
    }

    /// <summary>有界地等一个条件成立（上游 <c>vi.waitFor</c>）。</summary>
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

    /// <summary>
    /// 内存持久化后端：写所有权 ＋ 三个**按句柄生效**的失败注入点。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>物化规则与真后端一致：<c>create</c> 只登记，第一次成功的追加才落盘。</b>
    /// 少了这一条，上游"追加失败之后 <c>open</c> 报 not found"那一格**永远绿**
    /// ——替身会把一个不存在的会话当成存在（`C364` 记的是同一类问题的另一面）。
    /// </para>
    /// <para>
    /// <b>关闭的失败是"先真关、再抛"。</b> 上游 mock 写的就是这个顺序，而判据要的也正是它：
    /// 关不掉的那一次不许把真正的关闭一起取消（否则拆解会等一个不结算的生命周期）。
    /// </para>
    /// </remarks>
    private sealed class ScriptedPersistence : SessionPersistence
    {
        private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FakeHandle> _writers = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public ScriptedPersistence(Context ctx)
            : base(ctx)
        {
        }

        /// <summary>创建时的替换点（判"装配前就被中止"用它在句柄落地后按信号）。</summary>
        public Func<SessionHeader, Task<ISessionHandle>>? OnCreate { get; set; }

        /// <summary>每一次追加都抛这个（判"追加失败"用）。</summary>
        public Exception? AppendFailure { get; set; }

        /// <summary>每一次关闭都抛这个——<b>先真关，再抛</b>。</summary>
        public Exception? CloseFailure { get; set; }

        /// <summary>每一次读都抛这个（判"恢复的读失败"用）。</summary>
        public Exception? ReadFailure { get; set; }

        /// <summary>这个后端造出来的所有句柄（判据要数关闭次数）。</summary>
        public List<FakeHandle> Handles { get; } = [];

        /// <inheritdoc />
        public override async Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default)
        {
            if (OnCreate is { } hook)
            {
                var created = await hook(header).ConfigureAwait(false);
                if (created is FakeHandle scripted)
                {
                    Handles.Add(scripted);
                }

                return created;
            }

            lock (_gate)
            {
                if (_sessions.ContainsKey(header.Id.Value))
                {
                    throw new SessionAlreadyExistsException(header.Id);
                }

                _sessions[header.Id.Value] = new Entry(header, inheritedEventCount ?? new SessionLogOffset(0));
                return NewHandleLocked(header.Id, SessionAccess.Write);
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
                // 只有"物化过"的会话才算存在：create 之后一次追加都没成功的那次创建，
                // 关掉之后就等于没发生过（与真后端一样）。
                if (!_sessions.TryGetValue(id.Value, out var entry) || !entry.Materialized)
                {
                    throw new SessionPersistenceNotFoundException(id);
                }

                if (access == SessionAccess.Write && _writers.TryGetValue(id.Value, out var owner) && !owner.Closed)
                {
                    throw new SessionAlreadyOwnedException(id);
                }

                return Task.FromResult<ISessionHandle>(NewHandleLocked(id, access));
            }
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult<SessionPersistenceSnapshot?>(
                    _sessions.TryGetValue(id.Value, out var entry) && entry.Materialized
                        ? new SessionPersistenceSnapshot(entry.Header, new SessionPersistenceRevision(entry.Events.Count.ToString()))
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
                    .Where(entry => entry.Materialized)
                    .Select(entry => new SessionPersistenceSnapshot(
                        entry.Header,
                        new SessionPersistenceRevision(entry.Events.Count.ToString())))
                    .ToList();
                return Task.FromResult(list);
            }
        }

        /// <summary>造一个句柄并记进 <see cref="Handles"/>（判据自己拿它数关闭次数）。</summary>
        /// <param name="id">会话身份。</param>
        /// <param name="access">访问方式。</param>
        /// <returns>句柄。</returns>
        public FakeHandle NewHandle(SessionId id, SessionAccess access)
        {
            lock (_gate)
            {
                return NewHandleLocked(id, access);
            }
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

            Handles.Add(handle);
            return handle;
        }

        internal sealed class Entry(SessionHeader header, SessionLogOffset inherited)
        {
            public SessionHeader Header { get; } = header;

            public SessionLogOffset Inherited { get; } = inherited;

            public List<SessionEvent> Events { get; } = [];

            /// <summary>第一次成功的追加之后才为真（`create` 本身不落盘）。</summary>
            public bool Materialized { get; set; }
        }

        /// <summary>一条打开通道，带三个失败注入点。</summary>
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

            /// <summary>关过几次。</summary>
            public int CloseCalls { get; private set; }

            /// <summary>是否已经关掉。</summary>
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
                if (_owner.ReadFailure is { } failure)
                {
                    return Task.FromException<SessionHandleReadResult>(failure);
                }

                lock (_owner._gate)
                {
                    var events = _entry.Events.Skip((int)offset);
                    if (length is { } take)
                    {
                        events = events.Take((int)take);
                    }

                    return Task.FromResult(new SessionHandleReadResult(SessionSeedEventState.Detached, events.ToList()));
                }
            }

            /// <inheritdoc />
            public Task AppendAsync(
                IReadOnlyList<SessionEvent> events,
                CancellationToken cancellationToken = default)
            {
                if (_owner.AppendFailure is { } failure)
                {
                    return Task.FromException(failure);
                }

                lock (_owner._gate)
                {
                    _entry.Events.AddRange(events);
                    _entry.Materialized = true;
                }

                return Task.CompletedTask;
            }

            /// <inheritdoc />
            public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

            /// <inheritdoc />
            public async Task CloseAsync()
            {
                CloseCalls++;
                Closed = true;
                lock (_owner._gate)
                {
                    if (_owner._writers.TryGetValue(Id.Value, out var owner) && ReferenceEquals(owner, this))
                    {
                        _owner._writers.Remove(Id.Value);
                    }
                }

                if (_owner.CloseFailure is { } failure)
                {
                    // 先真关、再抛：关不掉的那一次不许把真正的关闭一起取消。
                    await Task.Yield();
                    throw failure;
                }
            }

            /// <inheritdoc />
            public ValueTask DisposeAsync() => new(CloseAsync());
        }
    }
}
