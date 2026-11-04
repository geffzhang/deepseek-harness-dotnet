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
/// 真 JSONL 后端上的恢复边界（上游 <c>resume.spec.ts</c> 的 <c>:543</c>／<c>:572</c>／<c>:1081</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片挂的是真后端，不是 <c>C362</c> 那组的内存替身。</b> 上游
/// <c>mountPersistentHarness</c> 用 <c>ctx.plugin(JsonlSessionPersistence, { root })</c> 装盘，
/// 而 <c>:543</c> 从头到尾没有 <c>vi.spyOn</c>：它要往真的 <c>.jsonl</c> 尾部追加半个记录，
/// 再让恢复在写打开之后截掉那条尾巴。<c>C362</c>／<c>C364</c> 允许用替身，范围只到
/// 「启动那组」与「取消边界那组」——那两组要的是 JS 原型可替换点，本仓封死才换的判法。
/// 这里没有任何替换点需求，换替身只会造出一条「看起来绿、其实什么都没判」的判据。
/// </para>
/// <para>
/// <b><c>C367</c>：上游插件自带默认格式目录，本仓必须显式注入 <c>IJsonlGenerationFormatAdapter</c>。</b>
/// 原因是依赖方向：真实目录住在 <c>Dsh.Session.Format.Catalog</c>，后端不能反过来依赖它
/// （格式层必须独立可测），于是构造函数把适配器收成参数。本片在测试侧自带一份 17 行的
/// <see cref="CatalogFormat"/>，与 <c>Dsh.Session.Persistence.Jsonl.Tests</c> 的
/// <c>CatalogGenerationFormatAdapter</c> 同形；这是<b>装配</b>差异，不是「替换点封死」。
/// </para>
/// <para>
/// <b>⚠️ 上游 <c>:543</c> 判的是逻辑事件序列；本仓在同一条判据里补了一格物理字节。</b>
/// 上游两格是活会话快照 <c>['turn/start','turn/end','session/end-seed']</c> 与盘上
/// <c>['turn/start@0','turn/end@1','session/end-seed@2']</c>，它们<b>没有直接判"文件里
/// 还有没有那半个记录"</b>。补的那一格回到物理字节：残片必须消失、每行都是完整 JSON、
/// 文件以换行收尾。
/// <b>⚠️ 但别把它写成"上游盲区"</b>——这是本片第一次实测纠正过的判断：M2（写打开不接
/// <c>TornTruncateTo</c>）的 <c>[FAIL]</c> 落在上游的 <c>type@seq</c> 那格，
/// <c>Actual: ["turn/start@0"]</c>。不截断时后续追加会粘在残片后面，读侧把整段当撕裂忽略，
/// 于是<b>新记录全丢</b>，上游那格照样红。<b>"上游没判物理字节" ≠ "上游判不到截断"</b>。
/// 两格<b>共享同一个因，但落点不同</b>：本片把物理格排在逻辑格之前，于是
/// M2／M3／M4／M5 直接红在"文件里还有半个记录"，M1／M9 红在"盘上事件序列不对"。
/// </para>
/// <para>
/// <b>两个生命周期不是仪式。</b> 上游先 <c>await ctx1.fiber.dispose()</c> 再用同一个 root 重挂，
/// 是为了让那份物理日志不属于任何活写者——真后端的跨进程写锁与活事件路由都挂在第一个
/// <c>Context</c> 上，不拆干净，第二个生命周期拿不到写所有权。本仓照此顺序：
/// <c>loop.DisposeAsync()</c> → <c>ctx.Fiber.DisposeAsync()</c> → 重挂。
/// </para>
/// </remarks>
public sealed class PhysicalResumeTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 恢复一份尾部被撕裂的物理日志时，从已提交前缀继续：先截掉残片，再紧跟着追加收口，
    /// 不留空洞也不留碎片（上游 <c>:543</c>）。
    /// </summary>
    /// <remarks>
    /// 上游两格断言逐字照抄：<c>expect(...map(event =&gt; event.type)).toEqual([...])</c> 与
    /// <c>expect(stored.map(event =&gt; `${event.type}@${event.seq}`)).toEqual([...])</c>。
    /// 物理字节那一格是本仓补的，且<b>排在它们之前</b>：这样"不截断"的变异直接红在物理层，
    /// 而不是等到读回事件序列才暴露（两格共因，理由见类头注）。
    /// </remarks>
    [Fact]
    public async Task ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix()
    {
        using var root = TempRoot.Create();
        var sessionId = Sid("torn-tail-resume");

        // 生命周期 1：种一份只有 turn/start 的物理日志，然后把整个栈拆干净。
        var first = await MountAsync(root.Path);
        await SeedAsync(first, sessionId);
        await first.Loop.DisposeAsync();
        await first.Ctx.Fiber.DisposeAsync();

        // 崩溃残片：一个写了一半的 JSON 记录，没有结尾换行（上游 appendFile 的原文字面量）。
        var logs = Directory.GetFiles(root.Path, "*.jsonl", SearchOption.AllDirectories);
        Assert.Single(logs);
        await File.AppendAllTextAsync(logs[0], "{\"type\":\"assistant/chunk\",\"seq\":1,\"ti");

        // 生命周期 2：同一个 root 重挂。恢复在写打开时截断撕裂尾巴，
        // 再紧接在已提交前缀之后追加收口 —— no gap, no fragment。
        var second = await MountAsync(root.Path);
        var handle = await second.Agents.ResumeAsync(second.Ctx, new ResumeAgentOptions
        {
            ResumeSessionId = sessionId,
            AgentOptions = Mock,
        });

        var live = Assert.IsType<ReactLoopAgent>(handle.Agent).Session.SnapshotEvents();
        Assert.Equal<IEnumerable<string>>(
            ["turn/start", "turn/end", "session/end-seed"],
            live.Select(entry => entry.Type));
        await handle.Dispose();

        // ⚠️ 本仓补（排在盘上事件序列之前）：直接回到物理文件。截断没发生时，
        // 那半个记录会留在盘上、还会把后面追加的记录粘成一行畸形 JSON —— 这一格先红。
        var lines = await File.ReadAllLinesAsync(logs[0]);
        Assert.All(lines, line => Assert.False(line.Contains("assistant/chunk", StringComparison.Ordinal)));
        foreach (var line in lines)
        {
            using var document = System.Text.Json.JsonDocument.Parse(line);
            Assert.Equal(System.Text.Json.JsonValueKind.Object, document.RootElement.ValueKind);
        }

        Assert.Contains("session/end-seed", lines[^1], StringComparison.Ordinal);
        Assert.EndsWith("\n", await File.ReadAllTextAsync(logs[0]));

        // 上游那格：读回盘上的事件序列，序号必须连续、没有空洞、没有残片。
        var stored = await ReadStoredAsync(second, sessionId);
        Assert.Equal<IEnumerable<string>>(
            ["turn/start@0", "turn/end@1", "session/end-seed@2"],
            stored.Select(entry => $"{entry.Type}@{entry.Seq.Value}"));

        await second.Loop.DisposeAsync();
        await second.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>不带 meta 创建代理：会话 id 照给，但头上的 cwd 保持未定义（上游 <c>:572</c>）。</summary>
    /// <remarks>
    /// 上游两格是 <c>expect(agent.session.id).toBe('nometa-session')</c> 与
    /// <c>expect(agent.session.header.cwd).toBeUndefined()</c>。<b>第二格是主体</b>：
    /// 真后端的磁盘布局按 cwd 分项目目录，一个「没给 meta 就顺手塞个默认 cwd」的实现
    /// 会把会话写到另一个目录，而且从接口上完全看不出来。放在本片判，正好用上真物理头。
    /// </remarks>
    [Fact]
    public async Task CreateAgentWorksWithoutMetaNoCwd()
    {
        using var root = TempRoot.Create();
        var stack = await MountAsync(root.Path);
        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("nometa-session"),
            AgentOptions = Mock,
        });

        var session = Assert.IsType<ReactLoopAgent>(handle.Agent).Session;
        Assert.Equal("nometa-session", session.Id.Value);
        Assert.Null(session.Header.Cwd);

        await handle.Dispose();
        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>没装会话持久化后端时，恢复必须明确拒绝而不是空引用（上游 <c>:1081</c>）。</summary>
    /// <remarks>
    /// <b>这是本片的负对照。</b> 前两条都建立在「真后端在位」上；这一条故意<b>不装</b>后端，
    /// 判的还是那句可直接读的话：<c>cannot resume: session persistence is not configured
    /// (load a dsh-session-persistence backend)</c>。上游用 <c>rejects.toThrow(/session persistence
    /// is not configured/)</c>，本仓按同一字面量判包含。
    /// </remarks>
    [Fact]
    public async Task ResumeRejectsWhenSessionPersistenceIsNotConfigured()
    {
        var (ctx, loop, agents) = await MountWithoutBackendAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            agents.ResumeAsync(ctx, new ResumeAgentOptions
            {
                ResumeSessionId = Sid("nope"),
                AgentOptions = Mock,
            }));
        Assert.Contains("session persistence is not configured", error.Message, StringComparison.Ordinal);

        await loop.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>等价于上游 <c>seedStoredSession</c>：经持久化接缝写一条 turn/start，然后关句柄。</summary>
    private static async Task SeedAsync(Stack stack, SessionId id)
    {
        var session = stack.Sessions.Prepare(
            null,
            id,
            new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = "/w" } });
        var handle = await stack.Backend.CreateAsync(session.Header);
        await handle.AppendAsync([new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 }]);
        await handle.CloseAsync();
    }

    /// <summary>等价于上游 <c>readStoredEvents</c>：用一个读句柄读回物理校验过的日志。</summary>
    private static async Task<IReadOnlyList<SessionEvent>> ReadStoredAsync(Stack stack, SessionId id)
    {
        var read = await stack.Backend.OpenAsync(id, SessionAccess.Read);
        var result = await read.ReadAsync();
        await read.CloseAsync();
        return result.Events;
    }

    /// <summary>装好的栈；后端是<b>真</b> JSONL 服务，不是替身。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        JsonlSessionPersistence Backend);

    /// <summary>按上游 <c>mountPersistentHarness</c> 的顺序装一整套服务；<paramref name="root"/> 决定盘在哪。</summary>
    private static async Task<Stack> MountAsync(string root)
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

    /// <summary>同一套服务，但<b>刻意不装</b> <c>sessionPersistence</c>（上游 <c>:1081</c> 的 harness）。</summary>
    private static async Task<(Context Ctx, AgentLoop Loop, AgentRegistry Agents)> MountWithoutBackendAsync()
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
        _ = llm.RegisterAdapter(["mock"], new TextAdapter("x"));
        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = [] },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        return (ctx, loop, agents);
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
                "dsh-resume-torn-" + Guid.NewGuid().ToString("N"));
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
