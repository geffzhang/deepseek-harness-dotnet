namespace Dsh.Goal.Domain;

using Dsh.Ai;

/// <summary>goal 域边界抛出的稳定机器码（上游 <c>GoalErrorCode</c> 的九个成员）。</summary>
/// <remarks>
/// 上游把这张表写成 TS 字符串联合（编译期标签，运行期就是字符串）。本仓用常量类承载，
/// 取值逐字照抄——这些字符串是协议：CLI／remote 客户端按码路由，永不按消息文本。
/// </remarks>
public static class GoalErrorCodes
{
    public const string AgentNotLive = "GOAL_AGENT_NOT_LIVE";
    public const string NotFound = "GOAL_NOT_FOUND";
    public const string AlreadyExists = "GOAL_ALREADY_EXISTS";
    public const string StaleRevision = "GOAL_STALE_REVISION";
    public const string InvalidObjective = "GOAL_INVALID_OBJECTIVE";
    public const string InvalidMaxRounds = "GOAL_INVALID_MAX_ROUNDS";
    public const string InvalidBlockReason = "GOAL_INVALID_BLOCK_REASON";
    public const string InvalidEdit = "GOAL_INVALID_EDIT";
    public const string InvalidTransition = "GOAL_INVALID_TRANSITION";
}

/// <summary>goal 域的失败类型（上游 <c>GoalError extends HarnessError</c>）。</summary>
/// <remarks>
/// <b>必须继承 <see cref="HarnessError"/>，不能只带一个 Code 属性。</b>
/// 上游判据 <c>goal.spec.ts:161</c> 直接断言 <c>toThrow(HarnessError)</c>——
/// 「是不是 harness 错误」是调用方（错误链、重试策略）观察得到的行为，不是实现细节。
/// </remarks>
public sealed class GoalError(string message, string code) : HarnessError(message, code);
