namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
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
/// 恢复的第二次装载：fork 血缘的头部往返、以及历史与回合编号的续航
/// （上游 <c>resume.spec.ts</c> 的 <c>:908</c>／<c>:1044</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组判的是"第一次装载写进盘的东西，第二次装载原样认不认得"。</b>
/// 与 §249（创建的<b>入口</b>形状）、§246（公告起点与修复后缀）不是同一件事：
/// 那两片判"发布那一刻"，这一片判"<b>隔了一个生命周期之后</b>"。
/// 两条都按上游拆成两个生命周期（<c>loop.DisposeAsync()</c> →
/// <c>ctx.Fiber.DisposeAsync()</c> → 同 root 重挂），否则真后端的写锁与活事件路由
/// 还挂在第一个 <c>Context</c> 上（§244 起的老规矩）。
/// </para>
/// <para>
/// <b>两条都挂真 JSONL 后端，不用内存替身。</b> <c>:908</c> 的四个头字段与
/// <c>inheritedEventCount</c> 都要经过<b>物理头的编码／解码</b>；<c>:1044</c> 的历史
/// 要从盘上读回来。替身自己说了算 ⇒ 挂真后端才有意义。上游这两条也全程无
/// <c>vi.spyOn</c>，不援引 <c>C362</c>／<c>C364</c>。<c>C367</c> 同形：测试侧自带
/// <see cref="CatalogFormat"/>。
/// </para>
/// <para>
/// <b>⚠️ <c>:908</c> 是 agent-loop 层的真空区。</b> 本仓在 <c>Dsh.Session.Tests</c>
/// 里判过 fork 的头部规则与种子切点，但 <b>从没有一条 agent-loop 判据</b>把
/// <c>IsSeeded = true</c> ＋ <c>InheritedEventCount</c> 经<b>真后端</b>存下去再恢复回来。
/// 上游注释点名的正是这道缝：<c>seedLength</c> 必须来自<b>持久化头</b>，
/// 不能取恢复种子的长度（那是整份存量日志，不是原本的继承边界）。
/// </para>
/// <para>
/// <b>⚠️ 上游 <c>toEqual(replay.deriveMessages())</c> 在本仓要逐字段比。</b>
/// <c>Message</c> 是 record，但 <c>Message.Content</c> 是
/// <c>IReadOnlyList&lt;ContentBlock&gt;</c>，record 对它做<b>引用</b>比较 ⇒
/// 直接 <c>Assert.Equal</c> 两个消息列表必然为假（同一个先例见
/// <c>Dsh.Session.Tests/SessionTests.cs</c> 的 <c>AssertSameEventData</c>）。
/// 这里照 <c>SystemPromptProjectionTests.Describe</c> 的同形做法，
/// 逐条压成「角色 ＋ 每个内容块」再比，比到内容块一级。
/// </para>
/// <para>
/// <b>⚠️ 本仓的 <c>create</c>／<c>resume</c> 要显式给 <c>AgentOptions</c>。</b>
/// 上游这两条没给 <c>agentOptions</c>（harness 里有默认），本仓工厂要求显式
/// provider／model ⇒ 夹具给 <c>Mock</c>。这是装配口径，不动上游的断言。
/// </para>
/// <para>
/// <b>⚠️ 等空闲要"先挂监听器再入队"，而且超时要真的抛。</b>
/// <c>Followup</c> 异步起驱动器，先入队再等会看见一个"尚未起驱"的已完成任务
/// （§231 同步空转那一族）。⚠️ 这里<b>不照抄</b>既有 <c>ResumeRoundTripTests.Promptly</c>
/// 的写法：它超时之后仍 <c>await task</c>，任务不完成就挂住整份。本片改成
/// <c>Task.WhenAny</c> 判赢家、输了立即抛 <see cref="TimeoutException"/>。
/// </para>
/// </remarks>
public sealed class ResumeLineageAndReloadTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>两条平衡事件，序号从零连续（上游 <c>:908</c>／<c>:1044</c> 的种子形状）。</summary>
    private static List<SessionEvent> BalancedEvents() =>
    [
        new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
        new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
    ];

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 恢复一个 fork 出来的会话：血缘、cwd、已播种标记、继承边界与委派深度都在头上
    /// （上游 <c>:908</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游五格逐字照抄：</b>
    /// <c>expect(a2.session.header.parentSession).toBe('parent-sess')</c>、
    /// <c>expect(a2.session.header.cwd).toBe('/w')</c>、
    /// <c>expect(a2.session.header.isSeeded).toBe(true)</c>、
    /// <c>expect(a2.session.inheritedEventCount).toBe(seed.length)</c>、
    /// <c>expect(a2.session.header.delegationDepth).toBe(1)</c>。
    /// </para>
    /// <para>
    /// <b>第四格是主体，而且它判的是"继承边界从哪儿来"。</b>
    /// 上游注释点名："<c>seedLength must come from the PERSISTED header, not from
    /// the resume seed length (which is the whole stored log, not the original
    /// boundary)</c>"。第一次装载把 <c>inheritedEventCount = 2</c> 写进头，
    /// 而恢复时读回来的<b>整份日志是 3 条</b>（两条种子 ＋ 一条继承切点标记）；
    /// 一个"拿恢复种子长度当边界"的实现会给出 3，这一格当场红。
    /// </para>
    /// <para>
    /// <b>第五格不是装饰。</b> 上游注释："<c>The recursion budget survives resume —
    /// a dropped depth would let a resumed child delegate as if it were top-level.</c>"
    /// 委派深度只活在运行时、不落盘的实现会让恢复出来的子会话重新变成顶层，
    /// 而它看起来完全正常。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResumeOfAForkedSessionPreservesLineageSeedBoundaryAndDelegationDepth()
    {
        using var root = TempRoot.Create();
        var id = Sid("forked-sess");
        var seed = BalancedEvents();

        // 生命周期 1：把一个 FORKED 会话（头里带 parentSession ＋ 继承边界）
        // 经工厂的写句柄存下去。dispose 之后日志才真的物化。
        var first = await MountAsync(root.Path, "a");
        var forked = await first.Agents.CreateAsync(first.Ctx, new CreateAgentOptions
        {
            SessionId = id,
            Seed = seed,
            Meta = new SessionCreationMeta
            {
                Cwd = "/w",
                ParentSession = Sid("parent-sess"),
                IsSeeded = true,
                DelegationDepth = 1,
            },
            InheritedEventCount = new SessionLogOffset(seed.Count),
            AgentOptions = Mock,
        });
        await forked.Dispose();
        await TeardownAsync(first);

        // 生命周期 2：同 root 重挂，恢复。头必须从盘上原样回来。
        var second = await MountAsync(root.Path, "b");
        var resumed = await second.Agents.ResumeAsync(second.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        var session = Assert.IsType<ReactLoopAgent>(resumed.Agent).Session;

        Assert.Equal("parent-sess", session.Header.ParentSession?.Value);
        Assert.Equal("/w", session.Header.Cwd);
        Assert.True(session.Header.IsSeeded);
        Assert.Equal(seed.Count, session.InheritedEventCount.Value);
        Assert.Equal(1, session.Header.DelegationDepth);

        await resumed.Dispose();
        await TeardownAsync(second);
    }

    /// <summary>
    /// 恢复一份持久化会话：历史原样回来、回合编号接着走、序号连续无重复（上游 <c>:1044</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游六格逐字照抄：</b>
    /// <c>expect(seqs1).toEqual([...seqs1].sort((x, y) =&gt; x - y))</c>（第一段序号有序）、
    /// <c>expect(a2.session.id).toBe('sess-resume')</c>、
    /// <c>expect(a2.session.snapshotEvents().length).toBe(events1.length + 1)</c>、
    /// <c>expect(a2.session.firstLiveSeq).toBe(events1.length)</c>、
    /// <c>expect(a2.session.snapshotEvents().at(-1)?.type).toBe('session/end-seed')</c>、
    /// <c>expect(a2.session.deriveMessages()).toEqual(replay.deriveMessages())</c>，
    /// 然后第二个回合之后 <c>expect(allSeqs).toEqual(allSeqs.map((_, i) =&gt; i))</c>
    /// 与 <c>expect(turnStarts.map(...)).toEqual([1, 2])</c>。
    /// </para>
    /// <para>
    /// <b>第三、四、五格是同一个事实的三个面：</b>恢复会话把盘上历史当构造期种子，
    /// 于是 <c>FirstLiveSeq</c> 恰好等于历史长度，末尾再补一条<b>恢复边界</b>标记
    /// （<c>session/end-seed</c>，不是 fork 的 <c>inherited: true</c> 那一条）。
    /// 少了那条标记，"种子到哪结束"就分不清了；多一条则历史被改长。
    /// </para>
    /// <para>
    /// <b>最后两格是"续航"，不是"读得回来"。</b> 只恢复不跑第二个回合，
    /// 一个"回合号从 1 重来"或"序号从历史长度之后跳号"的实现全都绿。
    /// 所以这一条按上游真的再跑一个完整回合，再判序号 0..N 与 <c>[1, 2]</c>。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering()
    {
        using var root = TempRoot.Create();
        var id = Sid("sess-resume");

        // 生命周期 1：跑一个完整回合，把历史持久化。
        var first = await MountAsync(root.Path, "first answer");
        var h1 = await first.Agents.CreateAsync(first.Ctx, new CreateAgentOptions
        {
            SessionId = id,
            Meta = new SessionCreationMeta { Cwd = "/w" },
            AgentOptions = Mock,
        });
        var idle1 = ArmIdle(first.Ctx, h1.Agent);
        h1.Agent.Followup(Messages.CreateUserMessage([new TextBlock("first question")]));
        await idle1;

        var events1 = Assert.IsType<ReactLoopAgent>(h1.Agent).Session.SnapshotEvents();
        var seqs1 = events1.Select(entry => entry.Seq.Value).ToArray();
        Assert.Equal(seqs1.OrderBy(value => value), seqs1);

        await h1.Dispose();
        await TeardownAsync(first);

        // 生命周期 2：同 root 重挂，恢复。
        var second = await MountAsync(root.Path, "second answer");
        var h2 = await second.Agents.ResumeAsync(second.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        var session = Assert.IsType<ReactLoopAgent>(h2.Agent).Session;

        Assert.Equal("sess-resume", session.Id.Value);
        Assert.Equal(events1.Count + 1, session.SnapshotEvents().Count);
        Assert.Equal(events1.Count, session.FirstLiveSeq.Value);
        Assert.Equal(SessionEventTypes.SessionEndSeed, session.SnapshotEvents()[^1].Type);

        // 上游那格：恢复出来的历史与"拿同一份事件新建的 replay"派生出同样的消息。
        // ⚠️ 本仓逐字段比到内容块一级（见类头注），不是直接 Assert.Equal 两个 record 列表。
        var replay = Session.Create(Sid("replay"), events1);
        Assert.Equal(
            replay.DeriveMessages().Select(Describe),
            session.DeriveMessages().Select(Describe));

        // 第二个回合：编号接着走。
        var idle2 = ArmIdle(second.Ctx, h2.Agent);
        h2.Agent.Followup(Messages.CreateUserMessage([new TextBlock("second question")]));
        await idle2;

        var allSeqs = session.SnapshotEvents().Select(entry => entry.Seq.Value).ToArray();
        Assert.Equal(Enumerable.Range(0, allSeqs.Length).Select(index => (long)index), allSeqs);
        Assert.Equal(
            [1L, 2L],
            session.SnapshotEvents()
                .OfType<TurnStartEvent>()
                .Select(entry => entry.Turn)
                .ToArray());

        await h2.Dispose();
        await TeardownAsync(second);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>一条消息的可读描述：角色 ＋ 每个内容块（上游 <c>toEqual</c> 的逐字段等价物）。</summary>
    private static string Describe(Message message) =>
        message.Role + ":" + string.Join("+", message.Content.Select(Block));

    /// <summary>一个内容块的可读描述。</summary>
    private static string Block(ContentBlock block) => block switch
    {
        TextBlock text => "text(" + text.Text + ")",
        ReasoningBlock reasoning => "reasoning(" + reasoning.Text + ")",
        _ => block.Type,
    };

    /// <summary>有界等待：超时立即抛，绝不挂住整份报数。</summary>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (!ReferenceEquals(winner, task))
        {
            throw new TimeoutException("agent did not return to idle within 5 seconds");
        }

        await task.ConfigureAwait(false);
    }

    /// <summary>上游 <c>waitForIdle</c> 的同形夹具：先挂监听器、再让调用方入队。</summary>
    private static Task ArmIdle(Context ctx, IAgent agent)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ctx.On(AgentEventNames.Status, args =>
        {
            var payload = (AgentStatusPayload)args[0]!;
            if (ReferenceEquals(payload.Agent, agent) && payload.Status == AgentStatus.Idle)
            {
                idle.TrySetResult();
            }

            return null;
        });
        return Promptly(idle.Task);
    }

    /// <summary>按上游顺序拆干净一个生命周期，然后才能用同一个 root 重挂。</summary>
    private static async Task TeardownAsync(Stack stack)
    {
        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>装好的栈；后端是<b>真</b> JSONL 服务，不是替身。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        JsonlSessionPersistence Backend);

    /// <summary>按上游 <c>mountPersistentHarness</c> 的顺序装一整套服务。</summary>
    private static async Task<Stack> MountAsync(string root, string reply)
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
        _ = llm.RegisterAdapter(["mock"], new TextAdapter(reply));

        // 后端装在 loop 之前：拆 root 时先排干活代理，写句柄还开着（上游顶部注释）。
        var backend = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(root), new CatalogFormat());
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
                "dsh-resume-lineage-" + Guid.NewGuid().ToString("N"));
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
    /// 把真实格式目录接到后端上（<c>C367</c>）。与
    /// <c>Dsh.Session.Persistence.Jsonl.Tests/CatalogGenerationFormatAdapter</c> 同形。
    /// </summary>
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
}
