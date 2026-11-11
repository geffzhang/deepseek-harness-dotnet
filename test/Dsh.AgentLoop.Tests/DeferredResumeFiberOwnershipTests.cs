namespace Dsh.AgentLoop.Tests;

using System.Collections;
using System.Reflection;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 配置驱动的延后恢复把它的子 fiber 登记在一个具名的插件运行时之下，
/// 工厂拆解会连它一起摘掉；没拆的工厂在后端晚到时真的跑过那次恢复
/// （上游 <c>packages/core/agent-loop/tests/config-session-id.spec.ts</c> 的
/// <c>identity-nests the deferred resume fiber under its labeled owner effect</c>
/// <c>:381</c>，差异账 <c>C363</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：spec 支线余账归零后换口径，§198 第二十九次「旧判断被证伪后
/// 回头重判它压住的其它族」。</b> 先逐格盘完 <c>differences.jsonl</c>
/// 的 31 条 <c>gap</c>：多数（<c>C020</c>／<c>C047</c>／<c>C067</c>／
/// <c>C196</c>／<c>C228</c>／<c>C264</c>／<c>C289</c>／<c>C332</c>／
/// <c>C333</c>／<c>C361</c> 等）收口都要改生产代码，与「<c>src</c> 0 改动」
/// 的纪律冲突。<b><c>C363</c> 的 <c>decision</c> 自己写着</b>
/// 「这条判据今天在变异下是绿的（<c>mut_configured_startup.py</c> 的 M2）」
/// —— 既有退让判据
/// <c>DisposingTheLoopTearsDownTheDeferredResumeBeforeTheBackendArrives</c>
/// 只判「拆后 <c>agents.List()</c> 为空」，被所有权闸门兜住，且<b>没有成功路径
/// 正对照</b>（§297／§302／§304–§311）。按 §198，这正是该回头重判的一族。
/// ⚠️ §360 按实测更正：本段把 <c>C289</c> 列进「收口都要改生产代码」
/// 的多数族是 §346 时点的误判 —— B3.9b（<c>945792c</c>）已把
/// <c>token</c>／<c>parent</c>／<c>agent</c> 三格与判据一起落地，
/// <c>C289</c> 已结账为 <c>resolved</c>。上面旧措辞保留作历史，
/// 不再作为余账依据（按 §337 只加时效标注、不改写历史措辞）。
/// ⚠️ §362 按实测更正：本段还把 <c>C332</c> 列进「收口要改生产代码」的多数族，
/// 该条已由 §361 结账为 <c>resolved</c>；`C334` 也由 §362 结账。
/// 上面旧措辞保留作历史（按 §337 只加时效标注、不改写历史措辞）。
/// </para>
/// <para>
/// <b>⚠️ 旧理由「查不到父、子、标签」被逐层证伪：</b>§309 证明
/// <c>IEffectHandle.Label</c> 公开、<c>Fiber._disposables</c> 可反射枚举；
/// 本片再核到 <c>RegistryService.Values()</c> 与
/// <b><c>PluginRuntime.Fibers</c> 都是公开面</b> ——
/// <c>Context.Inject(..., $"agentLoop.resume({id})")</c> 创建的子 fiber
/// 就登记在那个具名 runtime 的 <c>Fibers</c> 里，装载后 <c>Count == 1</c>，
/// <c>Loop.DisposeAsync()</c> 之后连 runtime 一起从注册表消失。
/// <c>cause</c> 里真正剩下的只有 <c>children</c> 树这一层<b>形状</b>差：
/// 本仓 <c>Fiber</c> 构造把 <c>ctx.plugin()</c> 挂在<b>父 fiber</b> 上，
/// 上游把它挂在 owner effect 的 children 下。
/// ⇒ 不假装一比一落「子项树」，改钉它<b>唯一可观察的后果</b>：
/// 子 fiber 的登记／拆解与「没拆的工厂真的跑过恢复」这条双向正对照。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305），实测形状：</b>装载后
/// <c>Registry.Values()</c> 里恰好一个 <c>agentLoop.resume(main):1</c>；
/// 后端晚到且工厂没拆 ⇒ <c>ConfigStartFailed</c> 恰好一条；
/// 先拆再挂 ⇒ 零条、runtime 消失、 <c>agents.List()</c> 空。
/// 后端里没有 <c>deferred</c> 这份日志，所以恢复被咽下并上报
/// <c>SessionPersistenceNotFoundException</c> —— 这恰好是「真的跑过」
/// 的证据，不是「什么都没发生」。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>DisposingTheLoopTearsDownTheDeferredResumeBeforeTheBackendArrives</c>
/// 只判「拆后不发布」，且账本明记变异下是绿的；
/// ② <c>ConfigDrivenResumeSessionIdContinuesAPersistedSession</c>（<c>:436</c>）
/// 的后端在<b>装载之前</b>就挂，判的是「第二轮读回第一轮历史」，
/// 从不判「后端晚到」这个时序，也从不读 <c>Registry.Values()</c>；
/// ③ <c>SuppressesTheConfiguredRestoreFailureReportOnceTheLoopIsDisposed</c>
/// 只有「拆后不报告」这一半，没有「没拆会报告」的正对照；
/// ④ <c>ConfiguredStartupFailureReporter</c> 的其它判据判的是文案与观察点，
/// 不判插件运行时的登记／拆解。
/// ⇒ 全仓没有「<c>PluginRuntime.Fibers</c> 登记 → 拆解 → 双向报告」这条链。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// <c>loopFiber.getEffects().find(label === 'agentLoop.resume(main)')</c> ⇒
/// 公开 <c>ctx.Registry.Values()</c> 按 <c>Name</c> 找那个 runtime；
/// <c>resumeEffect.children.map(child =&gt; child.label) === ['ctx.plugin()']</c>
/// ⇒ 同一个 runtime 的 <c>Fibers</c> 恰好一条、且该 fiber 的 <c>Name</c>
/// 就是 <c>agentLoop.resume(main)</c>（本仓没有 children 树，
/// 插件装载 effect 挂在父 fiber 上，这是形状差、不是行为差）；
/// 「顶层再没有别的 <c>ctx.plugin()</c>」⇒ 改钉
/// 「顶层 <c>agentLoop.resume(main)</c> effect 恰好一条且 active，
/// 拆解后只有它转入 disposed，其它 runtime 仍在」。
/// <c>MockAdapter([])</c> ⇒ 一个只抛「会话不存在」的极简后端，
/// 只为触发依赖解析。反射只读<b>测试侧</b>的 <c>Fiber._disposables</c>
/// （§309／§311 先例），生产零改动、不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 补格（否定断言必配成功路径正对照）：</b>T1 先判注册表非空且含
/// <c>sessions</c>（探针读到真列表），免得空集合把存在性断言假绿；
/// T2 dispose 前先判 runtime 存在／effect active，dispose 后补
/// 「其它 runtime 仍在」（只拆这一族，不是把整个世界拆了）；
/// T3 两档对比（属性组合 ≠ 固定单点），没拆的一档补
/// 「runtime 仍在」，拆掉的一档判零报告＋零代理。
/// </para>
/// </remarks>
public sealed class DeferredResumeFiberOwnershipTests
{
    private const string ResumeFiberName = "agentLoop.resume(main)";
    private const string DeferredId = "deferred";

