namespace Dsh.Session;

/// <summary>一条 <c>session/title</c> 事件的载荷（上游 <c>SessionTitleEventData</c>）。</summary>
public sealed record SessionTitleEventData(
    string Title,
    IReadOnlyList<SessionSeq> MessageSeqs,
    SessionTitleSource Source);

/// <summary>显式用户改名的输入不合法。</summary>
public sealed class SessionTitleInvalidException(string message) : ArgumentException(message);

/// <summary>把用户输入变成 user-source 的标题事件载荷。</summary>
public static class SessionTitleRename
{
    /// <summary>
    /// 规范化到接受标题的字节帽；没有任何可见字符则拒绝。
    /// 用户改名不引用人类消息，messageSeqs 必须为空。
    /// </summary>
    public static SessionTitleEventData Create(string input, SessionTitleBudgets budgets)
    {
        ArgumentNullException.ThrowIfNull(input);
        var title = SessionTitleText.Normalize(input, budgets.MaxTitleBytes);
        if (title.Length == 0)
            throw new SessionTitleInvalidException("session title must contain visible characters");

        return new SessionTitleEventData(title, [], new SessionTitleSource.User());
    }
}
