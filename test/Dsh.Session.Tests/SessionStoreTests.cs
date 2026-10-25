namespace Dsh.Session.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>内存会话存储：创建、进入、公告、发布纪律、拆卸。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>session.spec.ts</c> 的 <c>describe('SessionStore')</c>（1258–1820，27 条）。
/// 对齐情况：**23 条有对应**，4 条在本仓表达不出来，理由逐条写在相关用例的备注里，
/// 汇总在 `05-roadmap.md` §24 与 <c>C118</c>–<c>C121</c>。
/// </para>
/// <para>
/// <b>三处换了观察手段，语义不变。</b>
/// </para>
/// <list type="number">
/// <item>上游用 <c>ctx.logger.warn = vi.fn()</c> 收警告；本仓给 <see cref="LoggerService"/>
/// 装一个 <see cref="WarningSink"/>。警告文本也换了一处：JS 的 <c>String(error)</c> 是
/// <c>"Error: 消息"</c>，本仓是 <c>"InvalidOperationException: 消息"</c>（`C121`）。</item>
/// <item>上游用 <c>Reflect.set(session, 'onAppend', undefined)</c> 证明"发布钩子不在会话对象上"。
/// 本仓的钩子 <b>就是</b>会话上的一个 <c>internal</c> 属性（`C117`），这个问题不存在，
/// 所以那条断言换成了"外部改不到"的类型事实，见
/// <see cref="Create_PublishesThroughTheOwnedEntry_NotThroughAMutableHook"/>。</item>
/// <item>上游在 <c>session/event</c> 监听器里 <c>append</c> 一次来测重入；本仓同样。</item>
/// </list>
/// </remarks>
public sealed class SessionStoreTests
{
    private static SessionId Sid(string value) => new(value);

    private static SessionSeq S(int value) => new(value);

