namespace Dsh.AgentLoop.Tests;

using System.Reflection;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 拆解的**结局**：关闭失败要拒绝、两条收尾失败要合成一条、放掉写所有权之后能再拿回来
/// （上游 <c>resume.spec.ts</c> 的 <c>:192</c>／<c>:220</c>／<c>:240</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一节判的是"拒绝之后世界是什么样子"，不是"有没有拒绝"。</b> §241 判的是回滚里
/// 那次关不掉**不许盖住主因**；这里反过来：拆解自己就是主因，于是那次关不掉必须被
/// 交到调用方手上（<c>:192</c>），而两条收尾失败要**合成一条**、并且**按发生顺序**排
/// （<c>:220</c>）。
/// </para>
/// <para>
/// <b>三条判据都在"拒绝之后"接着往下断言。</b> 上游的措辞是 "releases the registries,
/// <b>then</b> rejects disposal"：注册表先放、才轮到拒绝。一个先抛后拆的实现在
/// "有没有抛"上照样绿，只在 <c>agents.get</c>／<c>sessions.get</c>／重开这三格上红。
/// </para>
/// <para>
/// <b>一条替换点（`C366`）。</b> 上游 <c>:220</c> 用
/// <c>vi.spyOn(machine.scope, 'dispose').mockRejectedValue(...)</c> 造出一条"机器层"失败。
/// 本仓 <see cref="Scope"/> 是 <c>sealed</c> 类、<see cref="Scope.DisposeAsync"/> 是**非虚**
/// 方法，<c>ReactLoopAgent.Scope</c> 又是只读字段 ⇒ 没有替换点。改法：把这个作用域的
/// 销毁记忆（私有字段 <c>_disposing</c>）塞成一条**已失败的 <see cref="Task"/>**——
/// 那正是 <c>mockRejectedValue</c> 在 JS 上做到的事（替换一个<b>被提供的对象</b>的行为，
/// 不是给生产代码开测试口子）。判据本身与上游逐字一致：聚合类型、那句消息、内层两条的**顺序**。
/// 字段名对不上会当场炸（见 <see cref="FailScopeDisposal"/>），不会静默变成一条没有机器层
/// 失败的普通拒绝。
/// </para>
/// </remarks>
public sealed class DisposalOutcomeTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 最后一次关句柄失败时，拆解仍然先跑到静默再拒绝：注册表放掉了，写所有权也真的放掉了
    /// （上游 <c>:192</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>"放掉了"这一格用的是重开报 <c>not found</c>，不是"重开报所有权冲突"。</b>
    /// 这两句是两种完全不同的世界：报 <c>already owned</c> 说明那次真正的关闭**没跑**
    /// （mock 只抛了、没关），报 <c>not found</c> 才说明关闭跑过（所有权放掉）而日志
    /// 从来没落过盘（这个会话等于没发生过）。上游把它写成
    /// "the never-flushed session reports absence, not an ownership conflict"，
    /// 一个"抛之前就把异常扔出去"的实现两句都绿——所以这两格必须都断言。
    /// </para>
    /// <para>
    /// <b>替身在这里必须守信：<c>create</c> 只登记、第一次成功追加才物化。</b> 少了这条，
    /// 一个"没物化也算存在"的替身会让 <c>not found</c> 永远绿（§237 的教训第二次）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ARejectingFinalWriterCloseReleasesTheRegistriesThenRejectsDisposal()
    {
        var stack = await StartAsync();
        var sessionId = Sid("drain-close-fails");
        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });

        var stored = Assert.Single(stack.Backend.Writers(sessionId));
        stack.Backend.CloseFailure = new InvalidOperationException("close exploded");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => handle.Dispose());

        // 单条失败**原样**交给调用方：不包一层、不换成聚合。
        Assert.Equal("close exploded", failure.Message);
        Assert.True(stored.CloseCalls > 0, "the real close must run even though the fake throws afterwards");

        // 拒绝之后：两个注册表都空了，所有权也放掉了（重开报 not found，不是所有权冲突）。
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));
        var reopened = await Assert.ThrowsAsync<SessionPersistenceNotFoundException>(
            () => stack.Backend.OpenAsync(sessionId, SessionAccess.Write));
        Assert.Contains(sessionId.Value, reopened.Message, StringComparison.Ordinal);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 机器层的拆解失败与关闭失败合成**一条**拒绝，消息钉住，内层按发生顺序排——
    /// 机器层在前、关闭在后（上游 <c>:220</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>顺序不是装饰。</b> 那条 <c>failures</c> 列表的顺序**就是源码里三个 <c>try</c> 块的
    /// 顺序**（等发布 → 拆作用域 → 关句柄）。把关闭那一段往前挪会在这里红，而在
    /// "两条都进聚合了吗"这种只看条数的地方绿。
    /// </para>
    /// <para>
    /// <b>消息是"钉住"的，不是"包含"的。</b> <see cref="AgentLoopAggregateException"/>
    /// 覆写 <see cref="Exception.Message"/> 回到构造时那一句：<see cref="AggregateException"/>
    /// 的带消息构造会把内层消息**追加**进来（<c>agent "x" disposal failed (scope exploded) (close exploded)</c>），
    /// 而用户看得见的那一段诊断是原来那句。上游那句 <c>toContain</c> 在两种实现上都绿，
    /// 所以这一格用 <see cref="Assert.Equal(string, string)"/>。
    /// </para>
    /// <para>
    /// <b>它同时钉住"抛之前先摘干净"。</b> 上游在聚合断言之后还判了一次
    /// <c>agents.get(...)</c> 为空：拒绝对调用方是可见的，但注册表不能因此留下半个代理。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task CombinesAMachineTeardownFailureWithACloseFailureIntoOneRejection()
    {
        var stack = await StartAsync();
        var sessionId = Sid("drain-both-fail");
        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });

        var machine = Assert.IsType<ReactLoopAgent>(handle.Agent);
        FailScopeDisposal(machine.Scope, "scope exploded");
        stack.Backend.CloseFailure = new InvalidOperationException("close exploded");

        var failure = await Assert.ThrowsAsync<AgentLoopAggregateException>(() => handle.Dispose());

        Assert.Equal($"agent \"{sessionId.Value}\" disposal failed", failure.Message);
        Assert.Equal<IEnumerable<string>>(
            ["scope exploded", "close exploded"],
            failure.InnerExceptions.Select(error => error.Message));
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 拆解放掉它那个已存会话的写所有权：同一句 <c>open(write)</c> 在拆解前后是两种结果
    /// （上游 <c>:240</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>两次 <c>open</c> 是这条判据的主体。</b> 前半判"活着的时候独占"（报
    /// <c>already owned by an active write handle</c>），后半判"拆完就还回去"
    /// （成功且 <c>access == write</c>）。只判后半会让一个**从不登记所有权**的实现绿；
    /// 只判前半会让一个**从不放掉所有权**的实现绿。
    /// </para>
    /// <para>
    /// <b>中间那个回合物化日志是必要的。</b> 一个从没跑过回合的会话在后端里"等于没发生过"
    /// （见上一条），于是拆解之后重开报的是 <c>not found</c> 而不是成功——那条路判不到
    /// "放所有权"。上游注释写的就是这个理由："Materialize the log so the session outlives
    /// its creator handle."
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AgentDisposeReleasesWriteOwnershipOfItsStoredSession()
    {
        var stack = await StartAsync();
        var sessionId = Sid("ownership-release");
        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });

        var conflict = await Assert.ThrowsAsync<SessionAlreadyOwnedException>(
            () => stack.Backend.OpenAsync(sessionId, SessionAccess.Write));
        Assert.Contains("already owned by an active write handle", conflict.Message, StringComparison.Ordinal);

        handle.Agent.Followup(Messages.CreateUserMessage([new TextBlock("q")]));
        await Promptly(handle.Agent.WhenIdleAsync());
        await Eventually(() => stack.Backend.IsMaterialized(sessionId) ? stack.Backend : null);

        await handle.Dispose();

        var reopened = await stack.Backend.OpenAsync(sessionId, SessionAccess.Write);
        Assert.Equal(SessionAccess.Write, reopened.Access);
        await reopened.CloseAsync();
        await stack.Loop.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>
    /// 让一个作用域的 <see cref="Scope.DisposeAsync"/> 返回一条**已失败**的任务
    /// （上游 <c>vi.spyOn(machine.scope, 'dispose').mockRejectedValue(...)</c>，`C366`）。
    /// </summary>
    /// <param name="scope">要被"打补丁"的那个作用域。</param>
    /// <param name="message">失败消息。</param>
    /// <remarks>
    /// <b>找不到字段就当场炸。</b> 那正是这条替换点唯一会静默失效的方式：字段改名之后
    /// 一个"什么都没塞进去"的版本会让第二条判据变成"只有关闭失败"，于是聚合断言红——
    /// 但红的原因会指向被测实现而不是夹具。显式抛一句"字段不在了"能省掉那趟追查。
    /// </remarks>
    private static void FailScopeDisposal(Scope scope, string message)
    {
        var field = typeof(Scope).GetField("_disposing", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException(
                "Scope._disposing is gone: the C366 substitution (vi.spyOn(scope,'dispose')) has no landing point");
        field.SetValue(scope, Task.FromException(new InvalidOperationException(message)));
    }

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

    /// <summary>有界地等一个条件成立（上游 <c>vi.waitFor</c>）。</summary>
    /// <returns>那个非空的值。</returns>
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

    /// <summary>给一个可能挂住的等待加界（上游 <c>expect(...).resolves</c> 的兜底）。</summary>
    /// <returns>原任务。</returns>
    private static async Task Promptly(Task task)
    {
        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
        if (!ReferenceEquals(completed, task))
        {
            throw new TimeoutException("the awaited task did not settle within 10s");
        }

        await task.ConfigureAwait(false);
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
    /// 内存持久化后端：写所有权 ＋ 一个**按句柄生效**的关闭失败注入点。
    /// </summary>
    /// <remarks>
    /// <b>物化规则与真后端一致：<c>create</c> 只登记，第一次成功的追加才落盘。</b>
    /// 这是 §241 那个替身留下的同一条要求——它服务的是本文件第一条判据里
    /// "never-flushed session reports absence" 那一格。
    /// </remarks>
    private sealed class ScriptedPersistence : SessionPersistence
    {
        private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FakeHandle> _writers = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public ScriptedPersistence(Context ctx)
            : base(ctx)
        {
            // ⚠️ **活事件要有人接。** 真后端（`JsonlBackend`）把 `session/event` 排进写者的缓冲、
            // 等 `session/flush` 或句柄关闭时排干；没有这条路由，一个跑完的回合在后端里
            // **一条事件都不会有**，于是 `:240` 的"物化"那一步永远等不到——而这个缺口
            // 长得像"被测实现没落盘"。替身把排干提前成"立刻落盘"：判据只看落过没有，
            // 不看缓冲的时机。
            _ = ctx.On(SessionStore.EventEvent, OnLiveEvent);
        }

        /// <summary>每一次关闭都抛这个——<b>先真关，再抛</b>。</summary>
        public Exception? CloseFailure { get; set; }

        /// <summary>这个后端造出来的所有句柄（判据要数关闭次数、找那个写句柄）。</summary>
        public List<FakeHandle> Handles { get; } = [];

        /// <summary>某个会话现在的写句柄们（活着的与已经关掉的都算）。</summary>
        /// <param name="id">会话身份。</param>
        /// <returns>按造出来的顺序。</returns>
        public IReadOnlyList<FakeHandle> Writers(SessionId id) =>
            [.. Handles.Where(handle => handle.Access == SessionAccess.Write && handle.Id.Value == id.Value)];

        /// <summary>这个会话落过盘没有（第一次成功追加之后为真）。</summary>
        /// <param name="id">会话身份。</param>
        /// <returns>落过没有。</returns>
        public bool IsMaterialized(SessionId id)
        {
            lock (_gate)
            {
                return _sessions.TryGetValue(id.Value, out var entry) && entry.Materialized;
            }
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

                // ⚠️ **所有权排在物化之前**，两句报的是两件事：
                // 有活着的写句柄 ⇒ "被你占着"（与落没落盘无关，`create` 那一刻就占了）；
                // 没写句柄且没物化 ⇒ "根本没有这个会话"（一次都没追加的创建，关掉之后等于没发生过）。
                // 顺序反了会让 `:240` 的前半句在 `create` 之后立刻报 not found——
                // 那正是这条判据第一次跑时红的样子，而红的原因在替身里，不在被测实现里。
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

        /// <summary>把一条活事件落到那个会话的写句柄上（真后端在 flush／close 时才排干）。</summary>
        /// <param name="args">事件参数：<c>[Session, SessionEvent]</c>。</param>
        /// <returns>总是 <see langword="null"/>。</returns>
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

            Handles.Add(handle);
            return handle;
        }

        internal sealed class Entry(SessionHeader header, SessionLogOffset inherited)
        {
            public SessionHeader Header { get; } = header;

            public SessionLogOffset Inherited { get; } = inherited;

            public List<SessionEvent> Events { get; } = [];

            /// <summary>第一次成功的追加之后才为真（<c>create</c> 本身不落盘）。</summary>
            public bool Materialized { get; set; }
        }

        /// <summary>一条打开通道，带一个关闭失败注入点。</summary>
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
                    // 先真关、再抛：拆解必须看到一次**真的发生过**的关闭。
                    await Task.Yield();
                    throw failure;
                }
            }

            /// <inheritdoc />
            public ValueTask DisposeAsync() => new(CloseAsync());
        }
    }
}
