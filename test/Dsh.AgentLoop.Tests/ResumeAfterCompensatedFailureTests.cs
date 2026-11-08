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
/// 一份<b>已补偿且末回合闭合</b>的调度失败日志被 <c>AgentLoop.ResumeAsync</c>
/// 真入口读回来之后，下一趟请求仍按模型顺序接续那份历史
/// （上游 <c>packages/core/agent-loop/tests/resume.spec.ts</c> 的
/// <c>it.each(['resume','fork'])</c> <c>:979</c> 的 <b>resume 档</b>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第二十五次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §306 收下 <c>:979</c> 的 <b>fork 档</b> 时，顺手写了一句「上游的 <c>resume</c>
/// 档不在本片：本仓 <c>ResumeAsync</c> 的 <c>InterruptedTurnClosers</c> 只在末回合
/// 未闭合时补，而调度失败已落下 <c>turn/end</c> ⇒ 那一档是真落差」。
/// <b>⚠️ 这句把「本仓不补」误当成了「不可落」。</b> 逐格核到上游：
/// <c>stored = readStoredEvents(next, sessionId)</c> 读到的<b>本来就是已补偿日志</b>
/// —— 两条 <c>tool/result</c> 由步主在调度失败当场补好，末条是
/// <c>turn/end / error / UNKNOWN / scheduler prepare failed</c>。
/// <c>resume</c> 档<b>根本不需要</b> <c>ResumeAsync</c> 再补一次；它只需要把那份物理日志
/// <b>读回来</b>、重放、再跑下一趟。⇒ <b>「补偿落点不同」≠「补偿结果不可观察」</b>，
/// §306 用这句话推翻过 fork 档，却在同一片里把它压住的 resume 档重新挡了回去。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>SchedulerFailureForkRecoveryTests</c>（§306，fork 档）用的是
/// <c>SessionForkSeed.Build</c> ＋ <c>SessionStore.Create(seed)</c> ＋
/// <c>new ReactLoopAgent(...)</c> 的<b>离线重放</b>，全程没有
/// <c>AgentLoop.ResumeAsync</c>、没有 <c>SessionPersistence</c> 写所有权／冷读、
/// 没有 <c>AgentRegistry</c> 公告、没有 <c>AgentHandle.Dispose</c>；
/// ② <c>ResumeRepairTests</c>（上游 <c>:458</c>／<c>:479</c>／<c>:504</c>）三条判的是
/// <b>末回合未闭合</b>要补 <c>InterruptedTurnClosers</c>，本片是<b>末回合已闭合</b>
/// <b>不许再补</b> —— 方向相反正是独立观察点（§302）；
/// ③ <c>ResumeRoundTripTests</c>／<c>PhysicalResumeTests</c> 判的是头／公告／修复后缀／
/// 撕裂尾部，从不判「已补偿的两条 <c>tool/result</c> 与下一趟请求的六项历史」；
/// ④ <c>ForkedToolHistoryRequestTests</c>（§292／§293）五档切口全是正常工具结果，
/// 不注入调度失败、不判两个补偿码。⇒ <b>离线重放判过 ≠ 真入口判过</b>，
/// 全仓没有「物理已补偿日志 → <c>ResumeAsync</c> 冷读 → <c>RestoredSessionOptions.Seed</c>
/// 重放 → <c>SessionStartSource.Resume</c> 发布 → 下一趟请求六项历史」这一条链。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>persistentHarness</c>／<c>mountPersistentHarness(root, ...)</c> 两个生命周期
/// ⇒ 本仓 <c>ScriptedPersistence</c> 内存后端 ＋ <c>AgentLoop</c> 真入口
/// （与 <c>ResumeRepairTests</c> 同款，<c>C362</c> 的既有口径）；
/// <c>readStoredEvents</c> ⇒ <c>ReadStoredAsync</c> 的读句柄；
/// <c>ctx.agents.resume({resumeSessionId})</c> ⇒
/// <c>AgentRegistry.ResumeAsync(ctx, new ResumeAgentOptions {...})</c>；
/// <c>nextAdapter.requests[0].messages.flatMap(...)</c> ⇒
/// 逐消息压成 <c>user:</c>／<c>call:</c>／<c>result:</c> 序列再逐位比；
/// <c>reopened.slice(0, stored.length)).toEqual(stored)</c> ⇒
/// 按本仓 §292／§294／§305／§306 惯例逐位比事件 <c>Type</c> ＋ <c>Seq</c>，
/// 两个补偿码与六项历史另由 T1／T2 逐字钉住。
/// ⚠️ 两条 <c>tool/result</c> 在本仓由 <c>SessionRepair.Results()</c>
/// （§306 已证）在 fork／恢复边界补出，上游由步主当场补出 ⇒
/// 本片把那份<b>已补偿的物理日志</b>直接种到盘上，是夹具写法的等价物，
/// 不冒充「本仓调度失败当场会补」，不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 每条都配「恢复真的走通了」的正对照
/// （活代理存在、状态 Idle、冷读真的发生过）、零 <c>agent/error</c>、
/// <c>handle.Dispose()</c> 之后盘上日志仍在、下一趟真的把 <c>continue</c>
/// 送进请求并收敛。<b>否定断言必配成功路径正对照</b>（§297／§302／§304／§305／§306）：
/// 只判「没有多余的 closer」时「整条恢复链被废掉」也会绿 ⇒ 下一趟必须真的跑完 turn 2。
/// </para>
/// </remarks>
public sealed class ResumeAfterCompensatedFailureTests
{
    private const string FailureText = "scheduler prepare failed";
    private const string FirstPrompt = "try tools";
    private const string ContinuePrompt = "continue";

