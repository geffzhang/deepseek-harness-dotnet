namespace Dsh.Ai.Retry;

using Dsh.Ai;

/// <summary>provider 路由的重试决策（上游 <c>llm-retry/src/index.ts</c> 的 <c>recover</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这个类的全部价值在于顺序。</b> 同样的几个判据换个先后，行为就会分叉，
/// 而分叉点全都在"谁会先被问到"这种看不见的地方：
/// </para>
/// <list type="number">
///   <item><description>
///   <c>always</c> 模式**先问下游**，下游说"重试"就用下游的结论；下游抛异常只记一条警告，
///   然后照旧兜底重试。<c>normal</c> 模式**不问下游**，除非它决定不重试。
///   把这条反过来（先自己决定再问下游）会让专门化的恢复策略永远没有机会生效——
///   而 <c>always</c> 的存在理由恰恰是"这个 provider 的失败一律可重试"，
///   它必须给更懂行的下游留一个插队的口子。
///   </description></item>
///   <item><description>
///   <b>预算门在读完状态之后、加一之前。</b> <c>previousRetry &gt;= maxRetries</c> 时委托；
///   否则 <c>retry = previousRetry + 1</c>。写成"先加一再比"会让预算少一次。
///   </description></item>
///   <item><description>
///   <b>链身份复用。</b> <c>retryId = previous?.retryId ?? new</c>：同一条链上的第 2、3 次重试
///   共用第 1 次铸造的 id。每次新铸一个会让日志里的三次重试看起来像三条无关的请求。
///   </description></item>
///   <item><description>
///   <b>provider 给的 <c>Retry-After</c> 只在"不超过策略上限"时照用。</b> 超上限时
///   <c>normal</c> 直接委托（"对方让等一小时，我们的预算等不起"），
///   <c>always</c> 改用本地退避（"无论如何要重试，但不按它说的时间等"）。
///   两种处理不同，是因为 <c>always</c> 没有"放弃"这个选项。
///   </description></item>
/// </list>
/// <para>
/// <b>不在这里做的事：</b> 落盘事件、融合插件生命周期信号、注册监听器。
/// 那三件事都需要 B3 的会话层与 cordis，而本类的产物
/// （<see cref="RetryOutcome.ScheduledRetry"/>）已经带齐了它们要的信息。
/// </para>
/// </remarks>
public static class RetryDecision
{
    /// <summary>决定一次失败请求的处置。</summary>
    /// <param name="policy">已解析的重试策略；<see langword="null"/> 表示这条 provider 没配。</param>
    /// <param name="failure">失败事实。</param>
    /// <param name="provider">失败请求所属的 provider。</param>
    /// <param name="turn">回合序号（进事件载荷）。</param>
    /// <param name="step">步骤序号（进事件载荷）。</param>
    /// <param name="state">当前投影状态。</param>
    /// <param name="random">零到一的随机采样函数；只在真的需要退避时被调用。</param>
    /// <param name="next">下游监听器的调用入口。</param>
    /// <param name="signal">取消信号（调用方已把插件生命周期融合进来）。</param>
    /// <param name="onDownstreamFailure">下游抛异常时的记账回调；省略则不记。</param>
    /// <returns>处置结论。</returns>
    /// <exception cref="ArgumentNullException">任一非可空参数为 <see langword="null"/>。</exception>
    public static async Task<RetryOutcome> RecoverAsync(
        ResolvedRetryPolicy? policy,
        LlmFailure failure,
        string provider,
        int turn,
        int step,
        IReadOnlyDictionary<string, RetryStateEntry> state,
        Func<double> random,
        Func<Task<RetryOutcome>> next,
        CancellationToken signal,
        Action<Exception>? onDownstreamFailure = null)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(next);

        if (policy is null)
        {
            return RetryOutcome.Next;
        }

        if (policy is ResolvedAlwaysRetryPolicy)
        {
            if (signal.IsCancellationRequested)
            {
                return RetryOutcome.None;
            }

            // 先问下游：它可能知道这个失败该怎么恢复（比如压缩后重发）。
            // 它抛异常不算"恢复失败"，只是"这条专门化的路走不通"，于是记一条警告再兜底。
            RetryOutcome downstream;
            try
            {
                downstream = await next().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                onDownstreamFailure?.Invoke(error);
                downstream = RetryOutcome.Next;
            }

            if (signal.IsCancellationRequested)
            {
                return RetryOutcome.None;
            }

            if (downstream is RetryOutcome.ScheduledRetry delegated)
            {
                return delegated;
            }
        }
        else if (policy is ResolvedNormalRetryPolicy bounded
            && !bounded.RetryableCodes.Contains(failure.Code, StringComparer.Ordinal))
        {
            // 不是瞬态失败：交给下游（它可能知道"这个错该换个模型"之类的事）。
            return RetryOutcome.Next;
        }

        var policyKey = RetryPolicyKeys.PolicyKey(policy);
        var previous = RetryStateProjection.Find(state, provider, policyKey);
        var previousRetry = previous?.Retry ?? 0;

        if (policy is ResolvedNormalRetryPolicy gated && previousRetry >= gated.MaxRetries)
        {
            return RetryOutcome.Next;
        }

        var retry = previousRetry + 1;
        var retryId = previous?.RetryId ?? RetryId.New();
        var delayMs = ResolveDelay(policy, failure, retry, random, out var giveUp);
        if (giveUp)
        {
            return RetryOutcome.Next;
        }

        LlmRetryEventData data = policy switch
        {
            ResolvedNormalRetryPolicy normal => new NormalRetryEventData
            {
                RetryId = retryId,
                Turn = turn,
                Step = step,
                Provider = provider,
                PolicyKey = policyKey,
                Retry = retry,
                MaxRetries = normal.MaxRetries,
                DelayMs = delayMs,
                Failure = failure,
            },
            _ => new AlwaysRetryEventData
            {
                RetryId = retryId,
                Turn = turn,
                Step = step,
                Provider = provider,
                PolicyKey = policyKey,
                Retry = retry,
                DelayMs = delayMs,
                Failure = failure,
            },
        };

        return RetryOutcome.Schedule(data);
    }

    /// <summary>算出这次要等多久；<paramref name="giveUp"/> 为真时调用方应委托。</summary>
    /// <remarks>
    /// <b>用 out 参数而不是可空返回值</b>：延时的合法值是任意正数，
    /// 用 <see langword="null"/> 表示"放弃"会让 0 这个值（合法，抖动可以把它压到零）
    /// 与"没有值"混在一起。
    /// </remarks>
    private static double ResolveDelay(
        ResolvedRetryPolicy policy,
        LlmFailure failure,
        long retry,
        Func<double> random,
        out bool giveUp)
    {
        giveUp = false;

        if (failure.ProviderRetryAfterMs is { } retryAfter
            && double.IsFinite(retryAfter)
            && retryAfter > 0)
        {
            if (retryAfter > policy.Backoff.MaxDelayMs)
            {
                if (policy is ResolvedNormalRetryPolicy)
                {
                    giveUp = true;
                    return 0;
                }

                // always：不放弃，但不按对方说的时间等。
                return RetryBackoff.LocalDelay(policy, retry, random);
            }

            // 上限之内照用 provider 的指示，**不加抖动**：它给的是一个可观测的承诺。
            return retryAfter;
        }

        return RetryBackoff.LocalDelay(policy, retry, random);
    }
}
