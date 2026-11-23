namespace Dsh.Compaction.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Compaction;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.TokenMeter;

/// <summary>
/// 压缩装配的判据（§606）：把自动压缩挂到代理事件上。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组验的是"线接上了没有"。</b> §603 落了事务、§604 证明有效、§605 落了循环，
/// 但**没有一处把它们接到代理的步骤边界上**——于是那些函数只在判据里被调用过。
/// </para>
/// <para>
/// <b>⚠️ 用真的 <see cref="Context"/> 与一个最小代理替身。</b> 事件分派是本片的被测对象之一，
/// 替掉它等于什么都没验。
/// </para>
/// </remarks>
public sealed class CompactionPluginTests
{
    private const string Provider = "test";
    private const string Model = "model-a";

    /// <summary>一条用户消息（<c>EnterPreStep</c> 要的是消息本身，不是它的事件外壳）。</summary>
    /// <param name="tag">标签。</param>
    /// <returns>消息。</returns>
    private static UserMessage Prompt(string tag) =>
        new(new MessageId("p-" + tag), [new TextBlock(tag + new string('u', 1_600))], UserMessageSource.Instance);

    private static UserMessageEvent Turn(string tag, int chars = 1_600) =>
        new(new UserMessage(
            new MessageId("u-" + tag),
            [new TextBlock(tag + new string('u', chars))],
            UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static Session SessionWith(int rounds)
    {
        var session = Session.Create(new SessionId("plug"));
        for (var round = 0; round < rounds; round++) session.Append(Turn($"u{round}"));
        return session;
    }

    private static ResolvedCompactSpec Spec(long threshold = 8_192, int retries = 1) => new()
    {
        Target = new CompactionTarget(Provider, Model),
        ContextWindow = 200_000,
        ThresholdRatio = 0.8,
        ThresholdTokens = threshold,
        RetainTokens = 1_024,
        SummarizationProvider = string.Empty,
        SummarizationModel = string.Empty,
        MaxTokens = 512,
        CompactionRetries = retries,
        MaxOverflowRetries = 1,
    };

    private static Summarizer Concise() => (_, _, _) =>
        Task.FromResult(new SummaryResult([new TextBlock(new string('s', 200))], 50));

    /// <summary>把一层内层决定包成"待结算"的 object?。</summary>
    private static Func<object?> Returns(PreStepDecision decision) => () => Task.FromResult<object?>(decision);

    private static Func<object?> Returns(RequestErrorAction action) => () => Task.FromResult<object?>(action);


    /// <summary>走真实的事件分发跑一次前步钩子。</summary>
    /// <param name="context">挂载点。</param>
    /// <param name="agent">代理。</param>
    /// <param name="next">内层决定。</param>
    /// <param name="signal">控制信号。</param>
    /// <returns>最外层监听器的决定。</returns>
    /// <remarks>
    /// <b>⚠️ 用真的 <see cref="Context.Waterfall"/> 而不是直接调私有方法。</b>
    /// 分派本身是本片的被测对象——绕过它等于只验了函数体、没验"钩子挂上了没有"。
    /// </remarks>
    private static Task<PreStepDecision> RunPreStepAsync(
        Context context,
        IAgent agent,
        PreStepDecision next,
        CancellationToken signal = default) =>
        AgentEvents.SettleAsync<PreStepDecision>(
            context.Waterfall(
                AgentEventNames.PreStep,
                [
                    new AgentPreStepPayload
                    {
                        Agent = agent,
                        Turn = 1,
                        Step = 1,
                        Messages = [],
                        Signal = signal,
                    },
                    (Func<object?>)(() => Task.FromResult<object?>(next)),
                ],
                () => Task.FromResult<object?>(next)));

    /// <summary>走真实的事件分发跑一次请求失败钩子。</summary>
    /// <param name="context">挂载点。</param>
    /// <param name="agent">代理。</param>
    /// <param name="next">内层动作。</param>
    /// <param name="signal">控制信号。</param>
    /// <returns>最外层监听器的动作。</returns>
    private static Task<RequestErrorAction> RunRequestErrorAsync(
        Context context,
        IAgent agent,
        RequestErrorAction next,
        CancellationToken signal = default,
        string code = LlmErrorCodes.ContextWindowExceeded) =>
        AgentEvents.SettleAsync<RequestErrorAction>(
            context.Waterfall(
                AgentEventNames.RequestError,
                [
                    new AgentRequestErrorPayload
                    {
                        Agent = agent,
                        Turn = 1,
                        Step = 1,
                        Provider = Provider,
                        Failure = new LlmFailure("boom", code),
                        Signal = signal,
                    },
                    (Func<object?>)(() => Task.FromResult<object?>(next)),
                ],
                () => Task.FromResult<object?>(next)));

    [Fact]
    public void AttachRegistersBothHooks()
    {
        var context = new Context();

        using var attachment = CompactionPlugin.Attach(
            context,
            _ => Spec(),
            _ => Concise());

        Assert.NotNull(attachment);
    }

    [Fact]
    public async Task CompactionRunsEvenForARejectedStep()
    {
        // ⚠️ **这条判据的第一版结论是反的。** 我最初实现成"先取决定、被否决就不压"，
        //    并写判据去守它——**那是偏离上游的行为**。
        //
        //    上游的 pre-step 是：`if (!signal.aborted) { compactIfNeeded(...) } return next()`——
        //    **不看内层决定**。理由是：
        //    ①瀑布里内层的决定要等所有监听器跑完才知道，等它就得排到瀑布之后，
        //      那这一层就不在瀑布里了；
        //    ②**"这一步会不会被否决"不该决定"要不要腾地方"**——压力是持续的，
        //      省下这一次压缩，下一次仍旧要压。
        var summaryCalls = 0;
        var context = new Context();
        var agent = new TestAgent(SessionWith(30));

        using var _ = CompactionPlugin.Attach(
            context,
            s => Spec(),
            s => (_, _, _) =>
            {
                summaryCalls++;
                return Task.FromResult(new SummaryResult([new TextBlock(new string('s', 200))], 50));
            });

        var rejected = await RunPreStepAsync(context, agent, PreStepDecision.Reject);

        Assert.IsType<RejectPreStep>(rejected);
        Assert.True(summaryCalls > 0, "upstream compacts regardless of the inner decision");
    }

    [Fact]
    public async Task APreStepWithAnAbortedSignalSkipsCompaction()
    {
        // ⚠️ 上游唯一的门槛：`if (!signal.aborted)`。
        //    中止之后压出来的东西没人要，而压缩本身会不断检查取消。
        var summaryCalls = 0;
        var context = new Context();
        var agent = new TestAgent(SessionWith(30));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        using var _ = CompactionPlugin.Attach(
            context,
            s => Spec(),
            s => (_, _, _) =>
            {
                summaryCalls++;
                return Task.FromResult(new SummaryResult([new TextBlock(new string('s', 200))], 50));
            });

        var decision = await RunPreStepAsync(
            context, agent, new EnterPreStep([Prompt("m")]), cancellation.Token);

        Assert.IsType<EnterPreStep>(decision);
        Assert.Equal(0, summaryCalls);
    }

    [Fact]
    public async Task CompactionRunsBeforeAnEnteringStep()
    {
        var context = new Context();
        var session = SessionWith(30);
        var agent = new TestAgent(session);
        var summaryCalls = 0;

        using var _ = CompactionPlugin.Attach(
            context,
            s => Spec(),
            s => (_, _, _) =>
            {
                summaryCalls++;
                return Task.FromResult(new SummaryResult([new TextBlock(new string('s', 200))], 50));
            });

        var decision = await RunPreStepAsync(context, agent, new EnterPreStep([Prompt("m")]));

        Assert.IsType<EnterPreStep>(decision);
        Assert.True(summaryCalls > 0, "the summarizer must have run for an entering step");
    }

    [Fact]
    public async Task TheStepDecisionIsPassedThroughUnchanged()
    {
        // ⚠️ 压缩不参与"这一步进不进"的决定。改它会让压缩意外地能阻止用户的对话继续。
        var context = new Context();
        var session = SessionWith(30);
        var agent = new TestAgent(session);
        var enter = new EnterPreStep([Prompt("m")]);

        using var _ = CompactionPlugin.Attach(context, s => Spec(), s => Concise());

        var decision = await RunPreStepAsync(context, agent, enter);

        Assert.Same(enter, decision);
    }

    [Fact]
    public async Task AFailingSummaryDoesNotBreakTheStep()
    {
        // ⚠️ 上游：*"step compaction failed: …; continuing the turn"*——
        //    一次压缩失败不该让用户的对话中断。
        var context = new Context();
        var session = SessionWith(30);
        var agent = new TestAgent(session);
        var warnings = new List<string>();
        var enter = new EnterPreStep([Prompt("m")]);

        using var _ = CompactionPlugin.Attach(
            context,
            s => Spec(),
            s => (_, _, _) => Task.FromException<SummaryResult>(new InvalidOperationException("model down")),
            warn: warnings.Add);

        var decision = await RunPreStepAsync(context, agent, enter);

        // 决定照原样透传。
        Assert.Same(enter, decision);
        // 而且确实报了 warn（不是静默吞掉）。
        Assert.Single(warnings);
        Assert.Contains("continuing the turn", warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task OverflowCompactionAsksForARetry()
    {
        // ⚠️ 腾出了地方 ⇒ 必须请求重试。不重试等于"腾了地方但没再试"，
        //    而调用方只看到一次失败。
        var context = new Context();
        var session = SessionWith(30);
        var agent = new TestAgent(session);

        using var _ = CompactionPlugin.Attach(
            context,
            s => Spec(threshold: 1_000_000),
            s => Concise());

        var action = await RunRequestErrorAsync(context, agent, RequestErrorAction.NoRetry)
            ;

        Assert.Same(RequestErrorAction.Retry, action);
    }

    [Fact]
    public async Task OverflowCompactionFallsThroughWhenNothingCanBeCompacted()
    {
        // ⚠️ 压不动时要把决定交回给别的监听器——"帮不上忙还吞掉错误"会让真正的失败消失。
        var context = new Context();
        var session = SessionWith(1);
        var agent = new TestAgent(session);

        using var _ = CompactionPlugin.Attach(context, s => Spec(), s => Concise());

        var action = await RunRequestErrorAsync(context, agent, RequestErrorAction.NoRetry)
            ;

        Assert.Same(RequestErrorAction.NoRetry, action);
    }

    [Fact]
    public async Task DisposingTheAttachmentDetachesBothHooks()
    {
        // ⚠️ 摘钩必须显式：留下一个挂了钩的静态表会让"卸载插件"变成"它还在偷偷跑"。
        var context = new Context();
        var session = SessionWith(30);
        var agent = new TestAgent(session);
        var calls = 0;

        var attachment = CompactionPlugin.Attach(
            context,
            s => Spec(),
            s => (_, _, _) => { calls++; return Task.FromResult(new SummaryResult([new TextBlock("s")], 1)); });

        attachment.Dispose();
        attachment.Dispose(); // 幂等

        var decision = await RunPreStepAsync(context, agent, new EnterPreStep([Prompt("m")]));

        Assert.IsType<EnterPreStep>(decision);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ARequestErrorThatIsNotAContextOverflowIsLeftAlone()
    {
        // ⚠️ **第 1 层：只认 CONTEXT_WINDOW_EXCEEDED。**
        //    不筛这一条会把认证失败、限流、网络错都当成溢出——那时压缩毫无用处，
        //    还白花一次模型调用，甚至可能把真正的错误盖掉。
        var summaryCalls = 0;
        var context = new Context();
        var agent = new TestAgent(SessionWith(30));

        using var _ = CompactionPlugin.Attach(
            context,
            s => Spec(),
            s => (_, _, _) =>
            {
                summaryCalls++;
                return Task.FromResult(new SummaryResult([new TextBlock(new string('s', 200))], 50));
            });

        var action = await RunRequestErrorAsync(
            context, agent, RequestErrorAction.NoRetry, code: "UNAUTHORIZED");

        Assert.Same(RequestErrorAction.NoRetry, action);
        Assert.Equal(0, summaryCalls);
    }

    [Fact]
    public async Task OverflowRetriesAreBoundedByTheBudget()
    {
        // ⚠️ **第 3 层：重试预算。** 没有它，一次永远压不下来的会话会在每次失败时重试——
        //    **无限循环**。
        var context = new Context();
        var agent = new TestAgent(SessionWith(30));

        using var _ = CompactionPlugin.Attach(
            context,
            s => new ResolvedCompactSpec
            {
                Target = new CompactionTarget(Provider, Model),
                ContextWindow = 200_000,
                ThresholdRatio = 0.8,
                ThresholdTokens = 1_000_000,   // 永远"未达标" ⇒ 每次都想重试
                RetainTokens = 1_024,
                SummarizationProvider = string.Empty,
                SummarizationModel = string.Empty,
                MaxTokens = 512,
                CompactionRetries = 1,
                MaxOverflowRetries = 1,
            },
            s => Concise());

        var first = await RunRequestErrorAsync(context, agent, RequestErrorAction.NoRetry);
        Assert.Same(RequestErrorAction.Retry, first);

        // ⚠️ **第二次必须在预算上被拦住。** 但第一次压完之后已经"没得压了"——
        //    那时 `replaceGeneration` 不再变，"没改动"那条也会让它返回 NoRetry。
        //    **两条规则都会给出同一个答案，所以这条判据分辨不出预算有没有生效。**
        //
        //    补一条**只看预算**的：`MaxOverflowRetries = 0` ⇒ 第一次就该交回内层。
        var second = await RunRequestErrorAsync(context, agent, RequestErrorAction.NoRetry);
        Assert.Same(RequestErrorAction.NoRetry, second);

        var zeroBudgetContext = new Context();
        var zeroBudgetAgent = new TestAgent(SessionWith(30));
        using var _zero = CompactionPlugin.Attach(
            zeroBudgetContext,
            s => new ResolvedCompactSpec
            {
                Target = new CompactionTarget(Provider, Model),
                ContextWindow = 200_000,
                ThresholdRatio = 0.8,
                ThresholdTokens = 1_000_000,
                RetainTokens = 1_024,
                SummarizationProvider = string.Empty,
                SummarizationModel = string.Empty,
                MaxTokens = 512,
                CompactionRetries = 1,
                MaxOverflowRetries = 0,
            },
            s => Concise());

        var noBudget = await RunRequestErrorAsync(
            zeroBudgetContext, zeroBudgetAgent, RequestErrorAction.NoRetry);

        Assert.Same(RequestErrorAction.NoRetry, noBudget);
    }

    [Fact]
    public void RejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(
            () => CompactionPlugin.Attach(null!, _ => Spec(), _ => Concise()));
        Assert.Throws<ArgumentNullException>(
            () => CompactionPlugin.Attach(new Context(), null!, _ => Concise()));
        Assert.Throws<ArgumentNullException>(
            () => CompactionPlugin.Attach(new Context(), _ => Spec(), null!));
    }

    /// <summary>压缩装配测试用的最小代理替身。</summary>
    /// <remarks>
    /// <b>⚠️ 只实现被测代码真正会碰的成员。</b> 其余抛异常——那让"压缩意外碰了别的成员"
    /// 变成一次响亮的失败，而不是静默通过。
    /// </remarks>
    private sealed class TestAgent : IAgent
    {
        public TestAgent(Session session)
        {
            Session = session;
            Id = session.Header.Id;
        }

        public SessionId Id { get; }

        public AgentOptions Options { get; } = new();

        public Session Session { get; }

        public IInbox Inbox => throw new NotSupportedException("no pending input in this double");

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = new();

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("not used by compaction");

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) => task(CancellationToken.None);

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("not used by compaction");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("not used by compaction");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("not used by compaction");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("not used by compaction");
    }
}