    private static readonly ToolCallId Started = new("started");
    private static readonly ToolCallId Pending = new("pending");

    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    private static SessionId Sid(string value) => new(value);

    /// <summary>
    /// T1：<c>ResumeAsync</c> 读一份已补偿且末回合闭合的物理日志，<b>不再补任何 closer</b>；
    /// 活会话前缀逐位等于 <c>stored</c>，两个补偿码按模型顺序，末条是逐字的
    /// <c>ErrorTurnEnd(UNKNOWN)</c>；盘上仍在（上游 <c>stored</c> 那两格）。
    /// </summary>
    [Fact]
    public async Task AResumeOfACompensatedFailureInheritsTheStoredLogWithoutExtraClosers()
    {
        var stack = await StartAsync();
        var id = Sid("compensated-failure");
        var stored = CompensatedFailureLog();
        await SeedStoredAsync(stack, id, stored);

        Assert.Equal<IEnumerable<string>>(
            stored.Select(entry => entry.Type),
            (await ReadStoredAsync(stack, id)).Select(entry => entry.Type));

        var handle = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        var live = Assert.IsType<ReactLoopAgent>(handle.Agent);

        // 上游 `stored.filter(tool/result).map([callId, code])` 的两格，逐字。
        var results = live.Session.SnapshotEvents().OfType<ToolResultEvent>().ToList();
        Assert.Equal<IEnumerable<string>>(
            [$"{Started.Value}|{SessionRecoveryCodes.ToolOutcomeUnknown}",
             $"{Pending.Value}|{SessionRecoveryCodes.ToolNotStarted}"],
            results.Select(entry => $"{entry.Message.ToolCallId.Value}|{entry.Error?.Code}"));

        // 正对照：恢复真的走通了；且末回合已闭合 ⇒ 一条合成 closer 都不许补。
        // ⚠️ 这里只做 ResumeAsync、不发 Followup，所以各边界恰好是 stored 里那一条；
        // 写成 2 会把「又跑了一回合」的形状混进来（首跑实测只有 1 条）。
        var log = live.Session.SnapshotEvents().ToList();
        Assert.Equal(stored.Length, log.Take(stored.Length).Count());
        Assert.Equal<IEnumerable<string>>(
            stored.Select(entry => entry.Type),
            log.Take(stored.Length).Select(entry => entry.Type));
        Assert.Single(log.OfType<StepStartEvent>());
        Assert.Single(log.OfType<StepEndEvent>());
        Assert.Single(log.OfType<TurnStartEvent>());
        Assert.Single(log.OfType<TurnEndEvent>());
        Assert.DoesNotContain(
            log.OfType<TurnEndEvent>(),
            entry => entry.Reason is InterruptedTurnEnd or ForkedTurnEnd);

        var failed = Assert.IsType<ErrorTurnEnd>(
            Assert.IsType<TurnEndEvent>(log[stored.Length - 1]).Reason);
        Assert.Equal(FailureText, failed.Error.Message);
        Assert.Equal(LlmErrorCodes.Unknown, failed.Error.Code);

        // 唯一的后缀是普通恢复标记（不是 fork 的 Inherited 标记）。
        var marker = Assert.IsType<SessionEndSeedEvent>(log[stored.Length]);
        Assert.False(marker.Inherited);
        Assert.Equal(stored.Length + 1, log.Count);

        await handle.Dispose();
        Assert.Equal<IEnumerable<string>>(
            stored.Select(entry => entry.Type),
            (await ReadStoredAsync(stack, id)).Take(stored.Length).Select(entry => entry.Type));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// T2：恢复出来的活代理下一趟请求按模型顺序接续那份已补偿历史
    /// （上游 <c>nextAdapter.requests[0].messages.flatMap(...)</c> 六项逐字）。
    /// </summary>
    [Fact]
    public async Task AResumedAgentContinuesTheCompensatedHistoryIntoTheNextRequest()
    {
        var stack = await StartAsync();
        var id = Sid("compensated-history");
        await SeedStoredAsync(stack, id, CompensatedFailureLog());

        var handle = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        var live = Assert.IsType<ReactLoopAgent>(handle.Agent);

        live.Followup(Messages.CreateUserMessage([new TextBlock(ContinuePrompt)]));
        await WaitBoundedAsync(live.WhenIdleAsync());

        var request = Assert.Single(stack.Adapter.Requests);
        Assert.Equal<IEnumerable<string>>(
            ["user:try tools", "call:started", "call:pending", "result:started",
             "result:pending", "user:continue"],
            History(request));

        // 正对照：模型真的回过一趟、助手文本真的落盘、没有把失败重报一遍。
        Assert.Equal(AgentStatus.Idle, live.Status);
        Assert.Empty(stack.Errors);
        Assert.Contains(
            live.Session.SnapshotEvents().OfType<AssistantMessageEvent>(),
            entry => entry.Message.Content.OfType<TextBlock>()
                .Any(block => block.Text == "continued after failure"));

        await handle.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// T3：下一趟把会话收在 <c>turn 2 / completed</c>，两条补偿结果仍在、
    /// 序号连续，拆卸之后盘上日志逐位保住（上游 <c>reopened</c> 三格）。
    /// </summary>
    [Fact]
    public async Task AResumedSessionClosesTurnTwoAndKeepsBothCompensatedResults()
    {
        var stack = await StartAsync();
        var id = Sid("compensated-turn-two");
        var stored = CompensatedFailureLog();
        await SeedStoredAsync(stack, id, stored);

        var handle = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        var live = Assert.IsType<ReactLoopAgent>(handle.Agent);
        live.Followup(Messages.CreateUserMessage([new TextBlock(ContinuePrompt)]));
        await WaitBoundedAsync(live.WhenIdleAsync());
        await handle.Dispose();

        var reopened = (await ReadStoredAsync(stack, id)).ToList();
        Assert.Equal<IEnumerable<string>>(
            stored.Select(entry => entry.Type),
            reopened.Take(stored.Length).Select(entry => entry.Type));
        Assert.Equal<IEnumerable<long>>(
            Enumerable.Range(0, reopened.Count).Select(index => (long)index),
            reopened.Select(entry => entry.Seq.Value));

        var results = reopened.OfType<ToolResultEvent>().ToList();
        Assert.Equal(2, results.Count);
        Assert.Equal<IEnumerable<string>>(
            [$"{Started.Value}|{SessionRecoveryCodes.ToolOutcomeUnknown}",
             $"{Pending.Value}|{SessionRecoveryCodes.ToolNotStarted}"],
            results.Select(entry => $"{entry.Message.ToolCallId.Value}|{entry.Error?.Code}"));

        var endings = reopened.OfType<TurnEndEvent>().ToList();
        Assert.Equal(new List<long> { 1, 2 }, endings.Select(entry => entry.Turn).ToList());
        Assert.IsType<ErrorTurnEnd>(endings[0].Reason);
        Assert.IsType<CompletedTurnEnd>(endings[1].Reason);
        Assert.IsType<TurnEndEvent>(reopened[^1]);
        await stack.Loop.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 上游 <c>stored</c>：一个已补偿且末回合闭合的调度失败回合。
    /// 两条结果由 <c>SessionRepair.Results()</c> 的形状给出（§306 已证），
    /// 末条是逐字的 <c>ErrorTurnEnd(UNKNOWN / scheduler prepare failed)</c>。
    /// </summary>
    /// <returns>序号从 0 连续的物理日志。</returns>
    private static SessionEvent[] CompensatedFailureLog() =>
    [
        new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
        new StepStartEvent(1, 1) { Seq = new SessionSeq(1), Time = 1 },
        new UserMessageEvent(Messages.CreateUserMessage([new TextBlock(FirstPrompt)]))
        {
            Seq = new SessionSeq(2),
            Time = 1,
            SurfaceOp = SurfaceOp.Append,
        },
        new AssistantMessageEvent(
            1,
            1,
            Messages.CreateAssistantMessage(
                [new ToolCallBlock(Started, "probe", "{}"),
                 new ToolCallBlock(Pending, "probe", "{}")],
                "mock",
                "mock"),
            [])
        {
            Seq = new SessionSeq(3),
            Time = 1,
            SurfaceOp = SurfaceOp.Append,
        },
        new ToolCallEvent(1, 1, Started, "probe", "{}")
        {
            Seq = new SessionSeq(4),
            Time = 1,
        },
        CompensatedResult(Started, 5, started: true),
        CompensatedResult(Pending, 6, started: false),
        new StepEndEvent(1, 1) { Seq = new SessionSeq(7), Time = 1 },
        new TurnEndEvent(1, new ErrorTurnEnd(new LlmFailure(FailureText, LlmErrorCodes.Unknown)))
        {
            Seq = new SessionSeq(8),
            Time = 1,
        },
    ];

    /// <summary>造一条与 <c>SessionRepair.Results()</c> 同形的补偿结果。</summary>
    /// <param name="callId">它回答的调用。</param>
    /// <param name="seq">落盘序号。</param>
    /// <param name="started">是否落过 <c>tool/call</c>。</param>
    /// <returns>结果事件。</returns>
    private static ToolResultEvent CompensatedResult(ToolCallId callId, long seq, bool started) =>
        new(
            1,
            1,
            new ToolResultMessage(
                new MessageId($"compensated-{callId.Value}-{seq}"),
                [new TextBlock(started ? "outcome unknown" : "not started")],
                callId,
                isError: true),
            started
                ? new ToolResultError("ToolOutcomeUnknownError", SessionRecoveryCodes.ToolOutcomeUnknown)
                : new ToolResultError("ToolNotStartedError", SessionRecoveryCodes.ToolNotStarted))
        {
            Seq = new SessionSeq(seq),
            Time = 1,
            SurfaceOp = SurfaceOp.Append,
            SourceEventSeqs = started ? [new SessionSeq(4)] : null,
        };

    /// <summary>把一个已存在的物理日志种到盘上，然后关掉写句柄。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="id">会话 id。</param>
    /// <param name="events">物理日志。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task SeedStoredAsync(
        Stack stack,
        SessionId id,
        IReadOnlyList<SessionEvent> events)
    {
        var session = stack.Sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync(events);
        await handle.CloseAsync();
    }

    /// <summary>用一个<b>读</b>句柄读回物理日志（等价上游 <c>readStoredEvents</c>）。</summary>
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

    /// <summary>装好的一套。</summary>
    /// <param name="Ctx">上下文。</param>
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

    /// <summary>把一整趟请求压成上游那六项历史序列。</summary>
    /// <param name="request">请求。</param>
    /// <returns>扁平序列。</returns>
    private static List<string> History(GenerateOptions request) =>
        request.Messages.SelectMany(message => message switch
        {
            ToolResultMessage tool => new[] { $"result:{tool.ToolCallId.Value}" },
            _ => message.Content.SelectMany(block => block switch
            {
                ToolCallBlock call => new[] { $"call:{call.Id.Value}" },
                TextBlock text when message.Role == "user" => new[] { $"user:{text.Text}" },
                _ => [],
            }).ToArray(),
        }).ToList();

    /// <summary>上游 <c>MockAdapter([textResponse('continued after failure')])</c> 的等价物。</summary>
    private sealed class ScriptedAdapter : LlmAdapter
    {
        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            Yield(options);

        /// <summary>记下请求，再交一趟普通文本回复。</summary>
        /// <param name="options">请求。</param>
        /// <returns>异步流。</returns>
        private async IAsyncEnumerable<StreamChunk> Yield(GenerateOptions options)
        {
            lock (Requests)
            {
                Requests.Add(options);
            }

            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, "continued after failure");
            yield return new BlockEndChunk(0, new TextBlock("continued after failure"));
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask;
        }
    }

    /// <summary>
    /// 内存持久化后端：物理日志、写所有权、活事件路由
    /// （与 <c>ResumeRepairTests</c> 同款，<c>C362</c> 的既有口径）。
    /// </summary>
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
