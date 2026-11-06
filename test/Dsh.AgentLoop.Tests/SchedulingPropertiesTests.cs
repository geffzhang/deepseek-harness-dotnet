namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// <c>agent loop scheduling properties</c> 整族三条
/// （上游 <c>packages/core/agent-loop/tests/properties.spec.ts</c> 的
/// <c>:110</c>／<c>:138</c>／<c>:160</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 换族，落在「规划过但一直没落」的属性测试族。</b>
/// §273 收口 <c>worked example</c> 之后余账是
/// <c>interception</c> 14（<c>agent/created</c> 三条已被
/// <c>ResumeRoundTripTests</c>／<c>AgentRegistryTests</c>／§273 T1 逐格覆盖，
/// <c>agent/pre-step</c> 余下的是 <c>await Promise.resolve()</c> 微任务时序族）、
/// <c>derived-cache</c> 第二 <c>describe</c> 3（<c>:111</c> 的引用身份已被
/// <c>SurfaceFoldTests</c> 的 <c>Assert.Same</c>、<c>:125</c> 被 <c>Assert.Null</c> 覆盖）、
/// <c>tool-order</c> 1、<c>contract-regressions</c> 20（分散在 9 个 <c>describe</c>、
/// 最大的 <c>abort during tool execution</c> 已被 §262 落 3 只剩 2）。
/// 按「支线凑不成一族就换族」重新量 68 个 core spec：
/// <c>serial-listener-review.spec.ts</c> 恰好 3 条同族，但夹具要
/// <c>dsh-file-reference-local</c>／<c>dsh-subagent*</c>／testkit 等多个未移植包；
/// <c>request-freeze.spec.ts</c> 全靠 <c>Object.isFrozen</c>／<c>vi.spyOn(deepFreeze)</c>；
/// <c>system-prompt-admission.spec.ts</c> 要 <c>installModelSelection</c>／
/// <c>toPiContext</c>／<c>deferLoading</c>；<c>canonical-envelopes.spec.ts</c> 已被
/// <c>CanonicalEnvelopeTests</c>（114 条）＋<c>NativeCodecTests</c>（12 条）覆盖；
/// <c>execution-mode.spec.ts</c> 已在 §241 落 6、余 4 条各有结构性理由；
/// <c>fork.spec.ts</c> 已被 <c>SessionStoreForkTests</c>／<c>SessionForkSeedTests</c> 逐格覆盖。
/// <b><c>agent-loop/tests/properties.spec.ts</c> 是唯一一个整 <c>describe</c> 三条、
/// 生产行为本仓具备、而 <c>test/</c> 与账本里零引用的族</b> ——
/// roadmap 第 174 行只写了「属性测试对应上游 <c>properties.spec.ts</c>」的规划，
/// 从未落地；<c>test/**/*.cs</c> 搜 <c>FsCheck</c>／<c>properties.spec.ts</c> 零命中。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ReactLoopAgentTests.AFollowupOpensOneTurnAndOneStep</c> 只发<strong>一条</strong>，
/// 判「一次 followup 开一个回合一步」，不判 N 条排队时的映射；
/// ② <c>BoundaryObserverContainmentTests</c> 的
/// <c>Assert.Equal(new List&lt;long&gt; { 1, 2 }, ...)</c> 是<strong>两条</strong>回合编号，
/// 且是「观察者抛错后仍收敛」的补格、两条 send 之间明确等过 idle，
/// 不判同步 burst、不判 <c>userMessageCountsByTurn</c>、不判状态轨迹；
/// ③ <c>ConsumedWorkTests</c> 是手工 <c>Session.Append</c> 构造事件喂<strong>读侧投影</strong>，
/// 一次驱动器都没跑；
/// ④ <c>AbortedToolBatchContextsTests</c> 判中止批次的 contexts，不是 FIFO 排队；
/// ⑤ <c>ConfiguredStartupTests</c> 判配置启动的 2 个 <c>turn/start</c>，是启动路径不是调度性质；
/// ⑥ <c>TurnBoundaryDecisionsTests</c> 判一个回合内的决定分支，不判跨回合编号。
/// <b>「两条回合编号判过 ≠ 任意 N 条消息在三种调度下都一消息一回合判过」</b>（§253）。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明（夹具写法等价物，不新增差异号）：</b>
/// ① 上游 <c>fc.assert(fc.asyncProperty(fc.array(fc.string(...))), { numRuns: 25 })</c>
/// 是 FsCheck 属性测试；本仓 <c>test/</c> 没有属性测试设施 ⇒ 改用<strong>固定边界样本</strong>
/// （1 条／2 条／6 条 = 上游 <c>minLength:1</c>／<c>maxLength:6</c>；顺序族 1／3／5 条 =
/// 上游 <c>maxLength:5</c>），每组覆盖同一条不变量；期望值仍按上游
/// <c>texts.map((_, i) =&gt; i + 1)</c>／<c>texts.map(() =&gt; 1)</c> 逐格生成。
/// ② 上游 <c>ctx.agentLoop.create(SessionId('a'), ...)</c> ⇒ 无装载层（<c>C264</c>），
/// 照 §237 起惯例直接 <c>new ReactLoopAgent(...)</c>；这三条不判创建公告，
/// 连 <c>AgentRegistry</c> 都不需要。
/// ③ 上游 <c>EchoAdapter</c> 每次都回同一个 <c>'ok'</c> ⇒ 本仓
/// <c>ScriptedAdapter</c> 的 <c>script[Math.Min(index, script.Count - 1)]</c>
/// 本来就会重复最后一趟，只给一趟 <c>TextScript("ok")</c> 即可。
/// ④ 上游 <c>nextIdle</c> 订阅 <c>agent/status</c> 的 idle 边 ⇒
/// 本仓 <c>WhenIdleAsync()</c> 等静默（§254）；顺序族逐条等、混合族按需等、最后统一等。
/// ⑤ 上游 <c>recordStatus</c> 收的是字符串 <c>'idle' | 'running'</c>，
/// <c>expect(trace).toEqual(['running', 'idle'])</c>；本仓 <c>AgentStatus</c> 是封闭枚举 ⇒
/// 夹具逐值映射回上游字面量，<b>期望值仍逐字抄上游</b>（§273 同款）。
/// ⑥ 上游 <c>assertLegalStatusTrace</c> 的「值只能是 idle／running、
/// 相邻不重复」在本仓由两态枚举＋<c>SetPhase</c> 的去重<strong>结构性恒真</strong> ⇒
/// 改钉等价后果：状态通知恰好 2 条、首 running 末 idle、没有重复（与第 ⑤ 格合钉）。
/// ⑦ 上游 <c>userMessageTexts</c> 用 <c>content.flatMap(...).join('')</c> ⇒
/// 本仓 <c>string.Concat(Content.OfType&lt;TextBlock&gt;().Select(b =&gt; b.Text))</c>；
/// <c>turnNumbers</c>／<c>turnEndNumbers</c>／<c>userMessageCountsByTurn</c> ⇒
/// <c>SnapshotEvents()</c> 上的类型谓词投影（<c>OfType&lt;TurnStartEvent&gt;()</c> 等）。
/// ⑧ ⚠️ **同步 burst 的「同一个 tick」要靠可控闸门**：上游靠 JS 微任务边界，
/// N 次 <c>followup</c> 都在驱动器真正开跑之前排队，于是状态轨迹只有一段
/// <c>running → idle</c>；本仓 <c>KickAsync</c> 是 <c>Task</c>，纯同步脚本会让第一趟
/// 模型请求当场结算完，后续 <c>Followup</c> 各自再唤醒一次 ⇒ 实测变成
/// <c>['running','idle','running','idle']</c>。照 §254「<c>Promise.resolve()</c> ⇒
/// <c>TaskCompletionSource</c> 可控闸门」的等价物，夹具给<strong>首趟请求</strong>挂一个
/// 未放行的 <c>TCS</c>：发完 N 条之后才放行，于是所有消息确实在驱动器开跑前排好队，
/// <b>上游 :129 的字面量 <c>['running','idle']</c> 逐字成立</b>；并补一格
/// 「闸门未放行时 <c>WhenIdleAsync()</c> 不许完成」钉住闸门真的挂住了活动。
/// 这是测试夹具的时序等价物，<b>不是产品差异、不新增差异号</b>。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// 三条上游只判日志里的消息文本／回合编号／每回合消息数；
/// 「回合开了但模型一次没调」「turn/end 不是 completed」「结束时还停在 running」
/// 也全绿 ⇒ 每条都补请求恰好 N 次、<c>turn/end</c> 恰好 N 条且全部
/// <c>CompletedTurnEnd</c>、每回合恰好 1 条 <c>user/message</c>、终局 Idle。
/// T1 另补「闸门未放行时 <c>WhenIdleAsync()</c> 不许完成」，
/// 与上游 <c>['running','idle']</c> 合钉「N 个回合在同一个驱动器活动里跑完」；
/// T3 另补「全 same-tick／全 settled／混合」三组都得到同一映射
/// （调度时序不改变消息到回合的对应）。
/// <b>断言一律写在动作的后果上；否定断言配正对照；「位置」也是判据。</b>
/// </para>
/// </remarks>
public sealed class SchedulingPropertiesTests
{
    /// <summary>同步 burst 的边界样本（上游 <c>minLength:1</c>／<c>maxLength:6</c>）。</summary>
    private static readonly string[][] BurstSamples =
    [
        ["a"],
        ["a", "b"],
        ["a", "b", "c", "d", "e", "f"],
    ];

