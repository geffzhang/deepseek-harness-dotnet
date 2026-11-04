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
/// 恢复时的**语义崩溃修复**：谁有资格补那个被中断的回合、补出来的东西有没有耐久地落回句柄
/// （上游 <c>resume.spec.ts</c> 的 <c>:458</c>／<c>:479</c>／<c>:504</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片判的不是"修复算法对不对"。</b> <c>SessionRepair.InterruptedTurnClosers</c>
/// 自己的判据在 <c>Dsh.Session.Tests/SessionRepairTests.cs</c>；这里判的是**恢复接缝**：
/// 先拿写所有权（于是活代理手里的回合没人能补）、冷读回来的是**物理合法日志**（后端不许偷偷
/// 补）、修复后缀要经**同一个写句柄**追加（不是只在内存会话里造一份）、最后连
/// <c>session/end-seed</c> 也一起落盘。四条断言缺一条都能让"只在内存里补"的实现全绿。
/// </para>
/// <para>
/// <b>替身兑现两条真后端的承诺。</b> ① <c>ReadAsync</c> 给的是**没被修过**的物理日志
/// （上游注释："A read returns the PHYSICAL validated log: no synthetic closers"）；
/// ② 活事件经 <c>session/event</c> 路由进写者，于是活代理写的回合真的落在盘上。
/// 替身把"排干"提前成"立刻落盘"（真 <c>JsonlBackend</c> 在 flush／close 时才排干），
/// 判据只看**最终盘上有什么**，不看缓冲时机——这是 <c>C362</c> 那条"用内存替身顶 sealed 后端"
/// 的同一处简化，不另登号。
/// </para>
/// <para>
/// <b>上游用两个生命周期（写日志 → 拆掉整个 ctx → 用同一个 root 重挂）只为拿到一个
/// 不属于任何活代理的写所有权。</b> 本仓替身直接把种子写进"盘"再关掉句柄，可观察后果相同：
/// 物理日志存在、没有活写者、恢复必须自己打开写句柄。少一次工厂重建不影响这三条判的任何一格。
/// </para>
/// <para>
/// <b><c>:543</c>（物理尾部撕裂）不在这片。</b> 它要往真实 <c>.jsonl</c> 文件尾部写半个记录、
/// 再让恢复在写打开时截断那条尾巴；那是物理层 <c>TornTruncateTo</c> 的活，
/// 内存替身造不出"半个记录"，而挂真后端要越过 <c>C362</c> 的既有口径。
/// 留到下一片单独定落点，本片不假装打过。
/// </para>
/// </remarks>
public sealed class ResumeRepairTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 一个还活着的代理占着写所有权时，恢复**不能**去崩溃修复它那个开着的回合
    /// （上游 <c>:458</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>"不能补"这一格是这条判据的主体，而它不能用"恢复被拒了"顶替。</b>
    /// 一个先读日志、补完尾巴、<i>再</i>去抢所有权的实现照样会拒绝（并抛同一个错），
    /// 但那份被补过的日志已经写不回去了/或者干脆污染了活代理的世界。所以上游在拒绝之后
    /// 又读了一次物理日志，判它正好是活代理自己写的 <c>['turn/start','turn/end']</c>
    /// ——<b>没有</b>带 <c>interrupted</c> 原因的合成 <c>turn/end</c>。
    /// </para>
    /// <para>
    /// <b>两次 append 中间夹着恢复，顺序本身就是判据。</b> 先只写 <c>turn/start</c>
    /// （一个开着的回合，正是修复算法会去补的形状），恢复被拒之后才由活代理补上正常的
    /// <c>turn/end</c>。反过来写就没有"开着的回合"可判了。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResumeCannotCrashRepairATurnOwnedByALiveAgent()
    {
        var stack = await StartAsync();
        var sessionId = Sid("live-resume-race");
        var first = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });
        var session = Assert.IsType<ReactLoopAgent>(first.Agent).Session;

        // 只写一个 turn/start：这是"崩了一半"的形状，修复算法看见它就会补尾巴。
        session.Append(new TurnStartEvent(1));
        Assert.True(await stack.Sessions.FlushAsync(session));

        var conflict = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(() =>
            stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
            {
                ResumeSessionId = sessionId,
                AgentOptions = Mock,
            }));
        Assert.Contains("already owned by an active write handle", conflict.Message, StringComparison.Ordinal);

        // 活代理自己把回合正常收掉，然后盘上必须**只有**这两条、没有合成的 interrupted 收口。
        session.Append(new TurnEndEvent(1, new CompletedTurnEnd()));
        Assert.True(await stack.Sessions.FlushAsync(session));

        var stored = await ReadStoredAsync(stack, sessionId);
        Assert.Equal<IEnumerable<string>>(["turn/start", "turn/end"], stored.Select(entry => entry.Type));
        var end = Assert.IsType<TurnEndEvent>(stored[1]);
        Assert.IsType<CompletedTurnEnd>(end.Reason);
        await first.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 恢复给一份尾部没闭合的日志补 <c>turn/end</c>，而且**耐久地经句柄写回盘**
    /// （上游 <c>:479</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>三个时点各判一次。</b> ① 恢复之前读盘：只有 <c>turn/start</c>（后端不许在读的时候
    /// 偷偷补）；② 恢复之后读活会话快照：<c>['turn/start','turn/end','session/end-seed']</c>
    /// （内存里也补了，且恢复边界标记在最后）；③ 拆掉句柄之后**再读盘**：同样是那三条，
    /// 且 <c>turn/end</c> 的原因是 <c>interrupted</c>。少了 ③，"修复只在内存里"全绿。
    /// </para>
    /// <para>
    /// <b>原因要按类型判，不要按消息包含判。</b> 上游 <c>toMatchObject({ data: { reason: { kind: 'interrupted' } } })</c>
    /// 对应本仓的 <see cref="InterruptedTurnEnd"/> 事例；<c>completed</c>／<c>forked</c>／
    /// <c>error</c> 都会让"有没有 turn/end"那一格绿，只有类型能把它们分开。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle()
    {
        var stack = await StartAsync();
        var sessionId = Sid("interrupted-resume");
        await SeedStoredAsync(stack, sessionId, InterruptedTurn());

        // ① 物理日志没被修过：后端交回的是"合法但不完整"的那一份。
        Assert.Equal<IEnumerable<string>>(
            ["turn/start"],
            (await ReadStoredAsync(stack, sessionId)).Select(entry => entry.Type));

        var handle = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = sessionId,
            AgentOptions = Mock,
        });

        // ② 活会话里补出来了，而且恢复的边界标记在最后。
        var live = Assert.IsType<ReactLoopAgent>(handle.Agent).Session.SnapshotEvents();
        Assert.Equal<IEnumerable<string>>(
            ["turn/start", "turn/end", "session/end-seed"],
            live.Select(entry => entry.Type));
        Assert.IsType<InterruptedTurnEnd>(Assert.IsType<TurnEndEvent>(live[1]).Reason);

        await handle.Dispose();

        // ③ 盘上也是那三条：修复后缀真的经写句柄追加过。
        var stored = await ReadStoredAsync(stack, sessionId);
        Assert.Equal<IEnumerable<string>>(
            ["turn/start", "turn/end", "session/end-seed"],
            stored.Select(entry => entry.Type));
        Assert.IsType<InterruptedTurnEnd>(Assert.IsType<TurnEndEvent>(stored[1]).Reason);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 恢复给一个被中断的工具调用补齐三层收口（<c>tool/result</c>／<c>step/end</c>／
    /// <c>turn/end</c>），一整批连续落盘且合成结果引用那条 <c>tool/call</c> 的序号
    /// （上游 <c>:504</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>序号连续是这一条的眼睛。</b> 上游同时判类型数组 <c>[8 条]</c> 与
    /// <c>seq == [0..7]</c>：一个把修复后缀写进内存、却在落盘时漏了一条的实现，
    /// 只在后一格红；一个重排了收口顺序的实现，只在前一格红。
    /// </para>
    /// <para>
    /// <b><c>sourceEventSeqs: [3]</c> 与 <c>TOOL_OUTCOME_UNKNOWN</c> 是"为什么补"的答案。</b>
    /// 前者把合成结果钉在**那条被记录的 <c>tool/call</c>** 上（不是助手声明的那条），
    /// 后者区分"结果不明"（可能已有副作用，重试要谨慎）与"从没开始过"。
    /// 只判"有 <c>tool/result</c>"会让补成一条空结果的实现绿。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResumeClosesAnInterruptedToolCallDurably()
    {
        var stack = await StartAsync();
        var sessionId = Sid("interrupted-tool-resume");
        await SeedStoredAsync(stack, sessionId, InterruptedToolCall());

        var handle = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = sessionId,
            AgentOptions = Mock,
        });
        await handle.Dispose();

        var stored = await ReadStoredAsync(stack, sessionId);
        Assert.Equal<IEnumerable<string>>(
        [
            "turn/start", "step/start", "assistant/message", "tool/call",
            "tool/result", "step/end", "turn/end", "session/end-seed",
        ], stored.Select(entry => entry.Type));
        Assert.Equal<IEnumerable<long>>([0, 1, 2, 3, 4, 5, 6, 7], stored.Select(entry => entry.Seq.Value));

        var result = Assert.IsType<ToolResultEvent>(stored[4]);
        Assert.Equal<IEnumerable<long>>([3], result.SourceEventSeqs!.Select(seq => seq.Value));
        Assert.Equal(SessionRecoveryCodes.ToolOutcomeUnknown, result.Error?.Code);
        Assert.IsType<InterruptedTurnEnd>(Assert.IsType<TurnEndEvent>(stored[6]).Reason);
        await stack.Loop.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>一份"崩在回合中间"的物理日志：只有 <c>turn/start</c>。</summary>
    private static SessionEvent[] InterruptedTurn() =>
    [
        new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
    ];

    /// <summary>一份"崩在工具调用中间"的物理日志：助手声明了调用、调用被记下、结果没落盘。</summary>
    private static SessionEvent[] InterruptedToolCall() =>
    [
        new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
        new StepStartEvent(1, 1) { Seq = new SessionSeq(1), Time = 1 },
        new AssistantMessageEvent(
            1,
            1,
            Messages.CreateAssistantMessage(
                [new ToolCallBlock(new ToolCallId("call-1"), "bash", "{}")],
                "mock",
                "mock"),
            [])
        {
            Seq = new SessionSeq(2),
            Time = 2,
            SurfaceOp = SurfaceOp.Append,
        },
        new ToolCallEvent(1, 1, new ToolCallId("call-1"), "bash", "{}")
        {
            Seq = new SessionSeq(3),
            Time = 2,
        },
    ];

    /// <summary>把一个已存在的物理日志种到盘上，然后关掉句柄（等价于上游 <c>seedStoredSession</c>）。</summary>
    private static async Task SeedStoredAsync(Stack stack, SessionId id, IReadOnlyList<SessionEvent> events)
    {
        var session = stack.Sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync(events);
        await handle.CloseAsync();
    }

    /// <summary>用一个**读**句柄读回物理日志（等价于上游 <c>readStoredEvents</c>）。</summary>
    private static async Task<IReadOnlyList<SessionEvent>> ReadStoredAsync(Stack stack, SessionId id)
    {
        var read = await stack.Backend.OpenAsync(id, SessionAccess.Read);
        var result = await read.ReadAsync();
        await read.CloseAsync();
        return result.Events;
    }

    /// <summary>装好的栈。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        ScriptedPersistence Backend);

    /// <summary>装一整套服务、一个内存后端与一份空配置的工厂。</summary>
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

    /// <summary>立刻说一句话然后正常收尾的假适配器（这三条都不跑回合）。</summary>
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
    /// 内存持久化后端：物理日志、写所有权、活事件路由。
    /// </summary>
    /// <remarks>
    /// <b><c>ReadAsync</c> 绝不补尾巴。</b> 这是这一片最要紧的一条替身承诺：
    /// 若替身在读的时候把 <c>turn/end</c> 补出来，":458 不许补"与":479 恢复才补"
    /// 两条判据会一起失去判别力——它们会分不清补出来的那条是谁写的。
    /// </remarks>
    private sealed class ScriptedPersistence : SessionPersistence
    {
        private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FakeHandle> _writers = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public ScriptedPersistence(Context ctx)
            : base(ctx)
        {
            // 真后端（JsonlBackend）把活事件排进写者、在 flush／close 时排干。
            // 这里直接落盘（C362 的替身简化：判据只看最终盘上有什么）。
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

                _sessions[header.Id.Value] = new Entry(header, inheritedEventCount ?? new SessionLogOffset(0));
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

                // ⚠️ 所有权排在物化之前：create 那一刻就占写权，与落没落盘无关（§242 的教训）。
                if (access == SessionAccess.Write && _writers.TryGetValue(id.Value, out var owner) && !owner.Closed)
                {
                    throw new SessionAlreadyOwnedException(id);
                }

                if (!entry.Materialized)
                {
                    throw new SessionPersistenceNotFoundException(id);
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

            public bool Materialized { get; set; }
        }

        /// <summary>一条打开通道：读一律给**物理日志**，写负责追加与释放所有权。</summary>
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

                    return Task.FromResult(new SessionHandleReadResult(SessionSeedEventState.Detached, events.ToList()));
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
                    _entry.Materialized = true;
                }

                return Task.CompletedTask;
            }

            /// <inheritdoc />
            public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

            /// <inheritdoc />
            public Task CloseAsync()
            {
                Closed = true;
                lock (_owner._gate)
                {
                    if (_owner._writers.TryGetValue(Id.Value, out var owner) && ReferenceEquals(owner, this))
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
