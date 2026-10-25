namespace Dsh.Ai.Retry;

/// <summary>一次请求失败之后的处置结论（上游 <c>RequestErrorAction</c> 在重试执行器这一侧的形状）。</summary>
/// <remarks>
/// <para>
/// <b>"不给答案"必须与"交给下游"分开。</b> 上游在三条路径上 <c>return</c> 一个
/// <c>undefined</c>：策略为 <c>always</c> 且已经开始取消、等待被取消、以及等待结束时发现
/// 已经取消。这三个 <c>undefined</c> 的语义是"waterfall 落回它自己的默认处理"，
/// 而 <c>next()</c> 是"显式交给下一个监听器"。合成一个 <see langword="null"/> 之后，
/// "取消"与"委托"就再也分不开了，症状是**取消被当成一次正常委托**，
/// 于是取消之后还会有一个监听器被调用。
/// </para>
/// <para>
/// <b><see cref="Next"/> 是单例，不是每次新建。</b> 它不带任何数据，身份只表达"交给下游"。
/// 单例让"两个结论是不是同一件事"可以直接用引用比较，也让测试能写
/// <c>Assert.Same(RetryOutcome.Next, outcome)</c>。
/// </para>
/// </remarks>
public abstract record RetryOutcome
{
    private protected RetryOutcome()
    {
    }

    /// <summary>不给答案：落回 waterfall 自己的默认处理。</summary>
    public static RetryOutcome None { get; } = new NoDecision();

    /// <summary>交给下游监听器。</summary>
    public static RetryOutcome Next { get; } = new NextOutcome();

    /// <summary>造一个"已排定的重试"。</summary>
    /// <param name="data">要落盘的 <c>llm/retry</c> 载荷。</param>
    /// <returns>带配对 <c>llm/retry-started</c> 载荷的结论。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 <see langword="null"/>。</exception>
    public static ScheduledRetry Schedule(LlmRetryEventData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        return new ScheduledRetry(
            data,
            new LlmRetryStartedEventData
            {
                RetryId = data.RetryId,
                Turn = data.Turn,
                Step = data.Step,
                Retry = data.Retry,
            });
    }

    /// <summary>不给答案。</summary>
    public sealed record NoDecision : RetryOutcome;

    /// <summary>交给下游。</summary>
    public sealed record NextOutcome : RetryOutcome;

    /// <summary>已排定的重试：先落 <see cref="Event"/>，等完再落 <see cref="Started"/>。</summary>
    /// <param name="Event">等待之前要落盘的载荷。</param>
    /// <param name="Started">等待结束之后要落盘的载荷。</param>
    /// <remarks>
    /// <b>两条载荷一起给出，是为了让"先记录再等待"这个顺序无法写反。</b>
    /// 调用方拿到的不是一个"要不要重试"的布尔值，而是一份带前后两半的计划。
    /// </remarks>
    public sealed record ScheduledRetry(LlmRetryEventData Event, LlmRetryStartedEventData Started)
        : RetryOutcome
    {
        /// <summary>要等待的毫秒数。</summary>
        public double DelayMs => Event.DelayMs;

        /// <summary>执行这次等待。</summary>
        /// <param name="signal">取消信号。</param>
        /// <returns>等到了返回 <see langword="true"/>；被取消返回 <see langword="false"/>。</returns>
        /// <remarks>
        /// 被取消时调用方**不要**落 <see cref="Started"/>：那段等待没有走完，
        /// 落一条 <c>retry-started</c> 会让人以为下一次尝试真的开始了。
        /// </remarks>
        public Task<bool> WaitAsync(CancellationToken signal) => RetryDelay.RunAsync(DelayMs, signal);
    }
}