    private static SessionId Sid(string value) => new(value);

    private static ConfiguredAgent Resume() => new()
    {
        ConfigId = "main",
        ResumeSessionId = Sid(DeferredId),
        Options = new AgentOptions { Provider = "mock", Model = "mock" },
    };

    /// <summary>
    /// T1：装载一份「延后恢复」配置之后，注册表里恰好一个具名
    /// <c>agentLoop.resume(main)</c> 运行时、它名下恰好一条子 fiber，
    /// 顶层 owner effect 恰好一条且 active；后端没来，不该跑过恢复。
    /// </summary>
    [Fact]
    public async Task ADeferredResumeRegistersItsOwnNamedChildFiber()
    {
        var stack = await StartAsync();

        // 正对照：探针读到的是一份非空真注册表，不是空集合把存在性断言假绿。
        Assert.Contains(stack.Ctx.Registry.Values(), runtime => runtime.Name == "sessions");

        var runtime = Assert.Single(ResumeRuntimes(stack.Ctx));
        Assert.Equal(ResumeFiberName, runtime.Name);
        var child = Assert.Single(runtime.Fibers);
        Assert.Equal(ResumeFiberName, child.Name);

        Assert.Single(
            TopLevelEffects(stack.Ctx),
            row => row.Label == ResumeFiberName && !row.Disposed);
        Assert.Empty(stack.Agents.List());
        Assert.Empty(stack.Reported);
    }

    /// <summary>
    /// T2：工厂拆解把那一条子 fiber 连它的运行时一起摘掉；
    /// 顶层 owner effect 转入 disposed，其它 runtime 仍在；
    /// 拆后后端才到，什么都不发布也不报告。
    /// </summary>
    [Fact]
    public async Task DisposingTheLoopRetiresTheDeferredResumeChildFiber()
    {
        var stack = await StartAsync();

        // 正对照：拆之前确实登记过、effect 确实 active。
        Assert.Single(ResumeRuntimes(stack.Ctx));
        Assert.Single(
            TopLevelEffects(stack.Ctx),
            row => row.Label == ResumeFiberName && !row.Disposed);

        await stack.Loop.DisposeAsync();

        Assert.Empty(ResumeRuntimes(stack.Ctx));
        Assert.Single(
            TopLevelEffects(stack.Ctx),
            row => row.Label == ResumeFiberName && row.Disposed);
        Assert.Contains(stack.Ctx.Registry.Values(), runtime => runtime.Name == "sessions");

        _ = new MissingPersistence(stack.Ctx);
        await Task.Delay(60);

        Assert.Empty(stack.Agents.List());
        Assert.Empty(stack.Reported);
    }