    /// <summary>顺序 send 的边界样本（上游 <c>minLength:1</c>／<c>maxLength:5</c>）。</summary>
    private static readonly string[][] SequentialSamples =
    [
        ["a"],
        ["a", "b", "c"],
        ["a", "b", "c", "d", "e"],
    ];

    /// <summary>混合调度里的一步：文本，以及这一步要不要等静默。</summary>
    /// <param name="Text">这一步发的话。</param>
    /// <param name="Settle">发完之后要不要等静默。</param>
    private sealed record Step(string Text, bool Settle);

    /// <summary>混合样本：全 same-tick／全 settled／交替（上游 <c>maxLength:6</c>）。</summary>
    private static readonly Step[][] MixedSamples =
    [
        [new Step("a", false), new Step("b", false), new Step("c", false)],
        [new Step("a", true), new Step("b", true), new Step("c", true)],
        [
            new Step("a", false), new Step("b", true), new Step("c", false),
            new Step("d", true), new Step("e", false), new Step("f", true),
        ],
    ];

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>把封闭枚举映射回上游的状态字面量（形状差，见类头注 ⑤）。</summary>
    /// <param name="status">状态迁移的终点。</param>
    /// <returns>上游 <c>agent/status</c> 的二选一字面量。</returns>
    private static string StatusText(AgentStatus status) =>
        status switch
        {
            AgentStatus.Running => "running",
            AgentStatus.Idle => "idle",
            _ => throw new InvalidOperationException("unknown agent status"),
        };

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器（只有一趟 <c>ok</c>，之后重复它）。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>装一整套驱动服务（与 §255／§260／§273 同形）。</summary>
    /// <param name="gate">可选的时序闸门：只挂住首趟模型请求（同步 burst 的形状差 ⑧）。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartDriverAsync(TaskCompletionSource? gate = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();

