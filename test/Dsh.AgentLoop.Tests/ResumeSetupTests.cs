namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 恢复路径上的 <c>setup</c> 事务：没落定之前不发布、失败之后不留身份
/// （上游 <c>resume.spec.ts</c> 的 <c>:621</c>／<c>:721</c>／<c>:749</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这三条不是 <c>AgentLoopFactoryTests</c> 里那一组的重复。</b> 那一份对应
/// <c>scope-lifecycle.spec.ts</c> 的 <b>create</b> 路径；这里每一条都从
/// <c>ResumeAgentOptions.Setup</c> 进去，先经 <c>ResumeWithCoreAsync</c> 拿写所有权、
/// 冷读物理日志、补 <c>session/end-seed</c> 后缀，<b>然后</b>才轮到 <c>SetupAndPublishAsync</c>。
/// 装配回调在恢复核心与通用装配之间那一道缝上；同一段代码走 create 时没有前面那半条路，
/// 于是「恢复失败之后写句柄有没有放掉、同 id 能不能立刻再恢复一次」只有这里能钉。
/// </para>
/// <para>
/// <b>⚠️ §378 时效标注</b>：这里原先写「<c>:621</c> 的顺序表照 <c>C361</c> 的口径写六格，
/// 不是上游的七格」—— 上游期望里有 <c>setup-listener:session/created</c>，而本仓
/// <c>SessionStore</c> 的作用域载体按存储自己的作用域铸，代理作用域是它的子作用域，
/// 于是那条会话公告路由不进代理世界。按 §337 保留作历史：用户已授权对称化，
/// <c>SessionStore.Enter</c> 的 carrier 键改由发起 enter 的 caller 决定、工厂传
/// <c>agent.Ctx</c>，两条公告按同一个 agent 键路由 ⇒ <b>恢复路径的顺序表也回到上游七格</b>。
/// </para>
/// <para>
/// <b>替身用内存日志，不挂真后端。</b> 这三条判的是装配顺序与事务回滚，不是物理字节；
/// 上游 <c>persistSession</c> 那份「两条平衡事件」的播种在这里由
/// <see cref="SeedAsync"/> 经 <c>sessionPersistence</c> 接缝写入，可观察后果相同
/// （物理日志存在、没有活写者、恢复必须自己打开写句柄）。这是 <c>C362</c> 的同一处简化，
/// 与 §244 那条「没有任何替换点需求就必须挂真后端」不矛盾：本片没有物理层断言。
/// </para>
/// </remarks>
public sealed class ResumeSetupTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 恢复在装配没落定之前两个对象都不发布；落定之后按提交 → 会话 → 代理的顺序公告
    /// （上游 <c>:621</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上游两处断言逐字照抄：门闩没开时 <c>expect(order).toEqual(['setup:start'])</c>
    /// 且两个注册表都查不到；门闩开了以后 <c>expect(order).toEqual([...])</c>。
    /// 顺序表按 <c>C361</c> 少一格（见类头注）。
    /// </para>
    /// <para>
    /// <b>装配里那句 <c>toHaveLength(3)</c> 是恢复独有的。</b> 上游注释：两条持久化事件
    /// 加上 end-seed 标记。本仓的 <c>AppendUnstoredSuffixAsync</c> 在恢复核心
    /// （<c>ResumeWithCoreAsync</c>）里、<b>进入 setup 之前</b>就跑过一次——
    /// 若把它挪到发布之后，这一格先红，顺序表还来不及绿。
    /// </para>
    /// <para>
    /// <b>⚠️ 本仓补一格 <c>SessionStartSource.Resume</c>。</b> 上游 <c>:621</c> 只判顺序，
    /// 不判公告里的起点；那一格是隔壁 <c>:599</c> 的 resume 那一半。补在这里是因为
    /// 「恢复却公告成 startup」在顺序表上完全看不出来，而本片的发布顺序监听器正好
    /// 已经拿到载荷。<b><c>:599</c> 整条仍未一比一落</b>（它是 create/resume 两个生命周期
    /// 的对比），本片不假装覆盖过它。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder()
    {
        var stack = await StartAsync();
        var id = Sid("resume-setup-success");
        await SeedAsync(stack, id);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        _ = stack.Ctx.On(SessionStore.CreatedEvent, args =>
        {
            var session = (Session)args[0]!;
            Assert.Same(session, stack.Sessions.Get(session.Id));
            Assert.Same(session, stack.Agents.Get(id)?.Session);
            order.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, args =>
        {
            var payload = (AgentCreatedPayload)args[0]!;
            Assert.Equal(AgentStatus.Idle, payload.Agent.Status);
            payload.Agent.Cancel(new UserAgentCancel());
            // 本仓补：上游 `:599` 的 resume 那一半。`:621` 只判顺序，不判起点；
            // 少了这一格，"恢复却公告成 startup"在顺序表上完全看不出来。
            Assert.Equal(SessionStartSource.Resume, payload.Source);
            order.Add("agent/created");
            return null;
        });

        var resuming = stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
            Setup = async (agentCtx, agent) =>
            {
                Assert.Equal(id, agent.Id);
                Assert.Equal(3, Assert.IsType<ReactLoopAgent>(agent).Session.SnapshotEvents().Count);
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
                order.Add("setup:start");
                setupStarted.TrySetResult();
                await gate.Task;
                order.Add("setup:end");
                return AgentSetups.Commit(() =>
                {
                    Assert.Null(stack.Agents.Get(id));
                    Assert.Null(stack.Sessions.Get(id));
                    order.Add("setup:commit");
                });
            },
        });

        await Promptly(setupStarted.Task);
        Assert.Null(stack.Agents.Get(id));
        Assert.Null(stack.Sessions.Get(id));
        Assert.Equal(["setup:start"], order);

        gate.TrySetResult();
        await Promptly(resuming);
        var handle = await resuming;
        // ⚠️ §378：原先这里写着「C361：上游多一格，本仓结构上收不到」；对称化后
        // 恢复路径与 create 路径共用同一个发布闭包，第七格与上游逐字一致。
        Assert.Equal(
        [
            "setup:start",
            "setup:end",
            "setup:commit",
            "session/created",
            "setup-listener:session/created",
            "agent/created",
            "setup-listener:agent/created",
        ], order);

        await handle.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 恢复的装配回调抛错时不发布任何公告、拆掉未发布的世界、放掉那个身份
    /// （上游 <c>:721</c>）。
    /// </summary>
    /// <remarks>
    /// <b>最后一格「同一个 id 还能再恢复一次」是这条判据的眼睛。</b> 只判"抛了"会让一个
    /// 把未发布会话或写所有权留在注册表里的实现全绿——残留要到下一次同 id 恢复才显形，
    /// 而且报的是一句和真因无关的话。
    /// </remarks>
    [Fact]
    public async Task ResumeSetupRejectionPublishesNothingUnwindsAndReleasesIdentity()
    {
        var stack = await StartAsync();
        var id = Sid("resume-setup-reject");
        await SeedAsync(stack, id);
        var published = new List<string>();
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            published.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            published.Add("agent/created");
            return null;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
            {
                ResumeSessionId = id,
                AgentOptions = Mock,
                Setup = async (_, _) =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("resume setup failed");
                },
            }));
        Assert.Equal("resume setup failed", error.Message);

        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(id));
        Assert.Null(stack.Sessions.Get(id));

        var retry = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        await retry.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 恢复的<b>提交</b>回调抛错时同样不发布、放掉身份，还能立刻重试（上游 <c>:749</c>）。
    /// </summary>
    /// <remarks>
    /// <b>与 <c>:721</c> 的分界是"错发生在哪儿"。</b> 装配回调在
    /// <c>AbortRaces.RaceAsync</c> 里等、提交回调在它返回之后由
    /// <c>setupCommit?.Commit()</c> 同步调用；两条失败路径都要穿过
    /// <c>InitializeAgentAsync</c> 的回滚，但只有这一条能钉住"提交也算装配期内"。
    /// 一个把 <c>Commit()</c> 挪到发布之后的实现会在这里红。
    /// </remarks>
    [Fact]
    public async Task ResumeSetupCommitRejectionPublishesNothingAndReleasesIdentity()
    {
        var stack = await StartAsync();
        var id = Sid("resume-setup-commit-reject");
        await SeedAsync(stack, id);
        var published = new List<string>();
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            published.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            published.Add("agent/created");
            return null;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
            {
                ResumeSessionId = id,
                AgentOptions = Mock,
                Setup = AgentSetups.Sync(
                    (_, _) => { },
                    AgentSetups.Commit(() => throw new InvalidOperationException("resume setup commit failed"))),
            }));
        Assert.Equal("resume setup commit failed", error.Message);

        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(id));
        Assert.Null(stack.Sessions.Get(id));

        var retry = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        await retry.Dispose();
        await stack.Loop.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>让"挂住"变成一条失败的断言，而不是等整轮超时（上游 <c>promptly</c>）。</summary>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, winner);
        await task;
    }

    /// <summary>等价于上游 <c>persistSession</c>：两条平衡事件，是最小的可恢复日志。</summary>
    private static async Task SeedAsync(Stack stack, SessionId id)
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

    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        ScriptedPersistence Backend);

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
        _ = llm.RegisterAdapter(["mock"], new TextAdapter("next"));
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

    /// <summary>立刻说一句话然后正常收尾的假适配器（本片不跑回合）。</summary>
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
    /// <b>ReadAsync 给的是未经语义修复的物理日志</b>，与 §243 的替身同形。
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

                // 所有权排在物化之前（§242 的教训）：create 那一刻就占写权。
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
