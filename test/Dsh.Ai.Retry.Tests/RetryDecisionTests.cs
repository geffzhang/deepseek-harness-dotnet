namespace Dsh.Ai.Retry.Tests;

/// <summary>重试决策：预算门、Retry-After 的两条分支、链身份复用、以及**顺序**。</summary>
/// <remarks>
/// <para>
/// 这一组测试里最值钱的不是"重试了"，而是"**没重试的那几条路径有没有问下游**"。
/// 上游的 <c>normal</c> 分支在四种情况下 <c>return next()</c>，在 <c>always</c> 分支
/// **先** <c>await next()</c> 再兜底——这套顺序换个写法（比如"先决定要不要重试，
/// 不重试才问下游"）会让专门化的恢复策略永远没机会插队，而**正常路径全绿**。
/// 所以每次断言都同时看结论与 <c>downstream.Calls</c>。
/// </para>
/// <para>
/// 期望的延时值同样来自上游：<c>450</c>、<c>1_100</c>、<c>3</c>、<c>2_000</c>。
/// </para>
/// </remarks>
public sealed class RetryDecisionTests
{
    private static readonly IReadOnlyDictionary<string, RetryStateEntry> Empty =
        RetryStateProjection.Init();

    private static Task<RetryOutcome> Recover(
        ResolvedRetryPolicy? policy,
        LlmFailure failure,
        Func<double> random,
        Func<Task<RetryOutcome>> next,
        IReadOnlyDictionary<string, RetryStateEntry>? state = null,
        CancellationToken signal = default,
        Action<Exception>? onDownstreamFailure = null,
        string provider = "mock") =>
        RetryDecision.RecoverAsync(
            policy,
            failure,
            provider,
            turn: 1,
            step: 1,
            state ?? Empty,
            random,
            next,
            signal,
            onDownstreamFailure);

    [Fact]
    public async Task Recover_DelegatesWhenNoPolicyIsConfigured()
    {
        var downstream = new Fixtures.Downstream();

        var outcome = await Recover(null, Fixtures.Failure(), () => 0.5, downstream.Invoke);

        Assert.Same(RetryOutcome.Next, outcome);
        Assert.Equal(0, downstream.Calls);
    }

    /// <summary>码不在清单里：委托，而且**不自己调度**（也就没有采样、没有落盘）。</summary>
    [Fact]
    public async Task Recover_DelegatesNonRetryableCodesWithoutScheduling()
    {
        var downstream = new Fixtures.Downstream();
        var random = new Fixtures.RandomScript();

        var outcome = await Recover(
            Fixtures.Normal(codes: ["RATE_LIMIT"]),
            Fixtures.Failure("AUTH"),
            random.Next,
            downstream.Invoke);

        Assert.Same(RetryOutcome.Next, outcome);
        Assert.Equal(0, downstream.Calls);
        Assert.Equal(0, random.Calls);
    }

    [Fact]
    public async Task Recover_SchedulesTheFirstRetryWithUpstreamDelay()
    {
        var outcome = await Recover(
            Fixtures.Normal(backoff: Fixtures.Backoff(jitterRatio: 0.1)),
            Fixtures.Failure("SERVER"),
            () => 0,
            () => Task.FromResult(RetryOutcome.Next));

        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(outcome);
        Assert.Equal(450d, scheduled.DelayMs);
        Assert.Equal(1L, scheduled.Event.Retry);
        Assert.Equal("normal", scheduled.Event.Mode);
        Assert.Equal(1L, scheduled.Started.Retry);
        Assert.Equal(scheduled.Event.RetryId, scheduled.Started.RetryId);
    }