        var adapter = new ScriptedAdapter([TextScript("ok")], gate);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("a"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        return new DriverStack(ctx, agent, session, adapter);
    }

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">文本。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>上游 <c>userMessageTexts</c>：按落盘序取每条用户消息的拼接文本。</summary>
    /// <param name="log">会话日志快照。</param>
    /// <returns>文本列表。</returns>
    private static List<string> UserMessageTexts(IReadOnlyList<SessionEvent> log) =>
        [.. log.OfType<UserMessageEvent>()
            .Select(entry => string.Concat(
                entry.Message.Content.OfType<TextBlock>().Select(block => block.Text)))];

    /// <summary>上游 <c>turnNumbers</c>：每个 <c>turn/start</c> 的回合号。</summary>
    /// <param name="log">会话日志快照。</param>
    /// <returns>回合号列表。</returns>
    private static List<long> TurnNumbers(IReadOnlyList<SessionEvent> log) =>
        [.. log.OfType<TurnStartEvent>().Select(entry => entry.Turn)];

    /// <summary>上游 <c>turnEndNumbers</c>：每个 <c>turn/end</c> 的回合号。</summary>
    /// <param name="log">会话日志快照。</param>
    /// <returns>回合号列表。</returns>
    private static List<long> TurnEndNumbers(IReadOnlyList<SessionEvent> log) =>
        [.. log.OfType<TurnEndEvent>().Select(entry => entry.Turn)];

