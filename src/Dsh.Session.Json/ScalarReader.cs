namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>把落盘 JSON 读回那几个"小联合"：失败事实、回合结束原因、取消原因、工具失败身份、结束原因。</summary>
/// <remarks>
/// <para>
/// <b>认不出的 <c>kind</c> 一律抛，不落到某个默认成员上。</b> 上游这四个类型都是
/// merge-extensible 的求和类型，写一方能写出本仓不认识的值；而它们的语义恰恰是
/// "为什么结束"——把 <c>blocked</c> 读成 <c>completed</c> 会让一次被策略拦住的回合
/// 在报表里算成成功；把未知的取消原因读成 <c>user</c> 会让"程序自己释放了会话"
/// 看起来像"用户按了中断"。这与 `C149` 处理退役 <c>"fallback"</c> 的判据是同一条原则：
/// 读不懂就拒，不猜。
/// </para>
/// <para>
/// <b>可选字段在两侧的写法并不对称，这里按各自的方向收。</b> <c>status</c>、
/// <c>providerRetryAfterMs</c>、<c>requestId</c>、<c>offloadImages</c>、<c>reason</c>
/// 缺席与 <c>null</c> 同义（写一侧从不写 <c>null</c>），所以读成 <see langword="null"/>;
/// 而 <c>message</c>/<c>code</c>/<c>kind</c> 是必填键，缺了就是坏行。
/// </para>
/// </remarks>
internal static class ScalarReader
{
    /// <summary>读一份失败事实。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>失败事实。</returns>
    internal static LlmFailure ReadFailure(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " failure");