    /// <summary>有界重试的事件载荷带 <c>maxRetries</c>；<c>always</c> 的事件载荷**没有**这个字段。</summary>
    [Fact]
    public async Task Recover_RecordsTheBudgetOnlyForNormalMode()
    {
        var normal = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            Fixtures.Normal(maxRetries: 7),
            Fixtures.Failure("SERVER"),
            () => 0.5,
            () => Task.FromResult(RetryOutcome.Next)));

        var always = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            Fixtures.Always(),
            Fixtures.Failure("AUTH"),
            () => 0.5,
            () => Task.FromResult(RetryOutcome.Next)));

        Assert.Equal(7L, Assert.IsType<NormalRetryEventData>(normal.Event).MaxRetries);
        Assert.IsType<AlwaysRetryEventData>(always.Event);
    }

    [Fact]
    public async Task Recover_StopsAtTheRetryBudget()
    {
        var policy = Fixtures.Normal(maxRetries: 2);
        var key = RetryPolicyKeys.StateKey("mock", RetryPolicyKeys.PolicyKey(policy));
        var state = RetryStateProjection.Init();
        state[key] = new RetryStateEntry(2, RetryId.New());
        var downstream = new Fixtures.Downstream();
        var random = new Fixtures.RandomScript();

        var outcome = await Recover(policy, Fixtures.Failure(), random.Next, downstream.Invoke, state);

        Assert.Same(RetryOutcome.Next, outcome);
        Assert.Equal(0, downstream.Calls);
        Assert.Equal(0, random.Calls);
    }

    /// <summary>
    /// 链身份复用：第 2 次重试必须沿用第 1 次铸造的 id。
    /// 每次新铸一个会让日志里的三次重试看起来像三条互不相关的请求。
    /// </summary>
    [Fact]
    public async Task Recover_ReusesTheRetryChainIdentity()
    {
        var policy = Fixtures.Normal(maxRetries: 5);
        var key = RetryPolicyKeys.StateKey("mock", RetryPolicyKeys.PolicyKey(policy));
        var chain = new RetryId("chain-1");
        var state = RetryStateProjection.Init();
        state[key] = new RetryStateEntry(1, chain);

        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            policy,
            Fixtures.Failure(),
            () => 0.5,
            () => Task.FromResult(RetryOutcome.Next),
            state));

        Assert.Equal(chain, scheduled.Event.RetryId);
        Assert.Equal(2L, scheduled.Event.Retry);
    }

    /// <summary>预算按 provider 各算各的：另一个 provider 的进度不消耗本 provider 的额度。</summary>
    [Fact]
    public async Task Recover_KeepsBudgetsScopedToTheFailedProvider()
    {
        var policy = Fixtures.Normal(maxRetries: 2);
        var otherKey = RetryPolicyKeys.StateKey("other", RetryPolicyKeys.PolicyKey(policy));
        var state = RetryStateProjection.Init();
        state[otherKey] = new RetryStateEntry(2, RetryId.New());

        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            policy,
            Fixtures.Failure(),
            () => 0.5,
            () => Task.FromResult(RetryOutcome.Next),
            state));

        Assert.Equal(1L, scheduled.Event.Retry);
    }

    /// <summary>上限之内的 Retry-After 照用，且**不采样**（不抖动）。</summary>
    [Fact]
    public async Task Recover_HonoursBoundedProviderRetryAfterVerbatim()
    {
        var random = new Fixtures.RandomScript();

        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            Fixtures.Normal(backoff: Fixtures.Backoff(jitterRatio: 1)),
            Fixtures.Failure("RATE_LIMIT", retryAfterMs: 2_000),
            random.Next,
            () => Task.FromResult(RetryOutcome.Next)));

        Assert.Equal(2_000d, scheduled.DelayMs);
        Assert.Equal(0, random.Calls);
    }

    /// <summary>超上限的 Retry-After：<c>normal</c> 委托（"对方让等一小时，我们等不起"）。</summary>
    [Fact]
    public async Task Recover_DelegatesAnOverCapRetryAfterInNormalMode()
    {
        var downstream = new Fixtures.Downstream();
        var random = new Fixtures.RandomScript();

        var outcome = await Recover(
            Fixtures.Normal(backoff: Fixtures.Backoff(maxDelayMs: 10_000)),
            Fixtures.Failure("RATE_LIMIT", retryAfterMs: 10_001),
            random.Next,
            downstream.Invoke);

        Assert.Same(RetryOutcome.Next, outcome);
        Assert.Equal(0, downstream.Calls);
        Assert.Equal(0, random.Calls);
    }

    /// <summary>超上限的 Retry-After：<c>always</c> 不放弃，改用本地退避（得 3）。</summary>
    [Fact]
    public async Task Recover_FallsBackToLocalBackoffForAlwaysMode()
    {
        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            Fixtures.Always(Fixtures.Backoff(2, 4, 0.5)),
            Fixtures.Failure("AUTH", retryAfterMs: 10),
            () => 1,
            () => Task.FromResult(RetryOutcome.Next)));

        Assert.Equal(3d, scheduled.DelayMs);
    }

    /// <summary>
    /// 不可用的 Retry-After（零、负数、NaN、无穷）一律当"没有这个头"，
    /// 而不是"立刻重试"——上游用的是 <c>isFinite &amp;&amp; &gt; 0</c>。
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task Recover_IgnoresUnusableRetryAfterValues(double retryAfterMs)
    {
        // 采样给 0：抖动下界 0.9，500 × 0.9 = 450（与上游同一条算式）。
        var random = new Fixtures.RandomScript(0d);

        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            Fixtures.Normal(backoff: Fixtures.Backoff(500, 10_000, 0.1)),
            Fixtures.Failure("RATE_LIMIT", retryAfterMs),
            random.Next,
            () => Task.FromResult(RetryOutcome.Next)));

        Assert.Equal(450d, scheduled.DelayMs);
        Assert.Equal(1, random.Calls);
    }

    /// <summary>
    /// <c>always</c> 模式先问下游；下游给出"重试"就用**下游那一个**（引用相等）。
    /// 这是"专门化的恢复策略可以插队"的唯一证据。
    /// </summary>
    [Fact]
    public async Task Recover_ReturnsTheDownstreamRetryDecisionBeforeFallingBack()
    {
        var delegated = RetryOutcome.Schedule(new AlwaysRetryEventData
        {
            RetryId = new RetryId("downstream"),
            Turn = 9,
            Step = 9,
            Provider = "mock",
            PolicyKey = "p",
            Retry = 4,
            DelayMs = 42,
            Failure = Fixtures.Failure(),
        });
        var downstream = new Fixtures.Downstream(delegated);
        var random = new Fixtures.RandomScript();

        var outcome = await Recover(
            Fixtures.Always(),
            Fixtures.Failure("AUTH"),
            random.Next,
            downstream.Invoke);

        Assert.Same(delegated, outcome);
        Assert.Equal(1, downstream.Calls);
        Assert.Equal(0, random.Calls);
    }

    /// <summary>下游说"交给下一个"时，<c>always</c> 仍然自己兜底重试。</summary>
    [Fact]
    public async Task Recover_SchedulesItsOwnRetryWhenDownstreamDeclines()
    {
        var downstream = new Fixtures.Downstream(RetryOutcome.Next);
        var random = new Fixtures.RandomScript();

        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            Fixtures.Always(Fixtures.Backoff(500, 10_000, 0.1)),
            Fixtures.Failure("AUTH"),
            random.Next,
            downstream.Invoke));

        Assert.Equal(1, downstream.Calls);
        Assert.Equal(1L, scheduled.Event.Retry);
    }

    /// <summary>下游抛异常只是"这条专门化的路走不通"：记一条账，然后照旧兜底。</summary>
    [Fact]
    public async Task Recover_LogsAndFallsBackWhenDownstreamThrows()
    {
        var downstream = new Fixtures.Downstream(Fixtures.Downstream.Throw(new InvalidOperationException("nope")));
        var logged = new List<Exception>();

        var scheduled = Assert.IsType<RetryOutcome.ScheduledRetry>(await Recover(
            Fixtures.Always(),
            Fixtures.Failure("AUTH"),
            () => 0.5,
            downstream.Invoke,
            onDownstreamFailure: logged.Add));

        Assert.Single(logged);
        Assert.Equal("nope", logged[0].Message);
        Assert.Equal(1L, scheduled.Event.Retry);
    }

    /// <summary>已经取消：不给答案，而且**不进下游**。</summary>
    [Fact]
    public async Task Recover_ReturnsNoDecisionWhenAlreadyCancelled()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var downstream = new Fixtures.Downstream();

        var outcome = await Recover(
            Fixtures.Always(),
            Fixtures.Failure("AUTH"),
            () => 0.5,
            downstream.Invoke,
            signal: source.Token);

        Assert.Same(RetryOutcome.None, outcome);
        Assert.Equal(0, downstream.Calls);
    }

    /// <summary>
    /// 下游跑完之后才取消：同样不给答案。这条与上一条分开，是因为顺序不同——
    /// 上游在 <c>await next()</c> **之后**再查一次信号，为的是"取消可以赢得比下游的结论更晚"。
    /// </summary>
    [Fact]
    public async Task Recover_LetsCancellationWinOverTheDownstreamDecision()
    {
        using var source = new CancellationTokenSource();
        var downstream = new Fixtures.Downstream(RetryOutcome.Schedule(new AlwaysRetryEventData
        {
            RetryId = new RetryId("downstream"),
            Turn = 1,
            Step = 1,
            Provider = "mock",
            PolicyKey = "p",
            Retry = 1,
            DelayMs = 5,
            Failure = Fixtures.Failure(),
        }));

        var outcome = await Recover(
            Fixtures.Always(),
            Fixtures.Failure("AUTH"),
            () => 0.5,
            async () =>
            {
                await source.CancelAsync();
                return await downstream.Invoke();
            },
            signal: source.Token);

        Assert.Same(RetryOutcome.None, outcome);
    }
}
