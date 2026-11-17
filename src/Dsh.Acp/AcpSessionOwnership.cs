namespace Dsh.Acp;

using Dsh.Session;

/// <summary>
/// ACP 桥的会话所有权门：只把桥拥有那一个会话的 durable 事件送进输出投影
/// （上游 <c>packages/acp/acp/src/session.ts:188-190</c> 的 <c>ownsSession</c>
/// ＋ <c>index.ts:135-138</c> 的 <c>session/event</c> 监听器；
/// 判据 <c>edges.spec.ts:89</c>／<c>:102</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（按纯函数面切格，不按桥本体切格）：</b> 上游
/// <c>ctx.on('session/event', (session, event) =&gt; { const record = sessions.get(session.header.id);
/// if (record?.ownsSession(session) === true) record.onSessionEvent(session, event) })</c>
/// 是桥本体的事件接线。本片只落<strong>那道引用相等门</strong>与它在分发链上的后果：
/// 注册表查询收成调用方给的委托 <see cref="Dispatch"/> 的 <c>resolveOwner(SessionId)</c>，
/// 判等收成 <see cref="OwnsSession"/> 的 <see cref="object.ReferenceEquals(object?, object?)"/>，
/// <c>onSessionEvent</c> 那一段输出投影（<c>assistantUpdates</c>／<c>toolCallUpdate</c>／
/// <c>notify</c>，依赖 token-meter 与 JSON-RPC 连接）收成委托 <c>dispatch</c>。
/// 桥本体<b>不提供方法、不假装成功</b>，余账如实写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 判重（与 §443 的代理所有权门不是同一格）：</b> <see cref="AcpOwnershipGate.Owns"/>
/// 比的是「这个 id 登记的 <b>代理</b>是不是眼前这一个」（<c>IAgent</c> 引用，
/// 身份防冒，失败后果是<b>不提问</b>）；本条比的是「这条事件归属的 <b>会话</b>
/// 是不是桥拥有的那一个」（<c>Session</c> 引用，事件归属，失败后果是
/// <b>不产出 session/update</b>）。上游也是两个不同的方法（<c>owns</c> vs
/// <c>ownsSession</c>）与两条不同的判据（<c>approval.spec.ts:68</c> vs
/// <c>edges.spec.ts:89</c>）。<b>关键差别：同一个会话可以由进程内另一个 producer 驱动</b>
/// （<c>edges.spec.ts:102</c>），只要 <c>Session</c> 引用是同一个就照样放行——
/// 用代理门顶替会话门会把这条合法情形误拒。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游
/// <c>sessions.get(session.header.id)</c> 收成委托 <c>resolveOwner(SessionId)</c>；
/// 上游 <c>record?.ownsSession(session) === true</c> 收成
/// <see cref="OwnsSession"/> 的引用相等；上游「门没过就什么都不做」收成
/// 「<paramref name="dispatch"/> 不被调用」——本仓没有桥本体的输出投影可触发，
/// 等价后果就是「零 session/update、零通知」。
/// </para>
/// </remarks>
public static class AcpSessionOwnership
{
    /// <summary>
    /// 桥拥有的那个会话，是不是这条事件归属的会话（上游 <c>AcpSession.ownsSession</c>）。
    /// </summary>
    /// <param name="registered">注册表按 id 查到的会话；未登记时为 <see langword="null"/>。</param>
    /// <param name="candidate">事件归属的会话。</param>
    /// <returns>两者是同一个引用时为真。</returns>
    /// <remarks>
    /// <b>比的是引用，不是 id、不是 <c>Equals</c>。</b> 上游原文逐字是
    /// <c>return this.agent.session === session</c>。一个进程内别的 producer 用同一个
    /// <c>Session</c> 对象发事件是合法的（<c>edges.spec.ts:102</c>），但一个"同 id、
    /// 不同对象"的会话必须被挡在外面（<c>edges.spec.ts:89</c>）——只有引用相等能同时满足两边。
    /// </remarks>
    public static bool OwnsSession(Session? registered, Session candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return ReferenceEquals(registered, candidate);
    }

    /// <summary>
    /// 先确认会话身份、再把事件交给输出投影（上游 <c>ctx.on('session/event')</c> 的整段）。
    /// </summary>
    /// <param name="candidate">事件归属的会话。</param>
    /// <param name="resolveOwner">
    /// 注册表查询：按 id 取回登记的那个会话；没登记返回 <see langword="null"/>。
    /// 本片把这个闭包参数化，不造桥本体的会话注册表。
    /// </param>
    /// <param name="dispatch">
    /// 真正把事件送进输出投影的动作；只有身份门通过时才会被调用。
    /// </param>
    /// <returns>身份门是否通过（即 <paramref name="dispatch"/> 是否被调用）。</returns>
    /// <remarks>
    /// <b>门短路在投影之前。</b> 上游 <c>index.ts:136-137</c> 先查表、再 <c>ownsSession</c>、
    /// 最后才 <c>onSessionEvent</c>：身份不对时输出投影<b>根本不被调用</b>，客户端
    /// 收不到任何 session/update。本片把这条后果收成「<paramref name="dispatch"/> 没被调用」
    /// ——这是本片能观察到的等价量，而不是假装真的发出了一条通知。
    /// </remarks>
    public static bool Dispatch(
        Session candidate,
        Func<SessionId, Session?> resolveOwner,
        Action<Session> dispatch)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(resolveOwner);
        ArgumentNullException.ThrowIfNull(dispatch);

        // 上游 sessions.get(session.header.id) + record?.ownsSession(session) === true。
        // ⚠️ 不是 candidate.Id == registered?.Id —— 那正是「同 id 冒充」要钻的缝。
        var registered = resolveOwner(candidate.Id);
        if (!OwnsSession(registered, candidate))
        {
            return false;
        }

        dispatch(candidate);
        return true;
    }
}
