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
/// 创建与恢复的**取消边界**：调用方信号在中止之后从哪个阶段落地、落成什么形状，
/// 以及被放弃的那条路上句柄归谁关（上游 <c>resume.spec.ts</c> 的
/// <c>creation and resume cancellation edges</c>，`:1100`–`:1300`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一节判的不是"能不能取消"，是"取消的四种落地位置各自长什么样"。</b> 同一个信号在
/// 创建前就中止、在装配中途中止、在装配自己手里同步中止、在恢复的打开与读之间中止——
/// 上游要求它们**都**带着调用方的原因（`Error` 原样／非 `Error` 包装成
/// <c>agent "…" creation aborted</c>），而且**一条生命周期都不许留下来**。
/// </para>
/// <para>
/// <b>后端是内存替身，但它比 §239 那个多两件事</b>（`C364`）：① 写所有权（第二个写打开被拒，
/// 与真后端同一句文案）；② 五个注入点（create／open／read 各一个闸门，句柄上的
/// append／close 各一个失败或回调）。上游靠 <c>vi.spyOn</c> 改真后端的 `create`／`open`／
/// 句柄的 `append`／`close`；本仓的 <c>JsonlSessionPersistence</c> 是 sealed（`C362`），
/// 改不动，于是把"改谁"从生产类型挪到替身自己的钩子上——**判的东西一样**，
/// 只是替身必须自己兑现真后端的那两句承诺（不存在就报 NotFound、写被占就报 already owned）。
/// </para>
/// <para>
/// <b>两处落点与上游不同，各自写在判据里</b>：上游 `:1263` 靠 mock <c>ownership.isActive()</c>
/// 一次性返回 false 制造"装配前就不活跃"；本仓的 <c>FactoryOwnership.IsActive</c> 不可 mock，
/// 于是改判它的**唯一后果**——在读的窗口里把工厂拆掉，于是那段 <c>agent loop is not active</c>
/// 与"句柄已经关掉、写所有权可以再拿一次"都必须成立。
/// </para>
/// </remarks>
public sealed class ResumeCancellationTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 创建前就中止的信号把调用方的原因原样交回来；非异常原因包成
    /// <c>creation aborted</c>（上游 <c>:1100</c>）。
    /// </summary>
    /// <remarks>
    /// <b>两半都是字面量。</b> 异常原因那半句读的是那个异常自己的 <c>Message</c>
    /// （上游 <c>rejects.toThrow('caller gave up')</c>）；字符串原因那半句读的是包装类的固定文案
    /// ——上游 <c>/creation aborted/</c> 匹配的正是 `new Error('agent "…" creation aborted')`
    /// （`C284` 记过 .NET 抛不出非异常值这件事）。两半共同的第三格是"两个 id 都不在注册表里"。
    /// </remarks>
    [Fact]
    public async Task RejectsCreateWithAPreAbortedSignalIncludingANonErrorReason()
    {
        var stack = await StartAsync();

        var errorReason = new AbortController();
        errorReason.Abort(new InvalidOperationException("caller gave up"));
        var errorFailure = await Assert.ThrowsAnyAsync<Exception>(() => stack.Agents.CreateAsync(
            stack.Ctx,
            new CreateAgentOptions
            {
                SessionId = Sid("pre-aborted-error"),
                AgentOptions = Mock,
                Signal = errorReason.Signal,
            }));
        Assert.Contains("caller gave up", errorFailure.Message, StringComparison.Ordinal);

        var stringReason = new AbortController();
        stringReason.Abort("operator string reason");
        var stringFailure = await Assert.ThrowsAnyAsync<Exception>(() => stack.Agents.CreateAsync(
            stack.Ctx,
            new CreateAgentOptions
            {
                SessionId = Sid("pre-aborted-string"),
                AgentOptions = Mock,
                Signal = stringReason.Signal,
            }));
        Assert.Contains("creation aborted", stringFailure.Message, StringComparison.Ordinal);

        Assert.Null(stack.Agents.Get(Sid("pre-aborted-error")));
        Assert.Null(stack.Agents.Get(Sid("pre-aborted-string")));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 装配途中落下来的非异常原因，对调用方同样是包装过的那一句（上游 <c>:1125</c>）。
    /// </summary>
    /// <remarks>
    /// <b>与上一条分岔在"什么时候"而不是"什么值"。</b> 上一条是创建开始之前就中止；
    /// 这一条是装配已经进去、闸门握在装配手里的时候中止——两条路各有一处检查，
    /// 只写对了其中一处的实现会在另一条上红。
    /// </remarks>
    [Fact]
    public async Task WrapsANonErrorAbortReasonThatArrivesDuringSetup()
    {
        var stack = await StartAsync();
        var controller = new AbortController();
        var setupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var creating = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("setup-string-abort"),
            AgentOptions = Mock,
            Signal = controller.Signal,
            Setup = async (_, _) =>
            {
                setupEntered.TrySetResult();
                await setupGate.Task.ConfigureAwait(false);
                return null;
            },
        });

        await Promptly(setupEntered.Task);
        controller.Abort("mid-setup string reason");
        setupGate.TrySetResult();

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => creating);
        Assert.Contains("creation aborted", failure.Message, StringComparison.Ordinal);
        Assert.Null(stack.Agents.Get(Sid("setup-string-abort")));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 装配自己同步中止调用方信号：这一次创建当场被拒（上游 <c>:1149</c>）。
    /// </summary>
    /// <remarks>
    /// <b>信号在装配体里被按下，而装配是同步返回的。</b> 这是"中止发生在 await 之前"那一格：
    /// 检查写在装配之后才能看见它，写在装配之前就只能看见"没中止"。
    /// </remarks>
    [Fact]
    public async Task RejectsWhenSetupSynchronouslyAbortsItsCallerSignal()
    {
        var stack = await StartAsync();
        var controller = new AbortController();

        var creating = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("setup-synchronous-abort"),
            AgentOptions = Mock,
            Signal = controller.Signal,
            Setup = (_, _) =>
            {
                controller.Abort(new InvalidOperationException("setup synchronously cancelled"));
                return Task.FromResult<IAgentSetupCommit?>(null);
            },
        });

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => creating);
        Assert.Contains("setup synchronously cancelled", failure.Message, StringComparison.Ordinal);
        Assert.Null(stack.Agents.Get(Sid("setup-synchronous-abort")));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 恢复时调用方信号已经中止：从"打开的竞争"里直接拒掉，两种原因两种形状（上游 <c>:1167</c>）。
    /// </summary>
    /// <remarks>
    /// <b>恢复比创建多一层：它得先打开已存储的会话。</b> 预先中止的信号连打开都不该进
    /// ——替身那边用"打开次数"钉住这一格（进了就会有人开一次）。
    /// </remarks>
    [Fact]
    public async Task ResumeWithAPreAbortedCallerSignalRejectsOutOfTheLoadRace()
    {
        var stack = await StartAsync();
        await SeedAsync(stack, "resume-pre-aborted");

        var errorReason = new AbortController();
        errorReason.Abort(new InvalidOperationException("resume abandoned"));
        var errorFailure = await Assert.ThrowsAnyAsync<Exception>(() => stack.Agents.ResumeAsync(
            stack.Ctx,
            new ResumeAgentOptions
            {
                ResumeSessionId = Sid("resume-pre-aborted"),
                AgentOptions = Mock,
                Signal = errorReason.Signal,
            }));
        Assert.Contains("resume abandoned", errorFailure.Message, StringComparison.Ordinal);

        var stringReason = new AbortController();
        stringReason.Abort("resume string reason");
        var stringFailure = await Assert.ThrowsAnyAsync<Exception>(() => stack.Agents.ResumeAsync(
            stack.Ctx,
            new ResumeAgentOptions
            {
                ResumeSessionId = Sid("resume-pre-aborted"),
                AgentOptions = Mock,
                Signal = stringReason.Signal,
            }));
        Assert.Contains("creation aborted", stringFailure.Message, StringComparison.Ordinal);

        Assert.Null(stack.Agents.Get(Sid("resume-pre-aborted")));
        Assert.Equal(0, stack.Backend.OpenCount);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 中止落在"崩溃修复之后、发布之前"：恢复当场被拒，原因照样归一化（上游 <c>:1192</c>）。
    /// </summary>
    /// <param name="suffix">两个独立的存储根（同一份根上重跑会撞已存在的锁）。</param>
    /// <param name="nonError">这一轮的中止原因是字符串还是异常。</param>
    /// <remarks>
    /// <para>
    /// <b>它钉的是"最后一道发布前检查"。</b> 信号在句柄的第一次追加里被按下——那一刻打开
    /// 已经落定、读也读完了，只剩"把修复用的收口事件写进去"这一步；于是任何**早于**这一步的
    /// 检查都已经走过了，唯一还能拒绝它的就是 <c>Publish</c> 开头那次 <c>AssertLive()</c>
    /// （<b>不是</b> <c>Prepare</c> 里那句复查——变异 M5 拆掉那句，这条判据照样绿）。
    /// </para>
    /// <para>
    /// <b>种子只写 <c>turn/start</c>、不写 <c>turn/end</c>，是这一格的机关。</b> 没有收口事件的
    /// 回合会被 <c>SessionRepair</c> 判成"被打断的回合"，于是恢复**一定**要追加收口事件
    /// ——那条追加就是中止落地的位置。写成一个完整回合，这条判据就什么都不判了。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("error", false)]
    [InlineData("string", true)]
    public async Task AnAbortLandingBetweenCrashRepairAndPublicationRefusesResume(string suffix, bool nonError)
    {
        var stack = await StartAsync();
        var sessionId = $"late-abort-{suffix}";
        await SeedAsync(stack, sessionId, new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 });

        var controller = new AbortController();
        stack.Backend.OnOpen = handle => handle.AppendHook = () =>
        {
            if (nonError)
            {
                controller.Abort("late abort string");
            }
            else
            {
                controller.Abort(new InvalidOperationException("late abort error"));
            }
        };

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => stack.Agents.ResumeAsync(
            stack.Ctx,
            new ResumeAgentOptions
            {
                ResumeSessionId = Sid(sessionId),
                AgentOptions = Mock,
                Signal = controller.Signal,
            }));

        Assert.True(stack.Backend.RepairAppends > 0, "the seeded turn must need a repair append");
        Assert.Contains(
            nonError ? "creation aborted" : "late abort error",
            failure.Message,
            StringComparison.Ordinal);
        Assert.Null(stack.Agents.Get(Sid(sessionId)));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 被中止的创建会关掉"后到的那个写句柄"，而关不掉也不许再抛（上游 <c>:1232</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它钉的是"放弃之后谁收拾"。</b> 后端的创建比调用方的耐心活得久：调用方已经走了，
    /// 句柄才落地。不关它就是漏一个写所有权（同一个会话之后谁都拿不到写），
    /// 关的时候再抛就是给一个**没有主人**的异常。
    /// </para>
    /// <para>
    /// <b>关的动作发生在一个没有人 await 的续体里</b>，所以判据只能轮询"关了几次"，
    /// 不能等一个返回。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AnAbortedCreateClosesTheWriteHandleItsAbandonedBackendCreateLaterResolves()
    {
        var stack = await StartAsync();
        var late = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stack.Backend.OnCreate = _ =>
        {
            started.TrySetResult();
            return late.Task;
        };

        var controller = new AbortController();
        var creating = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("create-abandoned-handle"),
            AgentOptions = Mock,
            Signal = controller.Signal,
        });

        await Promptly(started.Task);
        controller.Abort(new InvalidOperationException("caller aborted create"));
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => creating);
        Assert.Contains("caller aborted create", failure.Message, StringComparison.Ordinal);
        Assert.Null(stack.Sessions.Get(Sid("create-abandoned-handle")));

        var abandoned = stack.Backend.NewHandle(Sid("create-abandoned-handle"), SessionAccess.Write);
        abandoned.CloseFailure = new InvalidOperationException("abandoned close failed");
        late.TrySetResult(abandoned);

        await Eventually(() => abandoned.CloseCalls > 0 ? abandoned : null);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 恢复在"打开完成、装配还没开始"时撞上工厂不再活跃：拒一句
    /// <c>agent loop is not active</c>，并把已经打开的写句柄关掉（上游 <c>:1263</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>句柄是"已经拿到手"的那一个，所以必须在这里关。</b> 它与"迟到的句柄"是两件事：
    /// 那个还没落地（上一条判据），这个已经在手里——漏关就等于这次失败**永久**占着写所有权。
    /// </para>
    /// <para>
    /// <b>上游是 mock <c>ownership.isActive()</c> 造出这一格的</b>；本仓那道方法不可 mock，
    /// 于是把拆解真的开始一次（<c>_accepting</c> 翻假、融合信号带着
    /// <c>agent loop is not active</c> 中止），在读的窗口里放行——落点相同，
    /// 只是"谁按的开关"从 mock 换成了拆解。
    /// </para>
    /// <para>
    /// <b>那句文案最后是从 <c>Publish</c> 的 <c>AssertLive()</c> 里出来的。</b> 恢复路径上
    /// 显式的所有权检查有三道（<c>ThrowIfAborted</c>、<c>_ownership.IsActive()</c>、
    /// <c>Prepare</c> 里同一句），<b>三道一起拆这条判据仍然是绿</b>（变异 M10）——
    /// 真正拒绝它的是拆解信号登记进 <c>Prepare</c> 后触发的那次 <c>assertLive</c>。
    /// 判据钉的是"被拒 ＋ 句柄关掉 ＋ 所有权可以再拿一次"，不是"哪一道拦住的"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ClosesTheResumeWriteHandleWhenTheLoopIsInactiveBeforeSetup()
    {
        var stack = await StartAsync();
        await SeedAsync(stack, "resume-loop-inactive-after-open");
        var readGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stack.Backend.OnOpen = handle =>
        {
            handle.ReadGate = readGate;
            opened.TrySetResult();
        };

        var resuming = stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = Sid("resume-loop-inactive-after-open"),
            AgentOptions = Mock,
        });
        await Promptly(opened.Task);

        var disposal = stack.Loop.DisposeAsync().AsTask();
        readGate.TrySetResult();

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => resuming);
        Assert.Contains("agent loop is not active", failure.Message, StringComparison.Ordinal);
        Assert.Null(stack.Agents.Get(Sid("resume-loop-inactive-after-open")));
        await Promptly(disposal);

        // 句柄关掉了 ⇒ 写所有权可以再拿一次（上游那一格判的是"重试能成"）。
        var reopened = await stack.Backend.OpenAsync(Sid("resume-loop-inactive-after-open"), SessionAccess.Write);
        await reopened.CloseAsync();
    }

    /// <summary>
    /// 工厂在"挂住的恢复打开"期间拆掉：恢复立刻被拒，而后到的那个句柄仍然被关掉（上游 <c>:1290</c>）。
    /// </summary>
    /// <remarks>
    /// <b>与 <c>:1232</c> 是一对，但判的不是同一条路。</b> 那一条是创建被调用方中止（句柄还没落地），
    /// 这一条是恢复被工厂拆解中止（打开挂在后端上、拆解不能等它）。两处的共同要求是
    /// "放弃之后有人收拾那个句柄"，不同的是拆解这边**还必须立刻返回**——
    /// 等一个永不结算的后端就把拆解钉死了。
    /// </remarks>
    [Fact]
    public async Task FactoryTeardownDuringAHungResumeOpenRejectsPromptlyAndClosesTheLateHandle()
    {
        var stack = await StartAsync();
        await SeedAsync(stack, "resume-loop-teardown");
        var gate = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stack.Backend.OpenGate = gate;
        stack.Backend.OnOpenEntered = () => started.TrySetResult();

        var resuming = stack.Agents.ResumeAsync(stack.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = Sid("resume-loop-teardown"),
            AgentOptions = Mock,
        });
        await Promptly(started.Task);

        var disposal = stack.Loop.DisposeAsync().AsTask();
        var abandoned = stack.Backend.NewHandle(Sid("resume-loop-teardown"), SessionAccess.Write);
        gate.TrySetResult(abandoned);

        await Assert.ThrowsAnyAsync<Exception>(() => Promptly(resuming));
        await Promptly(disposal);
        await Eventually(() => abandoned.CloseCalls > 0 ? abandoned : null);
        Assert.Null(stack.Agents.Get(Sid("resume-loop-teardown")));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装好的栈。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        ScriptedPersistence Backend);

    /// <summary>装一整套服务、一个内存后端与一份空配置的工厂。</summary>
    /// <returns>装好的栈。</returns>
    /// <remarks>
    /// <b>后端装在工厂之前。</b> 上游那行注释说的是根拆解的顺序：先拆工厂（活代理把写缓冲
    /// 排进还开着的句柄），再拆后端。反过来会让拆解去写一个已经关掉的后端。
    /// </remarks>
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

    /// <summary>往替身里种一个已存储的会话（默认一个完整回合：可恢复、不需要修复）。</summary>
    /// <param name="stack">装好的栈。</param>
    /// <param name="sessionId">会话身份。</param>
    /// <param name="extra">要种进去的事件；省略时给 <c>turn/start</c> ＋ <c>turn/end</c>。</param>
    /// <returns>种完。</returns>
    private static async Task SeedAsync(Stack stack, string sessionId, params SessionEvent[] extra)
    {
        var session = stack.Sessions.Prepare(
            null,
            Sid(sessionId),
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync(
            extra.Length > 0
                ? extra
                :
                [
                    new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
                    new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
                ]);
        await handle.CloseAsync();
    }

    private static SessionId Sid(string raw) => new(raw);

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

    /// <summary>有界地等一个任务（超时抛，不挂住整份）。</summary>
    private static async Task Promptly(Task task)
    {
        await (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)))).ConfigureAwait(false);
        await task;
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
    /// 内存持久化后端：写所有权 ＋ 五个注入点（上游靠 <c>vi.spyOn</c> 改真后端得到的那几格）。
    /// </summary>
    /// <remarks>
    /// <b>两句承诺必须兑现，否则判据会替一个不存在的后端过关</b>：不存在的会话报
    /// <see cref="SessionPersistenceNotFoundException"/>；写打开撞上活跃写句柄报
    /// <see cref="SessionAlreadyOwnedException"/>（与真后端逐字同一句）。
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

        /// <summary>创建时的闸门／失败注入（返回自己的句柄或挂住）。</summary>
        public Func<SessionHeader, Task<ISessionHandle>>? OnCreate { get; set; }

        /// <summary>打开时挂在这个闸门上（判"打开永不结算"时用它）。</summary>
        public TaskCompletionSource<ISessionHandle>? OpenGate { get; set; }

        /// <summary>进入打开时就调用一次（判"打开已经开始"用）。</summary>
        public Action? OnOpenEntered { get; set; }

        /// <summary>打开落定之后的钩子（用它给句柄装读闸门／追加回调）。</summary>
        public Action<FakeHandle>? OnOpen { get; set; }

        /// <summary>打开被调用过几次（判"预先中止的信号连打开都不该进"）。</summary>
        public int OpenCount { get; private set; }

        /// <summary>带"修复追加钩子"的句柄被追加过几次（判种子确实需要修复）。</summary>
        public int RepairAppends { get; private set; }

        /// <inheritdoc />
        public override async Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default)
        {
            if (OnCreate is { } hook)
            {
                return await hook(header).ConfigureAwait(false);
            }

            lock (_gate)
            {
                if (_sessions.ContainsKey(header.Id.Value))
                {
                    throw new SessionAlreadyExistsException(header.Id);
                }

                _sessions[header.Id.Value] = new Entry(
                    header,
                    inheritedEventCount ?? new SessionLogOffset(0));
            }

            return NewHandle(header.Id, SessionAccess.Write);
        }

        /// <inheritdoc />
        public override async Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default)
        {
            OpenCount++;
            OnOpenEntered?.Invoke();
            if (OpenGate is { } openGate)
            {
                var late = await openGate.Task.ConfigureAwait(false);
                OnOpen?.Invoke((FakeHandle)late);
                return late;
            }

            FakeHandle handle;
            lock (_gate)
            {
                if (!_sessions.TryGetValue(id.Value, out var entry))
                {
                    throw new SessionPersistenceNotFoundException(id);
                }

                if (access == SessionAccess.Write && _writers.TryGetValue(id.Value, out var owner) && !owner.Closed)
                {
                    throw new SessionAlreadyOwnedException(id);
                }

                handle = new FakeHandle(this, entry, access);
                if (access == SessionAccess.Write)
                {
                    _writers[id.Value] = handle;
                }
            }

            OnOpen?.Invoke(handle);
            return handle;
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
                    _sessions.TryGetValue(id.Value, out var entry)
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
                    .Select(entry => new SessionPersistenceSnapshot(
                        entry.Header,
                        new SessionPersistenceRevision(entry.Events.Count.ToString())))
                    .ToList();
                return Task.FromResult(list);
            }
        }

        /// <summary>造一个句柄（判据要拿它观察"迟到的句柄被关掉"）。</summary>
        /// <param name="id">会话身份。</param>
        /// <param name="access">访问方式。</param>
        /// <returns>句柄。</returns>
        public FakeHandle NewHandle(SessionId id, SessionAccess access)
        {
            lock (_gate)
            {
                var entry = _sessions.TryGetValue(id.Value, out var existing)
                    ? existing
                    : _sessions[id.Value] = new Entry(
                        new SessionHeader
                        {
                            Id = id,
                            CreatedAt = 1_700_000_000_000,
                            Cwd = "/w",
                            IsSeeded = false,
                        },
                        new SessionLogOffset(0));
                var handle = new FakeHandle(this, entry, access);
                if (access == SessionAccess.Write)
                {
                    _writers[id.Value] = handle;
                }

                return handle;
            }
        }

        internal sealed class Entry(SessionHeader header, SessionLogOffset inherited)
        {
            public SessionHeader Header { get; } = header;

            public SessionLogOffset Inherited { get; } = inherited;

            public List<SessionEvent> Events { get; } = [];
        }

        /// <summary>一条打开通道，带三个注入点。</summary>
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

            /// <summary>追加之前的回调（判据在里面按下中止）。</summary>
            public Action? AppendHook { get; set; }

            /// <summary>关闭时要抛的异常（判"关不掉也不许再抛"时用它）。</summary>
            public Exception? CloseFailure { get; set; }

            /// <summary>读挂在这个闸门上（判"读的窗口里工厂被拆"时用它）。</summary>
            public TaskCompletionSource? ReadGate { get; set; }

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
            public async Task<SessionHandleReadResult> ReadAsync(
                long offset = 0,
                long? length = null,
                CancellationToken cancellationToken = default)
            {
                if (ReadGate is { } gate)
                {
                    await gate.Task.ConfigureAwait(false);
                }

                lock (_owner._gate)
                {
                    var events = _entry.Events.Skip((int)offset);
                    if (length is { } take)
                    {
                        events = events.Take((int)take);
                    }

                    return new SessionHandleReadResult(SessionSeedEventState.Detached, events.ToList());
                }
            }

            /// <inheritdoc />
            public Task AppendAsync(
                IReadOnlyList<SessionEvent> events,
                CancellationToken cancellationToken = default)
            {
                if (AppendHook is { } hook)
                {
                    AppendHook = null;
                    _owner.RepairAppends++;
                    hook();
                }

                lock (_owner._gate)
                {
                    _entry.Events.AddRange(events);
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

                if (CloseFailure is { } failure)
                {
                    await Task.Yield();
                    throw failure;
                }
            }

            /// <inheritdoc />
            public ValueTask DisposeAsync() => new(CloseAsync());
        }
    }
}
