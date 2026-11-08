namespace Dsh.AgentLoop.Tests;

using System.Reflection;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 错误链不可渲染时，耐久失败仍保留适配器交给它的 facts 而不是哨兵
/// （上游 <c>packages/core/agent-loop/tests/coverage-edges.spec.ts</c>
/// 的 <c>describe('unrenderable failure settlement')</c> <c>:452</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第二十七次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §309 收口 <c>:705</c> 后余账 2 条，逐格全数过完：<c>:750</c>
/// （<c>contract-regressions</c> 编译期 <c>switch</c> 窄化；上游注释明写
/// 「compile-time: this switch narrows; runtime: values flow through」，
/// 运行时两格断言结构恒真，本仓判别联合的 <c>switch</c> 表达式穷尽性已由
/// <c>StorageContractTests</c> 逐类型判过）维持；<c>C363</c>
/// （<c>config-session-id.spec.ts:381</c> 的效果树<b>子项</b>）虽被 §309
/// 证明「顶层标签可枚举」压过一次，但 <c>Fiber</c> 没有公开的 children 集合、
/// <c>Context.Inject</c> 的子 fiber 只被 <c>Effect.Disposer</c> 的闭包捕获
/// ⇒ 要落就得深挖闭包私有字段，按 §198「改钉等价后果、不新增差异号」
/// 不值得为一条判据把内部结构挖穿，仍记 <c>gap</c>。
/// <b>本片推翻的是 <c>:452</c> 连写多次的「真·结构性差异」</b>：
/// 账本从 §257 起写「本仓 <c>LlmError</c> 是 <c>sealed</c>、
/// <c>Message</c> 无法覆盖 ⇒ hostile getter 真·无等价物」，
/// §308 改记为「<c>ErrorChain</c> 直读不 catch」，§309 又收窄成
/// 「只影响 <c>catch</c> 右半、左半取 <c>llm.Failure</c>」。
/// <b>三层旧判都漏了同一件事</b>：<c>Exception.Message</c> 的背后是
/// <b>实例字段</b> <c>Exception._message</c>，而 <c>sealed</c> 只挡继承、
/// 挡不住实例级覆盖 —— 上游用
/// <c>Object.defineProperty(error, 'message', { get() { throw ... } })</c>
/// 在<b>实例</b>上盖掉 getter，本仓用一次反射把同一个实例的 backing field
/// 写成哨兵文本，就是同款的夹具写法等价物（§247／§309 反射探针先例）。
/// ⇒ <b>「<c>LlmError</c> sealed」≠「造不出链侧与 facts 的分叉」</b>。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305），实测分叉形状：</b>
/// <c>new LlmError("will become hostile", "SERVER", innerException: HostileAccessor)</c>
/// 再把 <c>_message</c> 写成 <c>"&lt;unrenderable value&gt;"</c> 之后：
/// <c>error.Message == "&lt;unrenderable value&gt;"</c>（链侧哨兵）、
/// <c>error.Failure.Message == "will become hostile"</c>（facts 原文）、
/// <c>HarnessErrors.RenderChain(error) == "&lt;unrenderable value&gt;"</c>
/// （带 sentinel 的渲染链也塌成哨兵）、<c>error.Code == "SERVER"</c>。
/// 于是「durable 取 facts 不取链」在本仓<b>第一次有了判别性</b>：
/// 把 <c>catch</c> 左半改成 <c>new LlmFailure(ErrorChain(error), llm.Code)</c>
/// 就会把哨兵写进 <c>turn/end</c>。
/// </para>
/// <para>
/// <b>⚠️ 换落点不补夹具（§198）：</b> 首版照上游把分叉异常放进
/// <c>MockAdapter</c> 脚本里抛，两条 <c>Assert.Same</c> 直接红 ——
/// 适配器抛错会先过 <c>AdapterFailures.Normalize</c>／请求失败链，
/// <c>LlmError</c> 被重新构造，实例级分叉在到达 <c>StepAsync.catch</c>
/// 之前就被抹平。改到 <c>agent/request</c> <b>提交前瀑布</b>抛同一个实例
/// （§288 <c>AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode</c>
/// 已证这条路上异常原样送达），分叉才保得住。
/// <b>这是形状差，不是行为差</b>：上游 <c>MockAdapter</c> 抛错 ⇒ 本仓
/// 提交前瀑布抛同一个实例；「请求真的发过一趟」相应改钉
/// 「瀑布真的命中过一次」＋「模型一次都没被调用」（按实测写形状）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>FinishErrorTurnEndTests</c> 三条逐字段判过 <c>LlmFailure</c> 六格，
/// 但它的 <c>LlmError</c> 由 <c>FinishChunk(new ErrorFinish(...))</c> 构造，
/// <c>Exception.Message</c> 与 <c>Failure.Message</c> <b>恒等</b> ⇒
/// 左右半在文本上分不开，<b>从不造链侧不可渲染的情形</b>；
/// ② <c>FailedTurnSettlementTests.RendersACodedErrorThrownFromAPlugin</c>
/// 抛的是未改写的 <c>LlmError('server overloaded','RATE_LIMIT')</c>，
/// 只判 coded 错误的耐久形状，不判哨兵；
/// ③ <c>ThrownValueSettlementTests</c> T2 判普通 <c>Exception</c> 走右半
/// <c>ErrorChain</c> → <c>UNKNOWN</c> ＋ <c>Assert.Same</c>，
/// 但那是<b>单档</b>、文案是 <c>'opaque waterfall value'</c>，从不与左半对比；
/// ④ <c>ConfiguredStartupTests.ContainsStartupAndObserverFailuresWhoseStringCoercionThrows</c>
/// 的 <c>UnrenderableValue</c> 判的是<b>启动报告链</b>上
/// <c>HarnessErrors.RenderChain</c> 的 <c>catch</c>，不是 <c>StepAsync</c> 收口链；
/// ⑤ §308／§309 的恢复判据不注入错误链。
/// ⇒ 全仓没有「链侧哨兵 ＋ facts 原文分叉 → 耐久 <c>turn/end</c> 取 facts」
/// 这一格，也没有「左右半两档在同一条判据里对比」。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// <c>Object.defineProperty(error, 'message', ...)</c> ⇒
/// 反射写 <c>Exception._message</c>（同一个<b>实例</b>的 backing field）；
/// 「hostile getter 抛」⇒ 链侧直接就是哨兵文本（上游断言只要求
/// <c>not.toBe('&lt;unrenderable value&gt;')</c>，不要求真的抛）；
/// <c>errorChain(...)</c> ⇒ 本仓 <c>ErrorChain</c> 直读 <c>error.Message</c>；
/// <c>&lt;unrenderable value&gt;</c> 哨兵 ⇒ <c>HarnessErrors.RenderChain</c>
/// 的现成字面量；<c>MockAdapter([() =&gt; throw error])</c> ⇒
/// 提交前 <c>agent/request</c> 瀑布一次性抛同一个实例（上段已证）；
/// <c>harness(adapter)</c> ⇒ <c>StartDriverAsync</c> ＋
/// <c>new ReactLoopAgent(...)</c>（§237 起惯例，<c>C264</c> 口径）；
/// <c>send(agent,'go')</c> ⇒ <c>Followup</c>；<c>waitForIdle</c> ⇒
/// 有界 <c>WhenIdleAsync()</c>。
/// ⚠️ 反射只出现在<b>测试夹具</b>里，生产零改动、不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 补格（否定断言必配成功路径正对照，§297／§302／§304–§309）：</b>
/// 只判「durable 不是哨兵」时「整条 <c>settle</c> 被废掉」也会绿 ⇒
/// T2 必须在失败回合之后 <b>真的跑完第二趟</b>
/// （瀑布放行、模型真的被调用、第二条 <c>CompletedTurnEnd</c>、Idle）；
/// 三条都配「瀑布真的命中过一次／错误真的发出过一次」的正对照；
/// T1 先判夹具自检（链侧确是哨兵、facts 确是原文），免得空分叉假绿；
/// T3 用<b>两档</b>把 <c>catch</c> 左右半一起钉住（属性组合 ≠ 固定单点）。
/// </para>
/// </remarks>
public sealed class UnrenderableFailureSettlementTests
{
    private const string FactsText = "will become hostile";
    private const string Sentinel = "<unrenderable value>";
    private const string ServerCode = "SERVER";
    private const string GoPrompt = "go";
    private const string AgainPrompt = "again";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>
    /// T1：链侧是哨兵、facts 是原文时，耐久 <c>turn/end</c> 仍逐字保留 facts
    /// 与 <c>SERVER</c> 码，<c>agent/error</c> 送达的是同一个异常实例
    /// （上游 <c>expect(errorChain(...)).not.toBe('&lt;unrenderable value&gt;')</c>）。
    /// </summary>
    [Fact]
    public async Task ADurableFailureKeepsItsFactsWhenTheErrorChainIsUnrenderable()
    {
        var error = UnrenderableError();

        // 夹具自检：分叉真的造出来了，不是空夹具把断言假绿。
        Assert.Equal(Sentinel, error.Message);
        Assert.Equal(FactsText, error.Failure.Message);
        Assert.Equal(Sentinel, HarnessErrors.RenderChain(error));
        Assert.Equal(ServerCode, error.Code);
        Assert.NotEqual(error.Message, error.Failure.Message);

        var run = await RunAsync(error);
        var failure = FailureOf(run.Stack);

        Assert.Equal(FactsText, failure.Message);
        Assert.NotEqual(Sentinel, failure.Message);
        Assert.Equal(ServerCode, failure.Code);
        Assert.Null(failure.Status);
        Assert.Null(failure.ProviderRetryAfterMs);
        Assert.Null(failure.RequestId);
        Assert.Null(failure.OffloadImages);

        var payload = Assert.Single(run.Errors);
        Assert.Same(error, payload.Error);
        Assert.Equal(1L, payload.Turn);
        Assert.Equal(1L, payload.Step);
        Assert.Equal(1, run.Gate.Calls);
        Assert.Empty(run.Stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, run.Stack.Agent.Status);
        Assert.Single(
            run.Stack.Session.SnapshotEvents().OfType<TurnEndEvent>(),
            entry => entry.Reason is ErrorTurnEnd);
    }

