namespace Dsh.Acp;

/// <summary>
/// assistant 更新投递失败的归属（上游 <c>onSessionEvent</c> 的 <c>??=</c> 那一格）。
/// </summary>
/// <remarks>
/// 只有与当前 in-flight prompt 回合号相同的 <c>assistant/message</c> 失败才算它的错；
/// 别回合的投递失败只记日志、不带进 prompt 结算。同一个 prompt 的第一次失败会被留下
/// （<c>??=</c>），后续失败不改写它——结算文案要指向最先暴露问题的那条。
/// </remarks>
public sealed class AcpOutputErrorState
{
    /// <summary>归属给当前 prompt 的首个输出失败；<see langword="null"/> 表示没有。</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// 观察一次输出投递失败。
    /// </summary>
    /// <returns>这条失败是否被当前 prompt 认领。</returns>
    public bool ObserveFailure(bool hasInflight, int? activeTurn, int eventTurn, string failure)
    {
        if (!hasInflight || activeTurn is null || activeTurn != eventTurn)
        {
            return false;
        }

        Error ??= failure;
        return true;
    }
}
