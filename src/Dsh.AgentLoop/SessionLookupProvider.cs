namespace Dsh.AgentLoop;

using Dsh.Rpc.Host;
using Dsh.Session;

/// <summary>
/// <c>session</c> lookup provider（上游 <c>packages/core/session</c> 构造函数注册的那一条）。
/// </summary>
/// <remarks>
/// <b>resolve 是同步委派，不是第二次身份校验。</b> 上游 `resolve: sessionId =&gt; this.get(sessionId)`
/// 直接返回活会话或 `undefined`；`SessionId` 只是 brandString，wire 上的字符串形状由 codec 负责。
/// 这里照办：字符串铸成 `SessionId` 后查 `SessionStore`，找不到返回 <see langword="null"/>；
/// 非字符串是线上形状错误，抛出去让 `RemoteLookupResolver` 落成 Failed 档。
/// </remarks>
public sealed class SessionLookupProvider(SessionStore sessions) : ILookupProvider
{
    /// <summary>注册表里的 key（上游字面量）。</summary>
    public const string LookupKey = "session";

    /// <summary>替换掉的线上字段名（上游 <c>wire: 'sessionId'</c>）。</summary>
    public const string WireName = "sessionId";

    /// <inheritdoc />
    public string Wire => WireName;

    /// <inheritdoc />
    public Task<object?> ResolveAsync(object? wireIdentity, CancellationToken signal = default)
    {
        signal.ThrowIfCancellationRequested();
        if (wireIdentity is not string text)
        {
            throw new ArgumentException("sessionId must be a string", nameof(wireIdentity));
        }

        return Task.FromResult<object?>(sessions.Get(new SessionId(text)));
    }
}