    /// <summary>上游 <c>userMessageCountsByTurn</c>：每个回合里的用户消息条数。</summary>
    /// <param name="log">会话日志快照。</param>
    /// <returns>每个回合一个计数。</returns>
    private static List<int> UserMessageCountsByTurn(IReadOnlyList<SessionEvent> log)
    {
        var counts = new List<int>();
        foreach (var entry in log)
        {
            if (entry is TurnStartEvent)
            {
                counts.Add(0);
            }
            else if (entry is UserMessageEvent && counts.Count > 0)
            {
                counts[^1]++;
            }
        }

        return counts;
    }

    /// <summary>三条共有的补格：请求数、终局、每回合一条消息、状态 Idle。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="log">会话日志快照。</param>
    /// <param name="count">期望的回合数。</param>
    /// <param name="sample">样本标签（失败时能看出是哪一组）。</param>
    private static void AssertSettled(
        DriverStack stack,
        IReadOnlyList<SessionEvent> log,
        int count,
        string sample)
    {
        Assert.True(
            stack.Adapter.Requests.Count == count,
            $"[{sample}] 期望 {count} 次请求，实际 {stack.Adapter.Requests.Count}");
        var ends = log.OfType<TurnEndEvent>().ToList();
        Assert.True(ends.Count == count, $"[{sample}] 期望 {count} 条 turn/end，实际 {ends.Count}");
        Assert.All(ends, entry => Assert.IsType<CompletedTurnEnd>(entry.Reason));
        Assert.Equal(
            Enumerable.Repeat(1, count).ToList(),
            UserMessageCountsByTurn(log));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:110</c>：同一个同步 tick 里连发 N 条，每条各自占一个严格递增的回合。
    /// </summary>
    /// <remarks>
    /// 上游五格：<c>userMessageTexts</c> 逐字等于 <c>texts</c>、
    /// <c>turnNumbers</c>／<c>turnEndNumbers</c> 等于 <c>1..N</c>、
    /// <c>userMessageCountsByTurn</c> 全是 1、<c>trace</c> 逐字 <c>['running','idle']</c>。
    /// 补格见类头注 —— 尤其闸门未放行不许收敛，与状态轨迹合钉「N 个回合在同一个活动里跑完」。
    /// </remarks>
    [Fact]
    public async Task ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn()
    {
        foreach (var texts in BurstSamples)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stack = await StartDriverAsync(gate);
            var sample = string.Join(",", texts);
            var trace = new List<string>();
            _ = stack.Ctx.On(AgentEventNames.Status, args =>
            {
                var payload = Assert.IsType<AgentStatusPayload>(args[0]);
                trace.Add(StatusText(payload.Status));
                return null;
            });

            // 一个同步 tick 里全部发出去：首趟请求被闸门挂住，它们都在驱动器开跑之前排队。
            foreach (var text in texts)
            {
                stack.Agent.Followup(Message(text));
            }

            // 形状差 ⑧ 的正对照：闸门未放行时活动不许收敛（证明闸门真的挂住了驱动器）。
            var idle = stack.Agent.WhenIdleAsync();
            Assert.False(idle.IsCompleted, $"[{sample}] 闸门未放行时活动不该已经收敛");
            gate.SetResult();
            await idle;

            var log = stack.Session.SnapshotEvents().ToList();
            var expected = Enumerable.Range(1, texts.Length).Select(index => (long)index).ToList();

            // 上游 :124 / :126 / :127 / :128。
            Assert.Equal(texts.ToList(), UserMessageTexts(log));
            Assert.Equal(expected, TurnNumbers(log));
            Assert.Equal(expected, TurnEndNumbers(log));
            Assert.Equal(Enumerable.Repeat(1, texts.Length).ToList(), UserMessageCountsByTurn(log));
            // 上游 :129（枚举映射回字面量后逐字抄）。
            Assert.Equal(["running", "idle"], trace);

            // 补格：每个回合都真的调了模型、都以 completed 收口、结束在 Idle。
            AssertSettled(stack, log, texts.Length, sample);
        }
    }

