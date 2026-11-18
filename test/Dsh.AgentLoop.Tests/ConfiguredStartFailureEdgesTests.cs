namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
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
/// 配置启动失败的三条边界：中途取消的包装、坏工件上的响亮失败、拆解之后的静默
/// （上游 <c>resume.spec.ts</c> 的 <c>configured-start failure edges</c>：
/// <c>:1312</c>／<c>:1338</c>／<c>:1372</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三条是一族：失败落在"声明式启动"这条路上，谁把它报出去、报到哪儿、什么时候不许报。</b>
/// 与 §249（创建的入口形状）、§250（隔一个生命周期之后读得回来）都不是同一件事。
/// 三条各钉一句生产代码：T1 钉 <see cref="AbortRaces.ToAbortError"/> 对**非异常**原因的包装；
/// T2 钉 <c>RestoreOrCreateConfiguredAsync</c> 的「只有 <c>SessionPersistenceNotFoundException</c>
/// 才回落创建」；T3 钉 <see cref="ConfiguredStartupFailureReporter.Report"/> 开头那道所有权闸门。
/// </para>
/// <para>
/// <b>⚠️ 本仓既有的 <c>ConfiguredStartupTests</c> 不是这三条的一比一。</b> 那一份 996 行的判据
/// 对应上游 <c>config-session-id.spec.ts</c> 与 <c>startup-reporting</c> 那一组（注释里的
/// <c>:299</c>／<c>:335</c> 是那个文件的行号），后端是<b>内存替身</b> <c>FakePersistence</c>。
/// 而 <c>resume.spec.ts</c> 这三条**全部先 <c>persistSession(sessionId)</c>**，在真 JSONL 后端上
/// 物化一个已存在的工件，再让 <c>open</c> 失败／挂住。上游 <c>:1338</c> 的注释点明了这条缝：
/// 「<c>The artifact exists but its open fails with a NON-NotFound error: this is corruption,
/// not first creation — the failure must be reported, and no fresh same-id session may shadow
/// the broken one.</c>」没有真工件时，"不许影子会话"这一格根本无从判起。
/// </para>
/// <para>
/// <b>真工件 ＋ 只在 <c>open</c> 一格注入。</b> 上游用 <c>vi.spyOn(ctx.sessionPersistence,'open')</c>；
/// 本仓 <c>JsonlSessionPersistence</c> 是 <c>sealed</c>、<c>OpenAsync</c> 非虚（<c>C362</c>／<c>C364</c>）。
/// ⚠️ 本片<b>不援引</b>那两条里「判据只要三件可观察的事」的退让：<see cref="InterceptingPersistence"/>
/// 持有的是<b>离线真 <c>JsonlSessionService</c></b>，同一个 root、同一套格式编解码、同一批物理文件；
/// 被替换的只有 <c>OpenAsync</c> 这一格，<c>StatAsync</c>／<c>ListAsync</c>／<c>CreateAsync</c>
/// 全部转发。于是「工件确实在盘上」是可以用 <c>StatAsync</c> 判的正对照，而不是替身自己说了算。
/// 生命周期 1 用 <see cref="SeedStoredSessionAsync"/> 经真后端写盘并拆掉整个 <c>Context</c>，
/// 生命周期 2 才在同一个 root 上重挂（§244 起的老规矩，否则写锁还挂在第一个 Context 上）。
/// </para>
/// <para>
/// <b>上游盲区，逐条补在本片并在下面注明：</b>
/// ① T1 补 <c>AgentCreationAbortedException</c> 的类型与 <c>Cause</c> 原值——上游只判
/// <c>/creation aborted/</c> 这一句文案；
/// ② T2 补 <c>sessions.get(id)</c>、<c>Creates == 0</c>（上游注释「不许影子会话」的可执行版）
/// 与 <c>StatAsync</c>／<c>Opens</c> 两个正对照——上游只判 <c>agents.get(id)</c>；
/// ③ T3 补「警告里也没有 <c>config-driven resume</c>」——上游只判事件载荷数组为空，
/// 而本仓 <c>Report</c> 的契约是「一条日志都不写」。三处都是同一个动作的两个观察面，
/// 不是把期望值改宽。
/// </para>
/// <para>
/// <b>⚠️ 有界等待要真的有界。</b> 本片 <see cref="Promptly(Task)"/> 用 <c>Task.WhenAny</c> 判赢家，
/// 输了立刻抛 <see cref="TimeoutException"/>；不照抄既有 <c>ResumeRoundTripTests.Promptly</c>
/// （它超时之后仍 <c>await task</c>，任务不完成就挂住整份）。三条都先等
/// <c>openStarted</c>／<c>Opens</c> 落地再注入失败，否则"打开根本没发生"也会绿。
/// </para>
/// </remarks>
public sealed class ConfiguredStartFailureEdgesTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    private static SessionId Sid(string raw) => new(raw);

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 打开挂住时到达的<b>字符串</b>取消原因，要给调用方包成 <c>/creation aborted/</c>，
    /// 并且不留注册残迹（上游 <c>:1312</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游两格逐字照抄：</b><c>await expect(promptly(resuming)).rejects.toThrow(/creation aborted/)</c>、
    /// <c>expect(ctx.agents.get(sessionId)).toBeUndefined()</c>。
    /// 注入点是 <c>ctx.sessionPersistence.open = () =&gt; gate.promise</c> 与
    /// <c>controller.abort('operator string reason')</c>——两格缺一不可：
    /// 不挂住就没有"中途"，不是字符串就走"原样抛异常"那条路（<c>AbortRaces.ToAbortError</c>
    /// 的两个互斥分支）。
    /// </para>
    /// <para>
    /// <b>为什么这一格不是 <c>ResumeCancellationTests</c> 的重复。</b> 那边判过
    /// 「预中止」「修复追加时中止」「拆解期间挂住的 open」，但<b>没有</b>「打开挂住期间到达的
    /// 非异常原因」——那一条要求 <c>Fuse(options.Signal, …)</c> 与 <c>raceAbortCall</c> 在
    /// 打开这一格上同时生效。本片的 <c>Opens == 1</c> 是这个位置的正对照。
    /// </para>
    /// <para>
    /// <b>⚠️ 不补"注册表为空／没发公告"那两格。</b> 中止发生在<b>打开</b>阶段，
    /// 此时 <c>_sessions.Prepare</c> 与 <c>Announce</c> 根本没被调用——两条否定断言
    /// 在裸夹具上也会绿，是死断言（§245 的教训）。改补<b>类型</b>与 <c>Cause</c>：
    /// 变异 M1／M2 分别把这两格钉红。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ANonErrorMidOpenAbortReasonIsWrappedAndLeavesNoRegistryResidue()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("resume-string-mid-abort");
        await SeedStoredSessionAsync(root.Path, sessionId);

        var openStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stack = await MountAsync(
            root.Path,
            [],
            open: () =>
            {
                openStarted.TrySetResult();
                return gate.Task;
            });

        var controller = new AbortController();
        var resuming = stack.Agents.ResumeAsync(
            stack.Ctx,
            new ResumeAgentOptions
            {
                ResumeSessionId = sessionId,
                AgentOptions = Mock,
                Signal = controller.Signal,
            });

        await Promptly(openStarted.Task);
        Assert.Equal(1, stack.Backend.Opens);
        controller.Abort("operator string reason");

        // Assert.ThrowsAnyAsync 会把"超时"也算成一次异常；紧跟的文案断言把它排除掉。
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => Promptly(resuming));
        Assert.Contains("creation aborted", failure.Message, StringComparison.Ordinal);
        var wrapped = Assert.IsType<AgentCreationAbortedException>(failure);
        Assert.Equal("operator string reason", (string?)wrapped.Cause);
        Assert.Null(stack.Agents.Get(sessionId));

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 已存在的工件上 <c>open</c> 以<b>非 NotFound</b> 失败时保持响亮，且不许同 id 的新会话
    /// 把它遮住（上游 <c>:1338</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游五格逐字照抄：</b><c>await expect.poll(() =&gt; configFailures.length).toBe(1)</c>、
    /// <c>expect(configFailures[0]).toBeInstanceOf(Error)</c>、
    /// <c>expect((configFailures[0] as Error).message).toBe('artifact corrupt')</c>、
    /// <c>expect(warn).toHaveBeenCalledWith(expect.stringContaining('config-driven restore'))</c>、
    /// <c>expect(configured.agents.get(sessionId)).toBeUndefined()</c>。
    /// 上游的 <c>vi.spyOn(configured.logger,'warn')</c> 在本仓是 <see cref="WarningSink"/>：
    /// 只收警告、不改行为，观察面等价。
    /// </para>
    /// <para>
    /// <b>这条的牙齿在 <c>RestoreOrCreateConfiguredAsync</c> 的那句
    /// <c>if (error is not SessionPersistenceNotFoundException) throw;</c>。</b>
    /// 把"打不开"读成"没有"就会回落 <c>CreateAsync</c>，于是一次数据损坏悄悄变成空会话。
    /// 本片把它变成两个可观察量：<c>Creates == 0</c>（一次都没回落到创建）与
    /// <c>StatAsync</c> 前后都非 null（工件还在，没被覆盖）。
    /// </para>
    /// <para>
    /// <b>补的四格：</b><c>sessions.get</c>、<c>Creates == 0</c>、
    /// <c>StatAsync</c> 与 <c>Opens == 1</c> 两个正对照（上游盲区，见类头注）。
    /// 两个正对照不是装饰：没有它们，一个"后端根本没被问过"的夹具也能把上面五格全绿掉。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AFailingExactIdRestoreOverAnExistingArtifactStaysLoud()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("config-existing-corrupt");
        await SeedStoredSessionAsync(root.Path, sessionId);

        var corruption = new InvalidOperationException("artifact corrupt");
        var warnings = new WarningSink();
        var failures = new List<ConfigStartFailedPayload>();
        var stack = await MountAsync(
            root.Path,
            [Exact("main", sessionId)],
            open: () => Task.FromException<ISessionHandle>(corruption),
            configure: ctx =>
            {
                ctx.Logger.AddSink(warnings);
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
                {
                    failures.Add((ConfigStartFailedPayload)args[0]!);
                    return null;
                });
            });

        Assert.NotNull(await stack.Backend.StatAsync(sessionId));

        await Eventually(() => failures.Count == 1 ? failures : null);
        var payload = Assert.Single(failures);
        Assert.IsAssignableFrom<Exception>(payload.Error);
        Assert.Equal("artifact corrupt", ((Exception)payload.Error!).Message);
        Assert.Same(corruption, payload.Error);
        Assert.Equal(sessionId, payload.SessionId);
        Assert.Contains(
            warnings.Messages,
            message => message.Contains("config-driven restore", StringComparison.Ordinal));
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));
        Assert.NotNull(await stack.Backend.StatAsync(sessionId));
        Assert.Equal(1, stack.Backend.Opens);
        Assert.Equal(0, stack.Backend.Creates);

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 配置驱动的 resume 若<b>在拆解之后</b>才失败，那次上报整体丢弃（上游 <c>:1372</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游一格逐字照抄：</b><c>expect(failures).toEqual([])</c>；时序照抄
    /// <c>await openStarted.promise → const disposal = loop.dispose() →
    /// gate.reject(new Error('late backend failure')) → await disposal →
    /// await new Promise(r =&gt; setTimeout(r, 20))</c>。
    /// 上游注释：「<c>Ownership deactivated before the failure landed: the report is dropped.</c>」
    /// </para>
    /// <para>
    /// <b>为什么不是 <c>ConfiguredStartupTests.SuppressesTheConfiguredRestoreFailureReportOnceTheLoopIsDisposed</c>
    /// 的重复。</b> 那一条走 <c>Exact</c>（<c>ConfiguredStartupAction.Restore</c>，
    /// <c>TrackStartup</c> 那条路，catch 里自己还有一道 <c>IsActive</c> 检查）；
    /// 这一条走 <c>Resume</c>（<c>_resumeEffects</c> 的 inject 子 fiber，
    /// <c>ResumeConfiguredQuietlyAsync</c> 的 catch <b>没有</b>那道检查，只靠
    /// <c>ConfiguredStartupFailureReporter.Report</c> 开头的所有权闸门）。
    /// 换句话说：删掉 <c>Report</c> 的闸门，这一条会红，那一条仍绿。
    /// </para>
    /// <para>
    /// <b>补的一格：</b>警告里也没有 <c>config-driven resume</c>（上游盲区，见类头注）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task SuppressesAConfiguredResumeFailureThatLandsAfterTeardown()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("config-late-resume-failure");
        await SeedStoredSessionAsync(root.Path, sessionId);

        var openStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var warnings = new WarningSink();
        var failures = new List<ConfigStartFailedPayload>();
        var stack = await MountAsync(
            root.Path,
            [Resume("main", sessionId)],
            open: () =>
            {
                openStarted.TrySetResult();
                return gate.Task;
            },
            configure: ctx =>
            {
                ctx.Logger.AddSink(warnings);
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
                {
                    failures.Add((ConfigStartFailedPayload)args[0]!);
                    return null;
                });
            });

        await Promptly(openStarted.Task);
        Assert.Equal(1, stack.Backend.Opens);

        var disposal = stack.Loop.DisposeAsync().AsTask();

        // ⚠️ 这里原来紧接着就 `gate.TrySetException(...)` —— 但 `DisposeAsync()` 返回时
        // 拆除**还没真正开始**（它是异步启动的），于是那条失败会落在 `IsActive()` 仍为真
        // 的窗口里、被报告出来，判据随即偶发变红（本仓实测约 13%）。
        //
        // 判据要钉的是「**已拆除之后**到达的失败不报告」⇒ 先让拆除完成，再让失败到达。
        // 这不需要猜时间：`disposal` 完成即「已拆除」，此后到达的失败必须被抑制。
        await Promptly(disposal);
        gate.TrySetException(new InvalidOperationException("late backend failure"));
        await Task.Delay(20);
        await Promptly(disposal);
        Assert.Empty(failures);
        Assert.DoesNotContain(
            warnings.Messages,
            message => message.Contains("config-driven resume", StringComparison.Ordinal));

        await stack.Ctx.Fiber.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static ConfiguredAgent Exact(string configId, SessionId sessionId) => new()
    {
        ConfigId = configId,
        SessionId = sessionId,
        Options = Mock,
    };

    private static ConfiguredAgent Resume(string configId, SessionId resumeId) => new()
    {
        ConfigId = configId,
        ResumeSessionId = resumeId,
        Options = Mock,
    };

    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        InterceptingPersistence Backend);

    /// <summary>等价于上游 <c>persistSession</c>：真 JSONL 后端上物化一个平衡回合，然后拆掉整个 Context。</summary>
    /// <remarks>
    /// <b>先拆 Context 再重挂是硬要求</b>（§250）：写锁与 <c>session/event</c> 活路由都挂在第一个
    /// <c>Context</c> 上，不拆就在第二个生命周期里静默失效。
    /// </remarks>
    private static async Task SeedStoredSessionAsync(string root, SessionId id)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var backend = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(root), new CatalogFormat());

        var session = sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await backend.CreateAsync(session.Header);
        await handle.AppendAsync(
        [
            new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
            new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
        ]);
        await handle.CloseAsync();

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>按上游 <c>mountPersistentHarness</c> 的顺序装一整套服务，但把后端换成拦截替身。</summary>
    /// <param name="root">生命周期 1 写好工件的那个目录。</param>
    /// <param name="startup">装载时用的配置代理；空表表示只用工厂的公开 <c>resume</c>。</param>
    /// <param name="open"><c>OpenAsync</c> 的注入；为空时转发真服务。</param>
    /// <param name="configure">工厂构造<b>之前</b>的挂钩（日志去处与事件监听器必须在这里挂）。</param>
    /// <returns>装好的栈。</returns>
    private static async Task<Stack> MountAsync(
        string root,
        IReadOnlyList<ConfiguredAgent> startup,
        Func<Task<ISessionHandle>>? open = null,
        Action<Context>? configure = null)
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

        // 构造即 Provide，所以本片只挂这**一个** sessionPersistence：它自己转发真服务。
        var backend = new InterceptingPersistence(ctx, root, open);
        configure?.Invoke(ctx);

        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = startup },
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
                "dsh-config-start-edges-" + Guid.NewGuid().ToString("N"));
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
    /// 真 <c>JsonlSessionService</c> 的转发替身：只在 <c>OpenAsync</c> 一格给上游
    /// <c>vi.spyOn(ctx.sessionPersistence,'open')</c> 一个落点（<c>C362</c>／<c>C364</c> 的边界，见类头注）。
    /// </summary>
    /// <remarks>
    /// <b>四个计数／转发都是判据的正对照，不是装饰。</b> <c>StatAsync</c> 让"工件真的在盘上"
    /// 可被断言，<c>Opens</c> 证明失败注入落在被测路径上，<c>Creates</c> 把上游注释里那句
    /// 「<c>no fresh same-id session may shadow the broken one</c>」变成可观察量。
    /// </remarks>
    private sealed class InterceptingPersistence : SessionPersistence
    {
        private readonly JsonlSessionService _service;
        private readonly Func<Task<ISessionHandle>>? _open;
        private int _opens;
        private int _creates;

        public InterceptingPersistence(Context ctx, string root, Func<Task<ISessionHandle>>? open)
            : base(ctx)
        {
            _open = open;
            _service = new JsonlSessionService(
                JsonlPhysicalFileSystem.Instance,
                root,
                JsonlCompression.None,
                new CatalogFormat(),
                "config-start-edges");
        }

        /// <summary><c>OpenAsync</c> 被调用过几次。</summary>
        public int Opens => System.Threading.Volatile.Read(ref _opens);

        /// <summary><c>CreateAsync</c> 被调用过几次（回落创建会把它变成 1）。</summary>
        public int Creates => System.Threading.Volatile.Read(ref _creates);

        /// <inheritdoc />
        public override async Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default)
        {
            _ = System.Threading.Interlocked.Increment(ref _creates);
            return await _service.CreateAsync(header, inheritedEventCount, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default)
        {
            _ = System.Threading.Interlocked.Increment(ref _opens);
            return _open is not null
                ? _open()
                : ForwardOpenAsync(id, access, cancellationToken);
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken = default) =>
            _service.FlushAllAsync();

        /// <inheritdoc />
        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default) =>
            _service.StatAsync(id, cancellationToken);

        /// <inheritdoc />
        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default) =>
            _service.ListAsync(cancellationToken);

        private async Task<ISessionHandle> ForwardOpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken) =>
            await _service.OpenAsync(id, access, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>把真实格式目录接到后端上（<c>C367</c>）。与 <c>EarlyFactoryTests.CatalogFormat</c> 同形。</summary>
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

    /// <summary>有界地等一个任务；超时立刻抛，绝不继续 await 一个不完成的任务。</summary>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (!ReferenceEquals(winner, task))
        {
            throw new TimeoutException("lifecycle task did not settle within 5 seconds");
        }

        await task.ConfigureAwait(false);
    }
}