    /// <summary>
    /// T2：<c>agent/error</c> 与耐久 <c>turn/end</c> 用的是<b>同一份</b> facts
    /// （引用相等 ＋ record 逐位相等）；失败之后下一趟真的跑完
    /// （否定断言必配成功路径正对照）。
    /// </summary>
    [Fact]
    public async Task TheErrorNotificationAndTheDurableTurnEndShareTheSameAdapterFacts()
    {
        var error = UnrenderableError();
        var stack = await StartDriverAsync();
        var errors = ObserveErrors(stack);
        var gate = InstallThrow(stack, error);

        stack.Agent.Followup(Message(GoPrompt));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());

        var firstEnd = Assert.IsType<ErrorTurnEnd>(
            stack.Session.SnapshotEvents().OfType<TurnEndEvent>().First().Reason);
        Assert.Same(error.Failure, firstEnd.Error);
        Assert.Equal(error.Failure, firstEnd.Error);
        Assert.Same(error, Assert.Single(errors).Error);
        Assert.Equal(1, gate.Calls);

        // 成功路径正对照：不是「整条循环被废掉」，下一趟放行并真的开第二个回合。
        stack.Agent.Followup(Message(AgainPrompt));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());

        Assert.Equal(2, gate.Calls);
        Assert.Single(
            stack.Adapter.Requests,
            request => UserTexts(request).Contains(AgainPrompt));
        Assert.Collection(
            stack.Session.SnapshotEvents().OfType<TurnEndEvent>(),
            first => Assert.IsType<ErrorTurnEnd>(first.Reason),
            second => Assert.IsType<CompletedTurnEnd>(second.Reason));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// T3：<c>catch</c> 左右半两档对比 —— 分叉的 <c>LlmError</c> 走左半保住
    /// <c>SERVER</c> ＋ facts；普通异常走右半 <c>ErrorChain</c> ⇒
    /// <c>UNKNOWN</c> ＋ 链侧哨兵文本（属性组合 ≠ 固定单点）。
    /// </summary>
    [Fact]
    public async Task ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement()
    {
        var coded = await RunAsync(UnrenderableError());
        var plain = await RunAsync(new InvalidOperationException(Sentinel));

        Assert.Equal(ServerCode, FailureOf(coded.Stack).Code);
        Assert.Equal(FactsText, FailureOf(coded.Stack).Message);
        Assert.Equal(LlmErrorCodes.Unknown, FailureOf(plain.Stack).Code);
        Assert.Equal(Sentinel, FailureOf(plain.Stack).Message);

        // 两档都真的跑过：瀑布命中一次、错误发出一条、模型一次都没被调用、回到 Idle。
        Assert.Equal(1, coded.Gate.Calls);
        Assert.Equal(1, plain.Gate.Calls);
        Assert.Single(coded.Errors);
        Assert.Single(plain.Errors);
        Assert.Empty(coded.Stack.Adapter.Requests);
        Assert.Empty(plain.Stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, coded.Stack.Agent.Status);
        Assert.Equal(AgentStatus.Idle, plain.Stack.Agent.Status);
    }

    /// <summary>上游 <c>new LlmError('will become hostile','SERVER')</c> ＋ hostile getter 的等价物。</summary>
    /// <returns>链侧是哨兵、facts 仍是原文的 <c>LlmError</c>。</returns>
    private static LlmError UnrenderableError()
    {
        var error = new LlmError(
            FactsText, ServerCode, innerException: new HostileAccessor());
        var field = typeof(Exception).GetField(
            "_message", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(error, Sentinel);
        return error;
    }

    /// <summary>上游重写 <c>message</c> 让它抛的 getter；<c>RenderChain</c> 会把它塌成哨兵。</summary>
    private sealed class HostileAccessor : Exception
    {
        /// <inheritdoc />
        public override string Message => throw new InvalidOperationException("hostile accessor");
    }

    /// <summary>一次性在 <c>agent/request</c> 提交前瀑布抛同一个异常实例（§288 T2 同款）。</summary>
    private sealed class ThrowGate(Exception error)
    {
        private int _calls;

        /// <summary>瀑布被命中的次数。</summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <summary>瀑布回调：第一趟抛，之后一律放行到最内层。</summary>
        /// <param name="args">事件参数；末位是 <c>next</c>。</param>
        /// <returns>放行结果。</returns>
        public object? OnRequest(object?[] args)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                throw error;
            }

            return ((Func<object?>)args[^1]!)();
        }
    }

    /// <summary>装一次性抛错闸门。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="error">要抛的异常。</param>
    /// <returns>闸门（可数命中次数）。</returns>
    private static ThrowGate InstallThrow(DriverStack stack, Exception error)
    {
        var gate = new ThrowGate(error);
        _ = stack.Ctx.On(AgentEventNames.Request, gate.OnRequest);
        return gate;
    }

    /// <summary>读第 <paramref name="index"/> 条 <c>turn/end</c> 的耐久失败。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="index">序号。</param>
    /// <returns>耐久 <c>LlmFailure</c>。</returns>
    private static LlmFailure FailureOf(DriverStack stack, int index = 0)
    {
        var ends = stack.Session.SnapshotEvents().OfType<TurnEndEvent>().ToList();
        var reason = Assert.IsType<ErrorTurnEnd>(ends[index].Reason);
        return reason.Error;
    }

    /// <summary>把一趟请求里的用户消息压成逐字序列。</summary>
    /// <param name="request">那趟请求。</param>
    /// <returns>用户文本。</returns>
    private static List<string> UserTexts(GenerateOptions request) =>
    [.. request.Messages
        .Where(message => message.Role == "user")
        .SelectMany(message => message.Content)
        .OfType<TextBlock>()
        .Select(block => block.Text)];

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>订阅 <c>agent/error</c>，收下原始载荷（不是只收文案）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>收集到的载荷。</returns>
    private static List<AgentErrorPayload> ObserveErrors(DriverStack stack)
    {
        var errors = new List<AgentErrorPayload>();
        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            if (payload.Agent == stack.Agent)
            {
                lock (errors)
                {
                    errors.Add(payload);
                }
            }

            return null;
        });
        return errors;
    }

    /// <summary>装一整套驱动服务、跑一趟提交前失败并等静默。</summary>
    /// <param name="error">第一趟要抛的异常。</param>
    /// <returns>跑完的那一套与错误载荷。</returns>
    private static async Task<Run> RunAsync(Exception error)
    {
        var stack = await StartDriverAsync();
        var errors = ObserveErrors(stack);
        var gate = InstallThrow(stack, error);
        stack.Agent.Followup(Message(GoPrompt));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());
        return new Run(stack, errors, gate);
    }

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」。</summary>
    /// <param name="pending">要等的任务。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var won = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(20)))
            .ConfigureAwait(false);
        if (won != pending)
        {
            throw new TimeoutException("the agent never returned to idle");
        }

        await pending.ConfigureAwait(false);
    }

    /// <summary>装好的一套。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>一趟跑完的观测面。</summary>
    /// <param name="Stack">那一套。</param>
    /// <param name="Errors"><c>agent/error</c> 载荷。</param>
    /// <param name="Gate">一次性抛错闸门。</param>
    private sealed record Run(
        DriverStack Stack,
        List<AgentErrorPayload> Errors,
        ThrowGate Gate);

    /// <summary>装一整套服务（与 §257／§288／§304 同形）。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartDriverAsync(
        params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        var adapter = new ScriptedAdapter(
            script.Length == 0 ? [TextScript("after failure")] : script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // 显式传 caller：SessionStore.Enter 只给「已发布」的会话挂 publication（§255）。
        var session = store.Create(ctx, Sid("unrenderable"));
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

    /// <summary>上游 <c>MockAdapter</c> 的等价物：脚本用完后重复最后一趟。</summary>
    private sealed class ScriptedAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) : LlmAdapter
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

            await Task.CompletedTask;
        }
    }
}