        return new LlmFailure(
            SessionJsonRead.Text(SessionJsonRead.Required(source, "message", subject), subject + " failure message"),
            SessionJsonRead.Text(SessionJsonRead.Required(source, "code", subject), subject + " failure code"),
            SessionJsonRead.OptionalInt32(source, "status", subject + " failure status"),
            SessionJsonRead.Optional(source, "providerRetryAfterMs") is { } retryAfter
                ? SessionJsonRead.Number(retryAfter, subject + " failure providerRetryAfterMs")
                : null,
            SessionJsonRead.Optional(source, "requestId") is { } requestId
                ? new ProviderRequestId(SessionJsonRead.Text(requestId, subject + " failure requestId"))
                : null,
            SessionJsonRead.OptionalInteger(source, "offloadImages", subject + " failure offloadImages"));
    }

    /// <summary>读一个回合结束原因。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>原因。</returns>
    /// <exception cref="SessionFormatException">认不出的 <c>kind</c>。</exception>
    /// <remarks>
    /// <b><c>aborted</c> 的载荷字段叫 <c>reason</c>，<c>error</c> 的叫 <c>error</c>。</b>
    /// 两个名字照各自的上游声明写，故意不统一——它们在日志里就是两个键。
    /// 顺带一提，<c>finish</c> 的失败载荷又叫 <c>failure</c>，三处三个名字。
    /// </remarks>
    internal static TurnEndReason ReadTurnEndReason(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " turn end reason");
        var kind = SessionJsonRead.Text(
            SessionJsonRead.Required(source, "kind", subject),
            subject + " turn end reason kind");

        return kind switch
        {
            TurnEndKinds.Completed => new CompletedTurnEnd(),
            TurnEndKinds.Blocked => new BlockedTurnEnd(),
            TurnEndKinds.MaxTokens => new MaxTokensTurnEnd(),
            TurnEndKinds.Interrupted => new InterruptedTurnEnd(),
            TurnEndKinds.Forked => new ForkedTurnEnd(),

            TurnEndKinds.Aborted => new AbortedTurnEnd(
                ReadCancelCause(SessionJsonRead.Required(source, "reason", subject), subject)),

            TurnEndKinds.Error => new ErrorTurnEnd(
                ReadFailure(SessionJsonRead.Required(source, "error", subject), subject)),

            _ => throw new SessionFormatException(
                $"turn end reason kind \"{kind}\" is not bridged; refusing to guess whether the turn succeeded"),
        };
    }

    /// <summary>读一个取消原因。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>取消原因。</returns>
    /// <exception cref="SessionFormatException">认不出的 <c>kind</c>。</exception>
    internal static AgentCancelCause ReadCancelCause(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " cancel cause");
        var kind = SessionJsonRead.Text(
            SessionJsonRead.Required(source, "kind", subject),
            subject + " cancel cause kind");

        return kind switch
        {
            CancelKinds.User => new UserAgentCancel(),
            CancelKinds.Parent => new ParentAgentCancel(),
            CancelKinds.Disposed => new DisposedAgentCancel(),

            // legacy 在上游只由"导入原始粗粒度记录"的迁移路径量产，但它确实会出现在
            // v0→v1 之后的落盘日志里，所以读一侧必须认得。
            CancelKinds.Legacy => new LegacyAgentCancel(),

            CancelKinds.Hook => new HookAgentCancel(
                SessionJsonRead.Text(SessionJsonRead.Required(source, "reason", subject), subject + " hook cancel reason")),

            _ => throw new SessionFormatException(
                $"cancel cause kind \"{kind}\" is not bridged; refusing to guess why the agent stopped"),
        };
    }

    /// <summary>读一份工具失败身份。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>失败身份。</returns>
    internal static ToolResultError ReadToolResultError(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " tool result error");

        return new ToolResultError(
            SessionJsonRead.Text(SessionJsonRead.Required(source, "name", subject), subject + " tool result error name"),
            SessionJsonRead.Text(SessionJsonRead.Required(source, "code", subject), subject + " tool result error code"),
            SessionJsonRead.Optional(source, "reason") is { } reason
                ? SessionJsonRead.Text(reason, subject + " tool result error reason")
                : null);
    }

    /// <summary>读一个流结束原因。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>结束原因。</returns>
    /// <exception cref="SessionFormatException">认不出的 <c>kind</c>。</exception>
    /// <remarks>
    /// <b>载荷字段是 <c>failure</c>，不是 <c>error</c>。</b> 与 <c>turn/end</c> 的
    /// <c>error</c> 同名不同字：那边说的是"这个回合为什么失败"，这边说的是
    /// "这条流为什么结束"，两个上游类型各写各的字段名，本仓照抄，不合并。
    /// </remarks>
    internal static FinishReason ReadFinishReason(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " finish reason");
        var kind = SessionJsonRead.Text(
            SessionJsonRead.Required(source, "kind", subject),
            subject + " finish reason kind");

        return kind switch
        {
            FinishKinds.Stop => StopFinish.Instance,
            FinishKinds.ToolCalls => ToolCallsFinish.Instance,
            FinishKinds.MaxTokens => MaxTokensFinish.Instance,

            FinishKinds.Aborted => new AbortedFinish(
                ReadFailure(SessionJsonRead.Required(source, "failure", subject), subject)),

            FinishKinds.Error => new ErrorFinish(
                ReadFailure(SessionJsonRead.Required(source, "failure", subject), subject)),

            _ => throw new SessionFormatException(
                $"finish reason kind \"{kind}\" is not bridged; refusing to guess why the stream ended"),
        };
    }

    /// <summary>七个 <c>turn/end</c> 的 <c>kind</c> 字面量。</summary>
    /// <remarks>
    /// 写一侧取 <see cref="TurnEndReason.Kind"/>，读一侧需要编译期常量。两处的对齐由
    /// <c>ScalarReaderTests</c> 里那条"七个变体的 <c>Kind</c> 与这里逐字相等"的用例钉住。
    /// </remarks>
    private static class TurnEndKinds
    {
        internal const string Completed = "completed";
        internal const string Aborted = "aborted";
        internal const string Blocked = "blocked";
        internal const string Error = "error";
        internal const string MaxTokens = "max-tokens";
        internal const string Interrupted = "interrupted";
        internal const string Forked = "forked";
    }

    /// <summary>五个 <c>cancel cause</c> 的 <c>kind</c> 字面量。</summary>
    private static class CancelKinds
    {
        internal const string User = "user";
        internal const string Parent = "parent";
        internal const string Hook = "hook";
        internal const string Disposed = "disposed";
        internal const string Legacy = "legacy";
    }
}
