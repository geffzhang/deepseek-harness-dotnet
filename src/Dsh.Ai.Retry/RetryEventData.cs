namespace Dsh.Ai.Retry;

using Dsh.Ai;

/// <summary>一条 <c>llm/retry</c> 事件的载荷：**一次失败的尝试即将等待**（上游 <c>types.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么是抽象记录而不是一个带可空 <c>MaxRetries</c> 的记录。</b> 上游是判别联合：
/// <c>normal</c> 分支带 <c>maxRetries</c>，<c>always</c> 分支**根本没有这个字段**。
/// 换成一个 <c>long?</c> 会让"always 模式该填什么"变成一个需要记得的问题，
/// 而正确答案是"这个字段不该存在"——类型上表达它，写错就不可能。
/// </para>
/// <para>
/// <b>字段顺序是会话 JSONL 的契约</b>（`T` 批的纪律：字段顺序本身是契约，所以会话
/// JSONL 禁用了 <c>--json-canonical</c>）。落盘时的属性顺序必须是：
/// </para>
/// <list type="bullet">
///   <item><description><c>retryId, turn, step, provider, mode, policyKey, retry, maxRetries, delayMs, failure</c>（normal）</description></item>
///   <item><description><c>retryId, turn, step, provider, mode, policyKey, retry, delayMs, failure</c>（always）</description></item>
/// </list>
/// <para>
/// 本批不写序列化器：<c>failure</c> 的 JSON 形状（哪些可空字段省略）属于会话层的契约，
/// 而那一层还没建。记在这里是为了让 B3 落地时**不必回头读上游**。
/// </para>
/// <para>
/// <b>它必须在等待之前落盘。</b> 上游的顺序是"append 事件 → 可取消的等待 → append started"。
/// 反过来的话，一次进程崩溃会留下"重试发生了但没人知道为什么"的日志，
/// 而重试本来是为了让崩溃之后能解释清楚。
/// </para>
/// </remarks>
public abstract record LlmRetryEventData
{
    /// <summary>这条重试链的身份；同一串重试的所有尝试共用一个。</summary>
    public required RetryId RetryId { get; init; }

    /// <summary>回合序号。</summary>
    public required int Turn { get; init; }

    /// <summary>步骤序号（回合内）。</summary>
    public required int Step { get; init; }

    /// <summary>失败请求所属的 provider 名。</summary>
    public required string Provider { get; init; }

    /// <summary>策略模式：<c>normal</c> 或 <c>always</c>。</summary>
    public abstract string Mode { get; }

    /// <summary>策略指纹；与 <see cref="Provider"/> 一起构成投影状态的键。</summary>
    public required string PolicyKey { get; init; }

    /// <summary>这是这条链上的第几次重试（从 1 开始）。</summary>
    public required long Retry { get; init; }

    /// <summary>即将等待的毫秒数。</summary>
    public required double DelayMs { get; init; }

    /// <summary>触发这次重试的失败事实。</summary>
    public required LlmFailure Failure { get; init; }
}

/// <summary>有界重试（<c>mode: 'normal'</c>）：带预算，用尽后交给下游。</summary>
public sealed record NormalRetryEventData : LlmRetryEventData
{
    /// <inheritdoc />
    public override string Mode => "normal";

    /// <summary>这条链的预算上限。</summary>
    /// <remarks>
    /// 冗余于策略本身，但**必须落盘**：读日志的人不该为了知道"还剩几次"去翻当时的配置，
    /// 而配置是可以中途改的（重试策略每次失败都重新读，见 `N001` 的同一条理由）。
    /// </remarks>
    public required long MaxRetries { get; init; }
}

/// <summary>无界重试（<c>mode: 'always'</c>）：没有预算字段。</summary>
public sealed record AlwaysRetryEventData : LlmRetryEventData
{
    /// <inheritdoc />
    public override string Mode => "always";
}

/// <summary>一次 <c>llm/retry-started</c> 事件：等待结束、下一次尝试即将开始。</summary>
/// <remarks>
/// 与 <see cref="LlmRetryEventData"/> 分开，是因为它们的**存在理由不同**：
/// 前者记录"为什么等"，后者记录"等完了"。合成一条事件就没有任何东西能证明
/// 那次等待真的走完了——而被取消的等待正是需要区分出来的那一类。
/// </remarks>
public sealed record LlmRetryStartedEventData
{
    /// <summary>重试链身份。</summary>
    public required RetryId RetryId { get; init; }

    /// <summary>回合序号。</summary>
    public required int Turn { get; init; }

    /// <summary>步骤序号。</summary>
    public required int Step { get; init; }

    /// <summary>这是第几次重试。</summary>
    public required long Retry { get; init; }
}