    private static UserMessageEvent UserMessage(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)])) { SurfaceOp = SurfaceOp.Append };

    private static async Task<(Context Ctx, SessionStore Store)> SetupAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();

        return (ctx, Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName)));
    }

    // ---- 创建、查找、列表 ---------------------------------------------------

    /// <summary>创建会发 <c>session/created</c> 与 <c>session/event</c>，并且能按 id 与列表查到。</summary>
    /// <remarks>
    /// <b>发布钩子不可从外部关闭。</b> 上游那条 <c>Reflect.set(session, 'onAppend', undefined)</c>
    /// 在本仓没有对应物：钩子是 <c>Session.Publication</c>，<c>internal</c> 且只由存储写。
    /// 于是"外部改不掉"从一条运行期断言变成了类型事实，这里改测它的后果——
    /// 追加之后事件照样到观察者手里。
    /// </remarks>
    [Fact]
    public async Task Create_PublishesThroughTheOwnedEntry_NotThroughAMutableHook()
    {
        var (ctx, store) = await SetupAsync();

        var created = new List<Session>();
        var events = new List<(Session Session, SessionEvent Event)>();
        ctx.On(SessionStore.CreatedEvent, args =>
        {
            created.Add((Session)args[0]!);
            return null;
        });
        ctx.On(SessionStore.EventEvent, args =>
        {
            events.Add(((Session)args[0]!, (SessionEvent)args[1]!));
            return null;
        });

        var session = store.Create();

        Assert.Equal([session], created);

        session.Append(new TurnStartEvent(1));
        session.Append(UserMessage("x"));

        Assert.Equal(2, events.Count);
        Assert.Same(session, events[1].Session);
        Assert.Equal("user/message", events[1].Event.Type);

        Assert.Same(session, store.Get(session.Id));
        Assert.Equal([session], store.List());
    }

    /// <summary>同 id 重复创建被拒；种子可以带进来。</summary>
    [Fact]
    public async Task Create_RejectsDuplicateIds_AndSupportsSeeding()
    {
        var (_, store) = await SetupAsync();

        var a = store.Create(id: Sid("fixed"));
        var error = Assert.Throws<InvalidOperationException>(() => store.Create(id: Sid("fixed")));
        Assert.Contains("already exists", error.Message, StringComparison.Ordinal);

        a.Append(new TurnStartEvent(1));
        a.Append(UserMessage("q"));

        var forked = store.Create(id: Sid("fork"), options: new CreateSessionOptions { Seed = a.SnapshotEvents() });

        Assert.Equal(
            a.DeriveMessages().Select(message => message.GetType()),
            forked.DeriveMessages().Select(message => message.GetType()));

        // 只是"带着重放历史"，不是"fork 的续篇"：isSeeded 必须仍是 false。
        Assert.False(forked.Header.IsSeeded);
    }

    /// <summary>一个过期的 prepared 会话不能顶掉同 id 的活条目。</summary>
    /// <remarks>
    /// 判据不是"抛错了"，而是<b>活的那个还在</b>：过期对象的卸载稍后会把同 id 的条目删掉，
    /// 若它顶掉了真的那个，删的就是真会话。
    /// </remarks>
    [Fact]
    public async Task Enter_RejectsAStalePreparedSessionWhoseIdIsLive()
    {
        var (ctx, store) = await SetupAsync();

        var stale = store.Prepare(ctx, Sid("racy"));
        var live = store.Create(ctx, Sid("racy"));

        var error = Assert.Throws<InvalidOperationException>(() => store.Enter(stale, ctx));
        Assert.Contains("already exists", error.Message, StringComparison.Ordinal);
        Assert.Same(live, store.Get(Sid("racy")));
    }

    /// <summary><c>prepare</c> 不进存储，<c>enter</c> 不公告，<c>announce</c> 才公告。</summary>
    /// <remarks>
    /// 三步分开是**为了回滚**：调用方要能把 detach 先 <c>yield</c> 进自己的 effect，
    /// 再公告。合并成一步，抛错的创建监听器就没法把挂载撤掉。
    /// </remarks>
    [Fact]
    public async Task PrepareEnterAnnounce_RegisterASessionAndEmitCreated()
    {
        var (ctx, store) = await SetupAsync();

        var created = new List<Session>();
        ctx.On(SessionStore.CreatedEvent, args =>
        {
            created.Add((Session)args[0]!);
            return null;
        });

        var session = store.Prepare(ctx, Sid("lifecycle"));
        Assert.Null(store.Get(Sid("lifecycle")));

        var detach = store.Enter(session, ctx);
        Assert.Same(session, store.Get(Sid("lifecycle")));
        Assert.Empty(created);

        store.Announce(session);
        Assert.Equal([session], created);

        detach();
        detach();

        Assert.Null(store.Get(Sid("lifecycle")));
    }

    /// <summary>一个会话对象不能同时挂在两个存储上。</summary>
    /// <remarks>
    /// 附着表是**模块级**的，不是每个存储一份：每存储一份的话，第二次挂接看不见第一次，
    /// 于是它会覆盖发布钩子，而第一次的卸载之后会去删别人的条目。
    /// </remarks>
    [Fact]
    public async Task Enter_RejectsASecondStoreAttachment()
    {
        var (firstCtx, first) = await SetupAsync();
        var (secondCtx, second) = await SetupAsync();

        var session = Session.Create(Sid("owned-key"));
        var detachFirst = first.Enter(session, firstCtx);

        var error = Assert.Throws<InvalidOperationException>(() => second.Enter(session, secondCtx));
        Assert.Contains("already attached to a store", error.Message, StringComparison.Ordinal);
        Assert.Same(session, first.Get(Sid("owned-key")));

        detachFirst();
        Assert.Null(first.Get(Sid("owned-key")));

        // 摘掉之后可以挂到另一个存储上。
        var detachSecond = second.Enter(session, secondCtx);
        Assert.Same(session, second.Get(Sid("owned-key")));
        detachSecond();
        Assert.Null(second.Get(Sid("owned-key")));
    }

    /// <summary>重复公告（含创建监听器里的重入）被拒，以保证一条生命周期只有一对边。</summary>
    [Fact]
    public async Task Announce_RejectsDirectAndReentrantRepeats()
    {
        var (ctx, store) = await SetupAsync();

        var created = 0;
        var disposed = 0;
        string? reentrantError = null;

        ctx.On(SessionStore.CreatedEvent, args =>
        {
            created++;
            try
            {
                store.Announce((Session)args[0]!);
            }
            catch (InvalidOperationException error)
            {
                reentrantError = error.Message;
            }

            return null;
        });
        ctx.On(SessionStore.DisposedEvent, _ =>
        {
            disposed++;
            return null;
        });

        var session = store.Prepare(ctx, Sid("once"));
        var detach = store.Enter(session, ctx);
        store.Announce(session);

        Assert.NotNull(reentrantError);
        Assert.Contains("already announced", reentrantError, StringComparison.Ordinal);

        var direct = Assert.Throws<InvalidOperationException>(() => store.Announce(session));
        Assert.Contains("already announced", direct.Message, StringComparison.Ordinal);

        detach();

        Assert.Equal(1, created);
        Assert.Equal(1, disposed);
    }

    /// <summary>创建分发里的重入卸载被推迟到分发退出之后。</summary>
    /// <remarks>
    /// 顺序断言是全部：<c>created:first</c> → <c>created:second</c> → <c>disposed</c>。
    /// 若 <c>detach()</c> 当场生效，第二个监听器会看见一个已经摘掉的会话
    /// （它拿到的 <c>session</c> 还在，但 <c>get()</c> 已经空），而 <c>disposed</c> 会插到中间。
    /// </remarks>
    [Fact]
    public async Task Detach_RequestedDuringCreationDispatch_IsDeferred()
    {
        var (ctx, store) = await SetupAsync();
        var order = new List<string>();

        var session = store.Prepare(ctx, Sid("reentrant-detach"));
        var detach = store.Enter(session, ctx);

        ctx.On(SessionStore.CreatedEvent, args =>
        {
            order.Add("created:first");
            detach();
            Assert.Same(args[0], store.Get(session.Id));
            return null;
        });
        ctx.On(SessionStore.CreatedEvent, args =>
        {
            order.Add("created:second");
            Assert.Same(args[0], store.Get(session.Id));
            return null;
        });
        ctx.On(SessionStore.DisposedEvent, _ =>
        {
            order.Add("disposed");
            Assert.Null(store.Get(session.Id));
            return null;
        });

        store.Announce(session);

        Assert.Equal(["created:first", "created:second", "disposed"], order);
        Assert.Null(store.Get(session.Id));

        detach();
    }

    /// <summary>创建监听器把自己的 owner fiber 卸掉时，挂载被回滚。</summary>
    /// <remarks>
    /// 这是 <c>create</c> 那条"先 yield detach、后公告"的真正目的：卸载请求发生在公告期间，
    /// 于是它落进 <c>DetachRequested</c>，在公告退出的 <c>finally</c> 里执行。
    /// </remarks>
    [Fact]
    public async Task Create_RollsBackWhenItsOwnerUnloadsFromTheCreatedListener()
    {
        var (ctx, store) = await SetupAsync();

        Context? ownerCtx = null;
        var owner = ctx.Plugin(new Plugin(
            (inner, _) =>
            {
                ownerCtx = inner;
                return Effect.None.Instance;
            },
            "owner",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["sessions"] = null }));

        await owner.AwaitAsync();

        var id = Sid("create-unload-race");
        Task? unloading = null;
        ctx.On(SessionStore.CreatedEvent, args =>
        {
            if (((Session)args[0]!).Id == id)
            {
                unloading = owner.DisposeAsync();
            }

            return null;
        });

        var created = Assert.IsType<SessionStore>(Assert.IsType<Context>(ownerCtx).Get<SessionStore>(SessionStore.ServiceName))
            .Create(ownerCtx, id);

        // **上游这里写的是 `void owner.dispose()`，本仓必须显式 await 那一次。**
        // 上游靠 Node 单线程：`dispose()` 的同步段一路跑到 `_disposables` 回收，
        // 于是 `create` 返回时条目已被摘掉（`DetachRequested` 在 `announce` 的
        // `finally` 里就被消费了）。C# 没有这个保证——`TeardownAsync` 里真正回收
        // 清理条目的是 `await Inertia`（`UnloadAsync`），它在第一个挂起点之后。
        // 少了这次 await，断言就会跑在清理完成之前，表现为 10%–50% 概率的
        // `Assert.Null` 失败（登记 `C152`）。第二次 `await` 保持上游的形状：
        // 幂等，且拿到的仍是同一个已完成的清理任务。
        if (unloading is not null)
        {
            await unloading;
        }

        await owner.DisposeAsync();

        // **等"条目被摘掉"这件事本身**，不等上层：`await owner.Inertia`（fiber 的待完成拆除）
        // 曾经在这里试过——13 轮里仍会红 1 次，因为它只是"别人的转述"。
        // 判据是"条目被摘掉"，落点就必须落在摘除动作上（`SessionEntry.Detached`）。
        await store.WhenDetachedAsync(created);

        Assert.Null(store.Get(id));
    }

    // ---- 头 ----------------------------------------------------------------

    /// <summary>裸创建的会话头是"最小当前版本头"。</summary>
    [Fact]
    public async Task Prepare_SynthesizesAMinimalCurrentVersionHeader()
    {
        var (ctx, store) = await SetupAsync();

        var session = store.Create(ctx, Sid("plain"));

        Assert.Equal(SessionFormats.Version, session.Header.Version);
        Assert.Equal("plain", session.Header.Id.Value);
        Assert.False(session.Header.IsSeeded);
        Assert.True(session.Header.CreatedAt >= 0);
        Assert.Null(session.Header.Cwd);
        Assert.Null(session.Header.ParentSession);
    }

    /// <summary><c>cwd</c> 与 <c>parentSession</c> 从 meta 落到头上。</summary>
    [Fact]
    public async Task Prepare_AttachesCwdAndParentSessionFromMeta()
    {
        var (ctx, store) = await SetupAsync();

        var session = store.Create(ctx, Sid("child"), new CreateSessionOptions
        {
            Meta = new SessionCreationMeta { Cwd = "/work/project", ParentSession = Sid("parent") },
        });

        Assert.Equal("/work/project", session.Header.Cwd);
        Assert.Equal(Sid("parent"), session.Header.ParentSession);
        Assert.False(session.Header.IsSeeded);
    }

    /// <summary>子 agent 的来源与委派深度同样从 meta 落到头上。</summary>
    [Fact]
    public async Task Prepare_AttachesSubagentOriginAndDelegationDepthFromMeta()
    {
        var (ctx, store) = await SetupAsync();

        var session = store.Create(ctx, Sid("delegated-child"), new CreateSessionOptions
        {
            Meta = new SessionCreationMeta
            {
                ParentSession = Sid("parent"),
                IsSubagentOrigin = true,
                DelegationDepth = 2,
            },
        });

        Assert.Equal(Sid("parent"), session.Header.ParentSession);
        Assert.True(session.Header.IsSubagentOrigin);
        Assert.Equal(2, session.Header.DelegationDepth);
    }

    /// <summary>非法标量元数据被拒，且被拒的会话没有登记。</summary>
    /// <remarks>
    /// <b>上游那 13 个用例在这里只剩 4 条。</b> <c>cwd</c> 是数字、<c>parentSession</c> 是数字、
    /// <c>isSeeded</c> 是字符串、<c>origin: 'fork'</c>、<c>agentPreset</c> 是数字、
    /// <c>parentSession: 1n</c>（非 JSON 值）——这六条在本仓**构造不出来**，
    /// 因为 <see cref="SessionCreationMeta"/> 的字段类型把她们挡住了（`C118`）。
    /// 剩下能违规的只有三条：两个"非负安全整数"下界与 <c>cwd</c> 的绝对性；
    /// 再补一条上界（<c>2^53-1</c>）。
    /// </remarks>
    [Fact]
    public async Task Prepare_RejectsInvalidScalarMeta()
    {
        var (ctx, store) = await SetupAsync();

        var negativeCreated = Assert.Throws<InvalidOperationException>(
            () => store.Prepare(ctx, Sid("bad-meta-0"), new CreateSessionOptions
            {
                Meta = new SessionCreationMeta { CreatedAt = -1 },
            }));
        Assert.Contains("createdAt must be a non-negative safe integer", negativeCreated.Message, StringComparison.Ordinal);

        Assert.Contains(
            "createdAt must be a non-negative safe integer",
            Assert.Throws<InvalidOperationException>(
                () => store.Prepare(ctx, Sid("bad-meta-1"), new CreateSessionOptions
                {
                    Meta = new SessionCreationMeta { CreatedAt = SessionPositions.MaxSafeInteger + 1 },
                })).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "delegationDepth must be a non-negative safe integer",
            Assert.Throws<InvalidOperationException>(
                () => store.Prepare(ctx, Sid("bad-meta-2"), new CreateSessionOptions
                {
                    Meta = new SessionCreationMeta { DelegationDepth = -1 },
                })).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "delegationDepth must be a non-negative safe integer",
            Assert.Throws<InvalidOperationException>(
                () => store.Prepare(ctx, Sid("bad-meta-3"), new CreateSessionOptions
                {
                    Meta = new SessionCreationMeta { DelegationDepth = SessionPositions.MaxSafeInteger + 1 },
                })).Message,
            StringComparison.Ordinal);

        var relative = Assert.Throws<InvalidOperationException>(
            () => store.Create(ctx, Sid("rel"), new CreateSessionOptions
            {
                Meta = new SessionCreationMeta { Cwd = "relative/path" },
            }));
        Assert.Contains("cwd must be an absolute path", relative.Message, StringComparison.Ordinal);

        // 被拒的会话一个都没登记。
        foreach (var id in new[] { "bad-meta-0", "bad-meta-1", "bad-meta-2", "bad-meta-3", "rel" })
        {
            Assert.Null(store.Get(Sid(id)));
        }
    }

    // ---- 归属：创建方卸载 ---------------------------------------------------

    /// <summary>创建方的 fiber 卸载就会话摘除，且之后的追加不再通知任何人。</summary>
    /// <remarks>
    /// <b>这条是"调用方上下文必须显式传"的理由。</b> 漏传会让 effect 挂在存储的 fiber 上，
    /// 于是插件卸载了、会话还在，事件的观察者还会被叫醒——上游靠服务代理自动拿到访问者，
    /// 本仓没有代理（`C002`），只能由调用方把上下文递进来。
    /// </remarks>
    [Fact]
    public async Task Detach_HappensWhenTheCreatingFiberIsDisposed()
    {
        var (ctx, store) = await SetupAsync();

        Session? session = null;
        var fiber = ctx.Plugin(new Plugin(
            (inner, _) =>
            {
                session = Assert.IsType<SessionStore>(inner.Get<SessionStore>(SessionStore.ServiceName))
                    .Create(inner, Sid("scoped"));
                return Effect.None.Instance;
            },
            "creator"));

        await fiber.AwaitAsync();

        Assert.Same(session, store.Get(Sid("scoped")));

        var observed = 0;
        ctx.On(SessionStore.EventEvent, _ =>
        {
            observed++;
            return null;
        });

        await fiber.DisposeAsync();

        Assert.Null(store.Get(Sid("scoped")));

        Assert.IsType<Session>(session).Append(UserMessage("late"));
        Assert.Equal(0, observed);
    }

    /// <summary>创建公告只走了一半就抛错时，挂载被回滚而不是泄漏。</summary>
    /// <remarks>
    /// 两个断言各挡一种坏实现：<c>get()</c> 为空挡住"条目泄漏"；
    /// <c>disposed</c> 里出现它挡住"公告过却没配对销毁"——只发创建不发送毁，
    /// 会让订阅了销毁边的地方（写入器、UI 列表）永远留着一条幽灵。
    /// </remarks>
    [Fact]
    public async Task Create_PairsAPartialCreatedAnnouncementWithDisposalDuringRollback()
    {
        var (ctx, store) = await SetupAsync();

        var threw = false;
        var disposed = new List<Session>();
        ctx.On(SessionStore.DisposedEvent, args =>
        {
            disposed.Add((Session)args[0]!);
            return null;
        });
        ctx.On(SessionStore.CreatedEvent, _ =>
        {
            if (!threw)
            {
                threw = true;
                throw new InvalidOperationException("boom created listener");
            }

            return null;
        });

        var error = Assert.Throws<InvalidOperationException>(() => store.Create(ctx, Sid("fixed")));
        Assert.Equal("boom created listener", error.Message);
        Assert.Null(store.Get(Sid("fixed")));
        Assert.Equal(["fixed"], disposed.Select(session => session.Id.Value));

        // 同 id 再创建必须成功：already-exists 的判据不能被上一次失败卡住。
        var events = new List<SessionEvent>();
        ctx.On(SessionStore.EventEvent, args =>
        {
            events.Add((SessionEvent)args[1]!);
            return null;
        });

        var session = store.Create(ctx, Sid("fixed"));
        Assert.Same(session, store.Get(Sid("fixed")));

        session.Append(new TurnStartEvent(1));
        session.Append(UserMessage("hi"));

        Assert.Equal("user/message", events[^1].Type);
    }

    // ---- 发布纪律：追加一侧 ------------------------------------------------

    /// <summary>
    /// 提交点之后的观察者失败逐个被吞掉、记成警告；后一个观察者照常收到事件。
    /// </summary>
    /// <remarks>
    /// 三个断言各管一件事：<c>committedBeforeNotify</c> 管"先提交后通知"、
    /// <c>heard</c> 管"一个观察者炸了不影响下一个"、警告文本管"吞掉不是丢掉"。
    /// </remarks>
    [Fact]
    public async Task Append_ContainsObserverFailuresAfterTheCommitPoint()
    {
        var (ctx, store) = await SetupAsync();
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);

        var session = store.Create(ctx, Sid("contained-event"));
        var heard = new List<SessionEvent>();
        var committedBeforeNotify = false;

        ctx.On(SessionStore.EventEvent, args =>
        {
            var observed = (Session)args[0]!;
            var evt = (SessionEvent)args[1]!;
            committedBeforeNotify = ReferenceEquals(observed.SnapshotEvents()[^1], evt);
            throw new InvalidOperationException("sync event observer");
        });
        ctx.On(SessionStore.EventEvent, _ => Task.FromException(new InvalidOperationException("async event observer")));
        ctx.On(SessionStore.EventEvent, args =>
        {
            heard.Add((SessionEvent)args[1]!);
            return null;
        });

        var appended = session.Append(new TurnStartEvent(1));

        Assert.True(committedBeforeNotify);
        Assert.Equal([appended], session.SnapshotEvents());
        Assert.Equal([appended], heard);

        await Task.Yield();

        Assert.Equal(
            [
                "session \"contained-event\": session/event listener threw: InvalidOperationException: sync event observer",
                "session \"contained-event\": session/event listener rejected: InvalidOperationException: async event observer",
            ],
            warnings.Messages);
    }

    /// <summary>
    /// <c>internal/dispatch</c> 否决候选时，候选不进日志；否决撤销之后下一次照常提交。
    /// </summary>
    /// <remarks>
    /// 这条钉的是"解析在提交之前"：如果先 push 再解析，被否决的那条事件会留在日志里，
    /// 而调用方拿到的是一句异常——它会以为没记上。
    /// </remarks>
    [Fact]
    public async Task Append_VetoesTheCandidateWhenInternalDispatchThrows()
    {
        var (ctx, store) = await SetupAsync();

        var session = store.Create(ctx, Sid("dispatch-veto"));
        var observed = new List<SessionEvent>();
        var reject = true;

        ctx.On("internal/dispatch", args =>
        {
            if ((string)args[1]! != SessionStore.EventEvent)
            {
                return null;
            }

            if (reject)
            {
                reject = false;
                throw new InvalidOperationException("reject first candidate");
            }

            return null;
        });
        ctx.On(SessionStore.EventEvent, args =>
        {
            observed.Add((SessionEvent)args[1]!);
            return null;
        });

        var error = Assert.Throws<InvalidOperationException>(() => session.Append(new TurnStartEvent(1)));
        Assert.Equal("reject first candidate", error.Message);
        Assert.Empty(session.SnapshotEvents());
        Assert.Empty(observed);

        var appended = session.Append(new TurnStartEvent(1));
        Assert.Equal([appended], session.SnapshotEvents());
        Assert.Equal([appended], observed);
    }

    /// <summary>
    /// 解析阶段的失败必须发生在提交之前——否则"一条已经进了日志的事件"会因为
    /// 仪表化观察者抛错而被调用方当成没记上。
    /// </summary>
    [Fact]
    public async Task Append_ResolvesTheEventDispatchBeforeCommit()
    {
        var (ctx, store) = await SetupAsync();

        var session = store.Create(ctx, Sid("dispatch-check"));
        var observed = new List<SessionEvent>();

        ctx.On("internal/dispatch", args =>
        {
            if ((string)args[1]! == SessionStore.EventEvent)
            {
                throw new InvalidOperationException("dispatch instrumentation rejected the carrier");
            }

            return null;
        });
        ctx.On(SessionStore.EventEvent, args =>
        {
            observed.Add((SessionEvent)args[1]!);
            return null;
        });

        var error = Assert.Throws<InvalidOperationException>(() => session.Append(new TurnStartEvent(1)));
        Assert.Equal("dispatch instrumentation rejected the carrier", error.Message);
        Assert.Empty(session.SnapshotEvents());
        Assert.Empty(observed);
    }

    /// <summary>观察者里的重入追加被拒，且不改变后续观察者收到的顺序。</summary>
    /// <remarks>
    /// 重入判据在**载荷校验之前**（`C116`），所以"往日志里塞一条假消息"这种图谋
    /// 连校验都走不到。<c>heard</c> 只有一条是另一半：快照在 push 之前就定下了，
    /// 于是第二个观察者不会看到重入那条（它根本没进去）。
    /// </remarks>
    [Fact]
    public async Task Append_ContainsAReentrantObserverAppendWithoutReorderingLaterObservers()
    {
        var (ctx, store) = await SetupAsync();
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);

        var session = store.Create(ctx, Sid("reentrant-observer"));
        var heard = new List<SessionEvent>();

        ctx.On(SessionStore.EventEvent, args =>
        {
            ((Session)args[0]!).Append(new RequestContextEvent(new RequestContext("mock", "mock")));
            return null;
        });
        ctx.On(SessionStore.EventEvent, args =>
        {
            heard.Add((SessionEvent)args[1]!);
            return null;
        });

        var appended = session.Append(new TurnStartEvent(1));

        Assert.Equal([appended], session.SnapshotEvents());
        Assert.Equal([appended], heard);
        Assert.Equal(
            [
                "session \"reentrant-observer\": session/event listener threw: InvalidOperationException: "
                + "session append cannot reenter while another append is being published",
            ],
            warnings.Messages);
    }

    /// <summary>卸载请求穿过"解析 → 提交 → 观察"，只在最后一个边界退出之后才落地。</summary>
    /// <remarks>
    /// 三段顺序就是判据：<c>resolve:live</c> → <c>observe:live</c> → <c>dispose:detached</c>。
    /// 任何一段提前会把"事件已经写进日志、观察者却已经收不到"这件事做成默认行为。
    /// </remarks>
    [Fact]
    public async Task Append_DefersDetachThroughResolveCommitAndObserverPublication()
    {
        var (ctx, store) = await SetupAsync();
        var order = new List<string>();

        var session = store.Prepare(ctx, Sid("detach-during-append"));
        var detach = store.Enter(session, ctx);

        ctx.On("internal/dispatch", args =>
        {
            if ((string)args[1]! != SessionStore.EventEvent)
            {
                return null;
            }

            var observed = (Session)((object?[])args[2]!)[0]!;
            order.Add($"resolve:{(ReferenceEquals(store.Get(observed.Id), observed) ? "live" : "detached")}");
            detach();
            return null;
        });
        ctx.On(SessionStore.EventEvent, args =>
        {
            var observed = (Session)args[0]!;
            order.Add($"observe:{(ReferenceEquals(store.Get(observed.Id), observed) ? "live" : "detached")}");
            return null;
        });
        ctx.On(SessionStore.DisposedEvent, args =>
        {
            var observed = (Session)args[0]!;
            order.Add($"dispose:{(ReferenceEquals(store.Get(observed.Id), observed) ? "live" : "detached")}");
            return null;
        });

        store.Announce(session);
        var appended = session.Append(new TurnStartEvent(1));

        Assert.Equal([appended], session.SnapshotEvents());
        Assert.Equal(["resolve:live", "observe:live", "dispose:detached"], order);
        Assert.Null(store.Get(session.Id));
    }

    // ---- 发布纪律：公告与销毁一侧 -------------------------------------------

    /// <summary>创建公告里返回已拒绝任务的监听器被观察下来，既不回滚也不饿死后来的监听器。</summary>
    [Fact]
    public async Task Announce_ObservesAnAsyncCreatedRejectionWithoutRollingBack()
    {
        var (ctx, store) = await SetupAsync();
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);

        var heard = new List<string>();
        ctx.On(SessionStore.CreatedEvent, _ => Task.FromException(new InvalidOperationException("late creation failure")));
        ctx.On(SessionStore.CreatedEvent, args =>
        {
            heard.Add(((Session)args[0]!).Id.Value);
            return null;
        });

        var session = store.Create(ctx, Sid("async-created"));
        await Task.Yield();

        Assert.Same(session, store.Get(session.Id));
        Assert.Equal(["async-created"], heard);
        Assert.Equal(
            ["session \"async-created\": session/created listener rejected: InvalidOperationException: late creation failure"],
            warnings.Messages);
    }

    /// <summary>销毁通知的同步抛出与异步拒绝都被逐个吞掉；没公告过的会话不发销毁边。</summary>
    [Fact]
    public async Task Detach_ContainsSyncAndAsyncDisposedListenerFailures()
    {
        var (ctx, store) = await SetupAsync();
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);

        var heard = new List<string>();
        ctx.On(SessionStore.DisposedEvent, _ => throw new InvalidOperationException("sync disposed"));
        ctx.On(SessionStore.DisposedEvent, _ => Task.FromException(new InvalidOperationException("async disposed")));
        ctx.On(SessionStore.DisposedEvent, args =>
        {
            heard.Add(((Session)args[0]!).Id.Value);
            return null;
        });

        var unannounced = store.Prepare(ctx, Sid("never-announced"));
        var detachUnannounced = store.Enter(unannounced, ctx);
        detachUnannounced();
        Assert.Empty(heard);

        var announced = store.Prepare(ctx, Sid("contained-disposal"));
        var detach = store.Enter(announced, ctx);
        store.Announce(announced);
        detach();
        await Task.Yield();

        Assert.Equal(["contained-disposal"], heard);
        Assert.Equal(
            [
                "session \"contained-disposal\": session/disposed listener threw: InvalidOperationException: sync disposed",
                "session \"contained-disposal\": session/disposed listener rejected: InvalidOperationException: async disposed",
            ],
            warnings.Messages);
    }

    /// <summary>销毁分发的解析抛错时，条目已经摘掉了——只能记一条，不能再滚回去。</summary>
    /// <remarks>
    /// 这条顺序是故意的：摘条目在发通知之前。于是"分发炸了"的后果是**少一条通知**，
    /// 而不是"一个摘不掉的条目"。反过来会把存储卡死在一个永远删不掉的 id 上。
    /// </remarks>
    [Fact]
    public async Task Detach_ContainsAnInternalDispatchFailureAfterDetachment()
    {
        var (ctx, store) = await SetupAsync();
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);

        var heard = new List<Session>();
        ctx.On("internal/dispatch", args =>
        {
            if ((string)args[1]! == SessionStore.DisposedEvent)
            {
                throw new InvalidOperationException("disposed dispatch instrumentation");
            }

            return null;
        });
        ctx.On(SessionStore.DisposedEvent, args =>
        {
            heard.Add((Session)args[0]!);
            return null;
        });

        var session = store.Prepare(ctx, Sid("disposed-dispatch"));
        var detach = store.Enter(session, ctx);
        store.Announce(session);

        detach();

        Assert.Null(store.Get(session.Id));
        Assert.Empty(heard);
        Assert.Equal(
            [
                "session \"disposed-dispatch\": session/disposed dispatch threw: "
                + "InvalidOperationException: disposed dispatch instrumentation",
            ],
            warnings.Messages);
    }

    /// <summary>诊断观察者改了解析参数，也改不到监听器看见的那个元组。</summary>
    /// <remarks>
    /// 上游此处靠的是 <c>[...carrier, name, ...callbackArgs]</c> 造的那份新数组；
    /// 本仓在 <see cref="SessionStore"/> 里同样分开两份（解析一份、调用一份）——
    /// 合并之后这条就会红，而症状是"某个诊断插件能改掉别人看到的事件"。
    /// </remarks>
    [Fact]
    public async Task Detach_DoesNotLetInternalDispatchReplaceTheDisposedTuple()
    {
        var (ctx, store) = await SetupAsync();

        var replacement = Session.Create(Sid("replacement-disposed"));
        var heard = new List<Session>();

        ctx.On("internal/dispatch", args =>
        {
            if ((string)args[1]! == SessionStore.DisposedEvent)
            {
                ((object?[])args[2]!)[0] = replacement;
            }

            return null;
        });
        ctx.On(SessionStore.DisposedEvent, args =>
        {
            heard.Add((Session)args[0]!);
            return null;
        });

        var session = store.Prepare(ctx, Sid("fixed-disposed-tuple"));
        var detach = store.Enter(session, ctx);
        store.Announce(session);

        detach();

        Assert.Equal([session], heard);
    }

    // ---- 辅助 --------------------------------------------------------------

    /// <summary>只收警告的日志去处，替代上游的 <c>ctx.logger.warn = vi.fn()</c>。</summary>
    private sealed class WarningSink : ILogSink
    {
        public List<string> Messages { get; } = [];

        public void Write(LogEntry entry)
        {
            if (entry.Level == LogLevel.Warning)
            {
                Messages.Add(entry.Message);
            }
        }
    }
}