    /// <summary>
    /// 上游 <c>:138</c>：逐条等静默地发 N 次，仍然得到 N 个编号递增的回合。
    /// </summary>
    /// <remarks>上游两格：<c>turnNumbers</c> 等于 <c>1..N</c>、<c>userMessageTexts</c> 逐字等于 <c>texts</c>。</remarks>
    [Fact]
    public async Task SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers()
    {
        foreach (var texts in SequentialSamples)
        {
            var stack = await StartDriverAsync();
            var sample = string.Join(",", texts);

            foreach (var text in texts)
            {
                stack.Agent.Followup(Message(text));
                await stack.Agent.WhenIdleAsync();
            }

            var log = stack.Session.SnapshotEvents().ToList();
            var expected = Enumerable.Range(1, texts.Length).Select(index => (long)index).ToList();

            // 上游 :151 / :152。
            Assert.Equal(expected, TurnNumbers(log));
            Assert.Equal(texts.ToList(), UserMessageTexts(log));

            // 补格：turn/end 编号同序、每回合一条消息、请求数与终局。
            Assert.Equal(expected, TurnEndNumbers(log));
            AssertSettled(stack, log, texts.Length, sample);
        }
    }

    /// <summary>
    /// 上游 <c>:160</c>：混合「已静默」与「同一 tick」的发法，消息到回合的映射不变。
    /// </summary>
    /// <remarks>
    /// 上游四格：<c>userMessageTexts</c>、<c>turnNumbers == 1..N</c>、
    /// <c>turnEndNumbers == turns</c>、<c>userMessageCountsByTurn</c> 全是 1。
    /// </remarks>
    [Fact]
    public async Task MixedSettledAndSameTickSendsPreserveOneTurnPerMessage()
    {
        foreach (var steps in MixedSamples)
        {
            var stack = await StartDriverAsync();
            var sample = string.Join(",", steps.Select(step => step.Text));

            foreach (var step in steps)
            {
                stack.Agent.Followup(Message(step.Text));
                if (step.Settle)
                {
                    await stack.Agent.WhenIdleAsync();
                }
            }

            // 上游 `await lastIdle`：覆盖最后一段没等过的活动。
            await stack.Agent.WhenIdleAsync();

            var log = stack.Session.SnapshotEvents().ToList();
            var expected = Enumerable.Range(1, steps.Length).Select(index => (long)index).ToList();
            var texts = steps.Select(step => step.Text).ToList();

            // 上游 :182 / :185 / :186 / :187。
            Assert.Equal(texts, UserMessageTexts(log));
            Assert.Equal(expected, TurnNumbers(log));
            Assert.Equal(expected, TurnEndNumbers(log));
            Assert.Equal(Enumerable.Repeat(1, steps.Length).ToList(), UserMessageCountsByTurn(log));

            // 补格：请求数与终局；三组样本都得到同一映射（时序不改变对应）。
            AssertSettled(stack, log, steps.Length, sample);
        }
    }

    /// <summary>上游 <c>EchoAdapter</c> 的脚本化等价物：一趟 <c>ok</c>，之后重复它。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <param name="gate">可选的时序闸门：只挂住首趟请求（同步 burst 形状差 ⑧）。</param>
    private sealed class ScriptedAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script,
        TaskCompletionSource? gate) : LlmAdapter
    {
        private int _calls;

        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            lock (Requests)
            {
                Requests.Add(options);
            }

            if (index == 0 && gate is not null)
            {
                await gate.Task.ConfigureAwait(false);
            }

            var step = script[Math.Min(index, script.Count - 1)];
            await foreach (var chunk in step(options).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        /// <summary>把一批 chunk 交出去，不引入任何额外的调度点。</summary>
        /// <param name="chunks">这批 chunk。</param>
        /// <returns>异步流。</returns>
        internal static async IAsyncEnumerable<StreamChunk> Yield(StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
