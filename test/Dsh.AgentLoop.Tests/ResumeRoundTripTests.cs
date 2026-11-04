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
/// 恢复的第二次装载：从盘上读回来的头部、公告起点，以及修复后缀的耐久往返
/// （上游 <c>resume.spec.ts</c> 的 <c>:581</c>／<c>:599</c>／<c>:683</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三条都挂真 JSONL 后端，不用内存替身。</b> 与 §244 同理由：上游这三条都在
/// <c>mountPersistentHarness</c> 上、全程没有 <c>vi.spyOn</c>，判的是"第一个生命周期
/// 写进盘的东西，第二个生命周期读回来还在不在"。<c>C362</c>／<c>C364</c> 的替身范围
/// 只到「启动那组」与「取消边界那组」（要的是 JS 原型可替换点），不覆盖这里。
/// <c>C367</c> 的装配差异同样照抄 §244：测试侧自带 <see cref="CatalogFormat"/>。
/// </para>
/// <para>
/// <b>两个生命周期的顺序不能省。</b> <c>loop.DisposeAsync()</c> → <c>ctx.Fiber.DisposeAsync()</c>
/// → 同 root 重挂，否则真后端的写锁与活事件路由还挂在第一个 <c>Context</c> 上，
/// 第二次装载拿不到写所有权。
/// </para>
/// <para>
/// <b>⚠️ <c>:581</c>／<c>:599</c> 的第一段按上游跑**真回合**（<c>C368</c> 已由 §247 修复）。</b>
/// §246 写这一片时真后端过不了——一次 <c>followup</c> 必产生 <c>AgentInboxSplicedEvent</c>，
/// 而 <c>EventLossless.CanStore</c> 的手写白名单（<c>C147</c> 那张表）没登记它，
/// 落盘时的 fail-closed 会把整个批次拒掉；当时用「create 带一份两条事件的 <c>Seed</c>」绕过。
/// §247 把白名单的封闭集补全（splice 臂 ＋ 审批三件套）并配上变异，这两条于是换回
/// 上游的动作序列：<c>followup</c> ＋ 等回到 idle ＋ 拆句柄。<b>换夹具多守了一道闸门</b>：
/// 真回合会真的把 <c>agent/inbox/spliced</c> 写进物理日志——§246 的 Seed 从不产生它，
/// 所以这两条现在是 <c>C368</c> 修复在**真落盘路径**上的长期判据。
/// </para>
/// <para>
/// <b>「等回到 idle」照上游 <c>waitForIdle</c> 同形：先挂监听器、再入队。</b>
/// 上游的助手在 <c>agent/status</c> 上订阅 <c>status === 'idle'</c> 后才调
/// <c>followup</c>——<c>Followup</c> 异步起驱动器，<c>WhenIdleAsync</c> 的双读可能
/// 看见的是"尚未起驱"的已完成任务（§231 那一族）。等待有界（5 秒超时抛，
/// 判据不许整份挂住）。
/// </para>
/// <para>
/// <b>⚠️ <c>:683</c> 仍用 <see cref="SeedAsync"/>。</b> 上游那条的第一段是
/// <c>persistSession(sessionId)</c>——一份两条平衡事件（<c>turn/start</c> ＋ <c>turn/end</c>，
/// 没有 end-seed）的存量日志，不是真回合；<see cref="BalancedEvents"/> 就是它的等价物，
/// 与 <c>C368</c> 无关，§246 以来没变。
/// </para>
/// <para>
/// <b>⚠️ <c>:599</c> 是 §245 欠着的那条整判据。</b> §245 只在 <c>:621</c> 里补了
/// <c>Source == Resume</c> 一格（resume 那一半），并明写「<c>:599</c> 整条仍未一比一落」；
/// 本片把 create 的 <c>['startup']</c> 与 resume 的 <c>['resume']</c> 两个生命周期
/// 逐字落齐，那一格欠账到此销掉。
/// </para>
/// <para>
/// <b>⚠️ <c>:683</c> 是本片唯一真读盘的判据，也是 §243／§245 两次 M6 绿的对症补法。</b>
/// 那两次的绿都因为在 <c>:946</c> 通用装配与 <c>:1147</c> 恢复核心各写一遍
/// <c>AppendUnstoredSuffixAsync</c>，而"本片三条一条都不读盘"。这里按上游三次读回
/// （第一次拆句柄后、第二次活会话快照、第二次拆句柄后），既判"后缀耐久落盘"，
/// 又判"第二次恢复不把 end-seed 再补一遍"。
/// </para>
/// <para>
/// <b>三条全是一比一，没有本仓补格。</b> 期望值逐字照抄：<c>toBeUndefined()</c>、
/// <c>toEqual(['startup'])</c>／<c>toEqual(['resume'])</c>、三处
/// <c>toEqual(['turn/start', 'turn/end', 'session/end-seed'])</c>。
/// </para>
/// </remarks>
public sealed class ResumeRoundTripTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 恢复一份没有 cwd 的会话时，头上的 cwd 依然未定义（上游 <c>:581</c>）。
    /// </summary>
    /// <remarks>
    /// 上游唯一断言是第二个生命周期里的
    /// <c>expect(a2.session.header.cwd).toBeUndefined()</c>。第一段不带 meta 创建
    /// （§244 的 <c>:572</c> 已经钉过 create 那一半的 <c>toBeUndefined()</c>），
    /// 照上游 <c>followup</c> ＋ <c>waitForIdle</c> 跑一个**真回合**让日志物化
    /// （<c>C368</c> 已由 §247 修复；§246 的 Seed 等价物就此销掉），
    /// 然后整个拆掉；第二段同 root 重挂后恢复。
    /// <b>一个"没读到 cwd 就顺手补一个默认值"的恢复实现会在这里红</b>；
    /// create 侧那一格由 §244 的 <c>:572</c> 单独守着，本片钉的是从盘上读回来的那一份。
    /// 变异 M1／M9 从两个不同的接缝注入同一个错，都红在这里。
    /// </remarks>
    [Fact]
    public async Task ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader()
    {
        using var root = TempRoot.Create();
        var id = Sid("nocwd-sess");

        // 生命周期 1：不带 meta 创建 ⇒ 头里没有 cwd；跑一个真回合让它物化到盘上。
        var first = await MountAsync(root.Path, "a");
        var h1 = await first.Agents.CreateAsync(first.Ctx, new CreateAgentOptions
        {
            SessionId = id,
            AgentOptions = Mock,
        });
        var idle1 = ArmIdle(first.Ctx, h1.Agent);
        h1.Agent.Followup(Messages.CreateUserMessage([new TextBlock("q")]));
        await idle1;
        await h1.Dispose();
        await TeardownAsync(first);

        // 生命周期 2：同 root 重挂，恢复。头必须还是那个"没有 cwd"的头。
        var second = await MountAsync(root.Path, "b");
        var h2 = await second.Agents.ResumeAsync(second.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });

        Assert.Null(Assert.IsType<ReactLoopAgent>(h2.Agent).Session.Header.Cwd);

        await h2.Dispose();
        await TeardownAsync(second);
    }

    /// <summary>
    /// <c>agent/created</c> 对 createAgent 发 <c>startup</c>、对 resume() 发 <c>resume</c>
    /// （上游 <c>:599</c>）。
    /// </summary>
    /// <remarks>
    /// 两格都是上游的整句：<c>expect(sources1).toEqual(['startup'])</c> 与
    /// <c>expect(sources2).toEqual(['resume'])</c>。<b>两个生命周期缺一不可</b>：
    /// 只判第二段，一个"所有创建都公告成 startup"的实现会在第一段露馅，反之亦然。
    /// 监听器挂在 root <c>Context</c> 上，与 §245 的 <c>:621</c> 同一处。
    /// </remarks>
    [Fact]
    public async Task AgentCreatedFiresStartupForCreateAndResumeForResume()
    {
        using var root = TempRoot.Create();
        var id = Sid("start-sess");

        var first = await MountAsync(root.Path, "a");
        var sources1 = new List<SessionStartSource>();
        _ = first.Ctx.On(AgentEventNames.Created, args =>
        {
            sources1.Add(((AgentCreatedPayload)args[0]!).Source);
            return null;
        });
        var h1 = await first.Agents.CreateAsync(first.Ctx, new CreateAgentOptions
        {
            SessionId = id,
            AgentOptions = Mock,
        });
        Assert.Equal([SessionStartSource.Startup], sources1);
        var idle1 = ArmIdle(first.Ctx, h1.Agent);
        h1.Agent.Followup(Messages.CreateUserMessage([new TextBlock("q")]));
        await idle1;
        await h1.Dispose();
        await TeardownAsync(first);

        var second = await MountAsync(root.Path, "b");
        var sources2 = new List<SessionStartSource>();
        _ = second.Ctx.On(AgentEventNames.Created, args =>
        {
            sources2.Add(((AgentCreatedPayload)args[0]!).Source);
            return null;
        });
        var h2 = await second.Agents.ResumeAsync(second.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        Assert.Equal([SessionStartSource.Resume], sources2);

        await h2.Dispose();
        await TeardownAsync(second);
    }

    /// <summary>
    /// 恢复会话在发布之前就把修复后缀耐久地写回盘：下一次恢复读回来不会再补一条
    /// <c>session/end-seed</c>（上游 <c>:683</c>）。
    /// </summary>
    /// <remarks>
    /// <b>三个时点各判一次，三格字面量完全相同。</b> 播种的是两条平衡事件
    /// （<c>turn/start</c> ＋ <c>turn/end</c>，没有 end-seed）；第一次恢复经写句柄
    /// 补上标记并落盘，第二次恢复必须<b>读回同一份三条</b>而不是再补一条。
    /// 只判活会话快照会让"后缀只在内存里"全绿；只判第一次盘上内容会让
    /// "每次恢复都重复补一条"全绿。
    /// </remarks>
    [Fact]
    public async Task AResumedSessionStoresItsRepairSuffixDurablyBeforePublication()
    {
        using var root = TempRoot.Create();
        var id = Sid("resume-suffix-durable");
        var stack = await MountAsync(root.Path, "unused");
        await SeedAsync(stack, id);

        var first = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        await first.Dispose();

        var stored = await ReadStoredAsync(stack, id);
        Assert.Equal<IEnumerable<string>>(
            ["turn/start", "turn/end", "session/end-seed"],
            stored.Select(entry => entry.Type));

        var second = await stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = id,
            AgentOptions = Mock,
        });
        Assert.Equal<IEnumerable<string>>(
            ["turn/start", "turn/end", "session/end-seed"],
            Assert.IsType<ReactLoopAgent>(second.Agent).Session.SnapshotEvents().Select(entry => entry.Type));
        await second.Dispose();

        var restored = await ReadStoredAsync(stack, id);
        Assert.Equal<IEnumerable<string>>(
            ["turn/start", "turn/end", "session/end-seed"],
            restored.Select(entry => entry.Type));

        await TeardownAsync(stack);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>有界地等一个任务（超时抛，不挂住整份——判据会挂住的那条教训）。</summary>
    /// <param name="task">要等的任务。</param>
    /// <returns>同一个任务；超时抛 <see cref="TimeoutException"/>。</returns>
    private static async Task Promptly(Task task)
    {
        await (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)))).ConfigureAwait(false);
        await task;
    }

    /// <summary>
    /// 上游 <c>waitForIdle</c> 的同形夹具：先挂监听器、再让调用方入队，
    /// 返回的任务在代理回到 idle 时完成（有界）。
    /// </summary>
    /// <param name="ctx">订阅在哪个上下文上（"谁的代理"那层）。</param>
    /// <param name="agent">等的代理。</param>
    /// <returns>idle 边到达时完成；5 秒超时抛。</returns>
    /// <remarks>
    /// <b>为什么不用 <see cref="ReactLoopAgent.WhenIdleAsync"/>。</b>
    /// <c>Followup</c> 异步起驱动器——先调 Followup 再等，<c>WhenIdleAsync</c> 的双读
    /// 可能看见的是"尚未起驱"的已完成任务，等了个寂寞（§231 的同步空转那一族）。
    /// 上游的助手也是先 <c>ctx.on('agent/status')</c> 再 <c>followup</c>。
    /// </remarks>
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

    /// <summary>两条平衡事件，日志末尾没有 end-seed（上游 <c>persistSession</c> 的等价物）。</summary>
    /// <remarks>§248 起 <c>:581</c>／<c>:599</c> 已换回真回合，这里只剩 <c>:683</c> 的播种用。</remarks>
    private static List<SessionEvent> BalancedEvents() =>
    [
        new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
        new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
    ];

    /// <summary>把那份种子直接写进真后端，再关掉写句柄。</summary>
    private static async Task SeedAsync(Stack stack, SessionId id)
    {
        var session = stack.Sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync(BalancedEvents());
        await handle.CloseAsync();
    }

    /// <summary>等价于上游 <c>readStoredEvents</c>：用读句柄读回物理校验过的日志。</summary>
    private static async Task<IReadOnlyList<SessionEvent>> ReadStoredAsync(Stack stack, SessionId id)
    {
        var read = await stack.Backend.OpenAsync(id, SessionAccess.Read);
        var result = await read.ReadAsync();
        await read.CloseAsync();
        return result.Events;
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
                "dsh-resume-roundtrip-" + Guid.NewGuid().ToString("N"));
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
    /// <c>Dsh.Session.Persistence.Jsonl.Tests/CatalogGenerationFormatAdapter</c> 同形，
    /// 因为 <c>Dsh.Session.Format.Catalog</c> 不能被后端反向依赖，适配器只能由装配方给。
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
