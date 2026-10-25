namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>把会话事件里那几个"小联合"编成落盘 JSON：失败事实、回合结束原因、取消原因、工具失败身份。</summary>
/// <remarks>
/// <para>
/// <b>这四个都是上游的 merge-extensible 求和类型，本仓落成封闭的子类层级。</b>
/// 差别落在这一层：上游的写一方能写出一个本仓不认识的 <c>kind</c>，而本仓的子类
/// 就那几个。所以这里的 <c>switch</c> 兜底是**抛**而不是"原样透传"——
/// 一个本仓认不出的子类只能是插件从自己的程序集里加进来的，而它的形状没人定义过
/// （登记为 `C110`/`C153`）。
/// </para>
/// <para>
/// <b>三处"存在即真"的字段在这一层显形。</b> <c>status</c>、<c>providerRetryAfterMs</c>、
/// <c>requestId</c>、<c>offloadImages</c>、<c>reason</c> 全是"有值才出现"，
/// 与 <see cref="LlmFailure"/> 里的可空字段一一对上；而 <c>kind</c> 是无条件写的。
/// </para>
/// </remarks>
internal static class ScalarJson
{
    /// <summary>编一份失败事实。</summary>
    /// <param name="failure">失败事实。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// <b><c>offloadImages</c> 的落盘不校验范围，照抄上游。</b> 上游只在校验旁路里看它，
    /// 所以一个越界值能进日志——把这一条"修正"成本仓拒绝，会让一份上游能写出的日志
    /// 在本仓写不出来。
    /// </remarks>
    internal static SessionJsonValue EncodeFailure(LlmFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("message", new SessionJsonString(failure.Message)),
            new("code", new SessionJsonString(failure.Code)),
        ];

        if (failure.Status is { } status)
        {
            entries.Add(new("status", SessionJsonNumber.Of((long)status)));
        }

        if (failure.ProviderRetryAfterMs is { } retryAfter)
        {
            entries.Add(new("providerRetryAfterMs", SessionJsonNumber.Of(retryAfter)));
        }

        if (failure.RequestId is { } requestId)
        {
            entries.Add(new("requestId", new SessionJsonString(requestId.Value)));
        }

        if (failure.OffloadImages is { } offload)
        {
            entries.Add(new("offloadImages", SessionJsonNumber.Of(offload)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编一个回合结束原因。</summary>
    /// <param name="reason">原因。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">原因类型未移植。</exception>
    internal static SessionJsonValue EncodeTurnEndReason(TurnEndReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        return reason switch
        {
            AbortedTurnEnd aborted => SessionJson.Object(
                ("kind", new SessionJsonString(aborted.Kind)),
                ("reason", EncodeCancelCause(aborted.Reason))),

            ErrorTurnEnd error => SessionJson.Object(
                ("kind", new SessionJsonString(error.Kind)),
                ("error", EncodeFailure(error.Error))),

            CompletedTurnEnd or BlockedTurnEnd or MaxTokensTurnEnd
                or InterruptedTurnEnd or ForkedTurnEnd =>
                SessionJson.Object(("kind", new SessionJsonString(reason.Kind))),

            _ => throw new NotSupportedException(
                $"turn end reason \"{reason.GetType().Name}\" is not bridged (B3.1h1c); refusing to write a half-encoded row"),
        };
    }

    /// <summary>编一个取消原因。</summary>
    /// <param name="cause">取消原因。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">原因类型未移植。</exception>
    /// <remarks>
    /// <b><c>legacy</c> 只有这一条路能量产：导入原始粗粒度记录的迁移路径。</b>
    /// 它在本仓是 <see cref="AgentCancelCause"/> 的子类（这样"耐久原因"与
    /// "活跃原因"共用一套类型），于是活跃取消那一侧也能构造出它——那个组合不会自己出现，
    /// 但真出现了也要能写出一个上游认得的形状，而不是崩。
    /// </remarks>
    internal static SessionJsonValue EncodeCancelCause(AgentCancelCause cause)
    {
        ArgumentNullException.ThrowIfNull(cause);

        return cause switch
        {
            HookAgentCancel hook => SessionJson.Object(
                ("kind", new SessionJsonString(hook.Kind)),
                ("reason", new SessionJsonString(hook.Reason))),

            UserAgentCancel or ParentAgentCancel or DisposedAgentCancel or LegacyAgentCancel =>
                SessionJson.Object(("kind", new SessionJsonString(cause.Kind))),

            _ => throw new NotSupportedException(
                $"cancel cause \"{cause.GetType().Name}\" is not bridged (B3.1h1c); refusing to write a half-encoded row"),
        };
    }

    /// <summary>编一份工具失败身份（<c>tool/result</c> 的 <c>error</c>）。</summary>
    /// <param name="error">失败身份。</param>
    /// <returns>JSON 对象。</returns>
    internal static SessionJsonValue EncodeToolResultError(ToolResultError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error.Reason is null
            ? SessionJson.Object(
                ("name", new SessionJsonString(error.Name)),
                ("code", new SessionJsonString(error.Code)))
            : SessionJson.Object(
                ("name", new SessionJsonString(error.Name)),
                ("code", new SessionJsonString(error.Code)),
                ("reason", new SessionJsonString(error.Reason)));
    }
}