    /// <summary>
    /// T3：双向正对照 —— 没拆的工厂在后端晚到时真的跑过那次恢复
    /// （一条 <c>ConfigStartFailed</c>，<c>SessionId</c> 是 <c>deferred</c>）；
    /// 先拆再挂后端则一条报告都没有、一个代理都没有。
    /// </summary>
    [Fact]
    public async Task ALiveLoopStillRunsTheDeferredResumeWhenTheBackendArrivesLate()
    {
        var live = await StartAsync();
        _ = new MissingPersistence(live.Ctx);
        await WaitForReportAsync(live);

        var report = Assert.Single(live.Reported);
        Assert.Equal(DeferredId, report.SessionId.Value);
        Assert.IsType<SessionPersistenceNotFoundException>(report.Error);
        Assert.Single(ResumeRuntimes(live.Ctx));
        Assert.Empty(live.Agents.List());

        var disposed = await StartAsync();
        await disposed.Loop.DisposeAsync();
        _ = new MissingPersistence(disposed.Ctx);
        await Task.Delay(60);

        Assert.Empty(disposed.Reported);
        Assert.Empty(disposed.Agents.List());
        Assert.Empty(ResumeRuntimes(disposed.Ctx));
    }

    /// <summary>注册表里名字为 <c>agentLoop.resume(main)</c> 的运行时。</summary>
    /// <param name="ctx">根上下文。</param>
    /// <returns>匹配到的运行时。</returns>
    private static List<PluginRuntime> ResumeRuntimes(Context ctx) =>
    [.. ctx.Registry.Values().Where(runtime => runtime.Name == ResumeFiberName)];

    /// <summary>一条 effect 的观测行（§309／§311 反射探针同款）。</summary>
    /// <param name="Label">标签。</param>
    /// <param name="Disposed">是否已进入销毁。</param>
    private sealed record EffectRow(string Label, bool Disposed);

    /// <summary>反射读调用方 fiber 上的 effect 标签与销毁状态。</summary>
    /// <param name="ctx">根上下文。</param>
    /// <returns>观测行。</returns>
    private static List<EffectRow> TopLevelEffects(Context ctx)
    {
        var field = typeof(Fiber).GetField(
            "_disposables", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var slots = Assert.IsAssignableFrom<IEnumerable>(field.GetValue(ctx.Fiber));
        var rows = new List<EffectRow>();
        foreach (var slot in slots)
        {
            if (slot is not IEffectHandle handle)
            {
                continue;
            }

            var state = slot.GetType().GetField(
                "_disposing", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(state);
            rows.Add(new EffectRow(handle.Label, state.GetValue(slot) is true));
        }

        return rows;
    }

    /// <summary>有界等一条失败报告：超时就红，别把「挂住」当成「慢」。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WaitForReportAsync(Stack stack)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            lock (stack.Reported)
            {
                if (stack.Reported.Count > 0)
                {
                    return;
                }
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        throw new TimeoutException("the deferred resume never reported its late backend");
    }

    /// <summary>装好的一套。</summary>
    /// <param name="Ctx">根上下文。</param>
    /// <param name="Loop">代理循环。</param>
    /// <param name="Agents">代理注册表。</param>
    /// <param name="Reported">收集到的启动失败报告。</param>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        AgentRegistry Agents,
        List<ConfigStartFailedPayload> Reported);

    /// <summary>装一整套服务与一份带「延后恢复」配置的工厂（后端故意不挂）。</summary>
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

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new TextAdapter("x"));
        var prompt = new PromptService(ctx, new SystemPromptConfig());

        var reported = new List<ConfigStartFailedPayload>();
        _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
        {
            lock (reported)
            {
                reported.Add((ConfigStartFailedPayload)args![0]!);
            }

            return null;
        });

        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = [Resume()] },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        return new Stack(ctx, loop, agents, reported);
    }

    /// <summary>一个只抛「会话不存在」的极简后端：只为触发延后恢复的依赖解析。</summary>
    private sealed class MissingPersistence : SessionPersistence
    {
        public MissingPersistence(Context ctx)
            : base(ctx)
        {
        }

        /// <inheritdoc />
        public override Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public override Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default) =>
            Task.FromException<ISessionHandle>(new SessionPersistenceNotFoundException(id));

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        /// <inheritdoc />
        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<SessionPersistenceSnapshot?>(null);

        /// <inheritdoc />
        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionPersistenceSnapshot>>([]);
    }

    /// <summary>立刻说完的假适配器：上游 <c>MockAdapter([])</c> 的等价物。</summary>
    private sealed class TextAdapter(string text) : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, text);
            yield return new BlockEndChunk(0, new TextBlock(text));
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask;
        }
    }
}
