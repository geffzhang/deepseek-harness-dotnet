namespace Dsh.Ai.Retry.Tests;

/// <summary>投影：清空、记录、以及**引用相等**。</summary>
/// <remarks>
/// <para>
/// 上游测试直接断言 <c>apply(state, event) === state</c>（同一条事件重放两次）。
/// 这不是洁癖：投影框架靠"返回同一个对象"来决定跳过下游的变更通知。
/// 内容相同的新字典在**内容上完全看不出区别**，只会让每次重放多触发一轮重新渲染。
/// 所以在 C# 里这条只能用 <see cref="Assert.Same"/> 表达，用
/// <see cref="Assert.Equal{T}(T,T)"/> 写的断言永远绿，等于没测。
/// </para>
/// </remarks>
public sealed class RetryStateProjectionTests
{
    private static NormalRetryEventData Data(
        string provider = "mock",
        string policyKey = "policy",
        long retry = 1,
        string retryId = "retry-1") =>
        new()
        {
            RetryId = new RetryId(retryId),
            Turn = 1,
            Step = 1,
            Provider = provider,
            PolicyKey = policyKey,
            Retry = retry,
            MaxRetries = 3,
            DelayMs = 100,
            Failure = Fixtures.Failure(),
        };

    /// <summary>上游：同一条重试事件重放两次，第二次必须返回**同一个对象**。</summary>
    [Fact]
    public void Apply_ReturnsTheSameInstanceWhenTheRecordedRetryIsAppliedAgain()
    {
        var data = Data();

        var state = RetryStateProjection.Apply(RetryStateProjection.Init(), RetryProjectionEventKind.Retry, data);
        var again = RetryStateProjection.Apply(state, RetryProjectionEventKind.Retry, data);

        Assert.Same(state, again);
        Assert.Equal(1L, RetryStateProjection.Find(state, "mock", "policy")!.Retry);
    }

    /// <summary>次数相同但链不同，是两条事件：必须落一个新对象。</summary>
    [Fact]
    public void Apply_TreatsADifferentChainAtTheSameCountAsANewRecord()
    {
        var state = RetryStateProjection.Apply(
            RetryStateProjection.Init(),
            RetryProjectionEventKind.Retry,
            Data(retryId: "retry-1"));

        var next = RetryStateProjection.Apply(
            state,
            RetryProjectionEventKind.Retry,
            Data(retryId: "retry-2"));

        Assert.NotSame(state, next);
        Assert.Equal(new RetryId("retry-2"), RetryStateProjection.Find(next, "mock", "policy")!.RetryId);
    }

    /// <summary>两次不同的重试次数：新对象，且键相同（同 provider 同策略）。</summary>
    [Fact]
    public void Apply_AdvancesTheCountOnTheSameKey()
    {
        var state = RetryStateProjection.Apply(
            RetryStateProjection.Init(),
            RetryProjectionEventKind.Retry,
            Data(retry: 1));

        var next = RetryStateProjection.Apply(
            state,
            RetryProjectionEventKind.Retry,
            Data(retry: 2));

        Assert.NotSame(state, next);
        Assert.Equal(2L, RetryStateProjection.Find(next, "mock", "policy")!.Retry);
    }

    /// <summary>不同 provider 落在不同的键上，互不覆盖。</summary>
    [Fact]
    public void Apply_KeepsProvidersApart()
    {
        var state = RetryStateProjection.Apply(
            RetryStateProjection.Init(),
            RetryProjectionEventKind.Retry,
            Data(provider: "mock"));

        state = RetryStateProjection.Apply(
            state,
            RetryProjectionEventKind.Retry,
            Data(provider: "other"));

        Assert.Equal(2, state.Count);
        Assert.Equal(1L, RetryStateProjection.Find(state, "mock", "policy")!.Retry);
        Assert.Equal(1L, RetryStateProjection.Find(state, "other", "policy")!.Retry);
    }

    [Theory]
    [InlineData(RetryProjectionEventKind.StepStart)]
    [InlineData(RetryProjectionEventKind.TurnEnd)]
    public void Apply_ClearsOnStepStartAndTurnEnd(RetryProjectionEventKind kind)
    {
        var state = RetryStateProjection.Apply(
            RetryStateProjection.Init(),
            RetryProjectionEventKind.Retry,
            Data());

        var next = RetryStateProjection.Apply(state, kind);

        Assert.Empty(next);
        Assert.NotSame(state, next);
    }

    /// <summary>其余事件原样返回**同一个对象**：投影不该为无关事件造新状态。</summary>
    [Fact]
    public void Apply_IgnoresUnrelatedEvents()
    {
        var state = RetryStateProjection.Apply(
            RetryStateProjection.Init(),
            RetryProjectionEventKind.Retry,
            Data());

        Assert.Same(state, RetryStateProjection.Apply(state, RetryProjectionEventKind.Other));
    }

    [Fact]
    public void Init_ReturnsANewEmptyStateEachTime()
    {
        Assert.NotSame(RetryStateProjection.Init(), RetryStateProjection.Init());
    }

    [Fact]
    public void Apply_RejectsARetryEventWithoutData()
    {
        Assert.Throws<ArgumentException>(() =>
            RetryStateProjection.Apply(RetryStateProjection.Init(), RetryProjectionEventKind.Retry));
    }

    [Fact]
    public void Find_ReturnsNullForAnUnrecordedProvider()
    {
        Assert.Null(RetryStateProjection.Find(RetryStateProjection.Init(), "mock", "policy"));
    }
}
