namespace Dsh.Ai.Retry;

/// <summary>投影状态里的一条：某 provider 的某条策略当前走到了第几次重试。</summary>
/// <param name="Retry">已调度的重试次数（从 1 开始；零表示还没有）。</param>
/// <param name="RetryId">这条重试链的身份。</param>
/// <remarks>
/// <b>两个字段必须一起看。</b> <c>retry</c> 相同的两条记录可能来自不同的链
/// （用户撤回了动作之后重来一遍），所以去重判据是"次数相同**且**链相同"。
/// 只比次数会把两条不同链的第一条事件当成重复丢掉。
/// </remarks>
public sealed record RetryStateEntry(long Retry, RetryId RetryId);

/// <summary>投影关心的事件种类（上游 <c>sessionProjections.register</c> 的 <c>apply</c>）。</summary>
/// <remarks>
/// 只列投影**在意**的三类加上"其余"。上游的判据是
/// <c>event.type === 'step/start' || event.type === 'turn/end'</c> 清空、
/// <c>event.type !== 'llm/retry'</c> 原样返回；把整张会话事件表搬进来
/// 会让这个投影依赖会话层，而它此刻只需要知道自己被问到了哪一类。
/// </remarks>
public enum RetryProjectionEventKind
{
    /// <summary>新步骤开始：预算重新计算。</summary>
    StepStart,

    /// <summary>回合结束：预算清零。</summary>
    TurnEnd,

    /// <summary>发生了 <c>llm/retry</c>。</summary>
    Retry,

    /// <summary>其余任何事件：不影响本投影。</summary>
    Other,
}

/// <summary><c>llmRetry</c> 投影（上游 <c>sessionProjections.register({ key: 'llmRetry' })</c>）。</summary>
/// <remarks>
/// <para>
/// <b>引用相等是可观察行为。</b> 上游测试断言 <c>apply(state, event) === state</c>——
/// 同一条重试事件被重放两次时，投影必须返回**同一个对象**。投影框架据此跳过
/// 下游的"状态变了"通知；返回一个内容相同的新字典会让每次重放都触发一轮无谓的
/// 重新渲染，而内容上完全看不出差别。
/// </para>
/// <para>
/// <b>清空而不是递减。</b> <c>step/start</c> 与 <c>turn/end</c> 都把状态重置为 <c>{}</c>。
/// "预算按步骤重置"是这条策略的语义：用户说了第二句话，就是新的一次机会。
/// </para>
/// </remarks>
public static class RetryStateProjection
{
    /// <summary>投影键。</summary>
    public const string Key = "llmRetry";

    /// <summary>投影状态版本；与上游的 <c>stateVersion: 1</c> 一致。</summary>
    public const int StateVersion = 1;

    /// <summary>初始状态。</summary>
    /// <returns>空字典。</returns>
    /// <remarks>
    /// 每次调用返回**新实例**，因为上游的 <c>init: () => ({})</c> 每次给一个新对象。
    /// 共用一个静态空字典会让"两个会话共享同一个状态对象"成为事实。
    /// </remarks>
    public static Dictionary<string, RetryStateEntry> Init() => new(StringComparer.Ordinal);

    /// <summary>应用一条事件。</summary>
    /// <param name="state">当前状态。</param>
    /// <param name="kind">事件种类。</param>
    /// <param name="data">重试事件载荷；仅 <see cref="RetryProjectionEventKind.Retry"/> 需要。</param>
    /// <returns>新状态；不影响时**返回 <paramref name="state"/> 本身**。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 是 <c>Retry</c> 但没给 <paramref name="data"/>。</exception>
    public static Dictionary<string, RetryStateEntry> Apply(
        Dictionary<string, RetryStateEntry> state,
        RetryProjectionEventKind kind,
        LlmRetryEventData? data = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        switch (kind)
        {
            case RetryProjectionEventKind.StepStart:
            case RetryProjectionEventKind.TurnEnd:
                return Init();
            case RetryProjectionEventKind.Other:
                return state;
            case RetryProjectionEventKind.Retry:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown projection event");
        }

        if (data is null)
        {
            throw new ArgumentException(
                "a retry event needs its data",
                nameof(data));
        }

        var key = RetryPolicyKeys.StateKey(data.Provider, data.PolicyKey);
        if (state.TryGetValue(key, out var entry)
            && entry.Retry == data.Retry
            && entry.RetryId == data.RetryId)
        {
            return state;
        }

        var next = new Dictionary<string, RetryStateEntry>(state, StringComparer.Ordinal)
        {
            [key] = new RetryStateEntry(data.Retry, data.RetryId),
        };

        return next;
    }

    /// <summary>读出某 provider 某策略的当前条目。</summary>
    /// <param name="state">状态。</param>
    /// <param name="provider">provider 名。</param>
    /// <param name="policyKey">策略指纹。</param>
    /// <returns>条目；没有则 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public static RetryStateEntry? Find(
        IReadOnlyDictionary<string, RetryStateEntry> state,
        string provider,
        string policyKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(policyKey);

        return state.TryGetValue(RetryPolicyKeys.StateKey(provider, policyKey), out var entry)
            ? entry
            : null;
    }
}
