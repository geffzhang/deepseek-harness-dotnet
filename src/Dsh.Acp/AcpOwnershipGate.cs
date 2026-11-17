namespace Dsh.Acp;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// ACP 桥的代理所有权门：拒绝"同 id 冒充者"接管一次权限提问
/// （上游 <c>packages/acp/acp/src/index.ts:109-112</c> 的 <c>ownedRecord</c>
/// ＋ <c>:160</c> 那道 <c>record === undefined</c> 门）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（按纯函数面切格，不按桥本体切格）：</b> 上游 <c>ownedRecord</c> 是
/// 桥本体 <c>sessions</c> 注册表上的一个闭包——它先按 id 取条目、再用
/// <c>record.owns(agent)</c> 做引用相等判断。本片只落<strong>那道引用相等门本身</strong>
/// 与它在权限提问链上的后果：注册表查询收成调用方给的委托
/// <see cref="RequestOwnedAsync"/> 的 <c>resolveOwner</c>，判等收成
/// <see cref="Owns"/> 的 <see cref="object.ReferenceEquals(object?, object?)"/>。
/// 桥本体的注册表与 JSON-RPC 连接<b>不提供方法、不假装成功</b>，余账如实写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 为什么不直接用本仓的 <c>AgentRegistry.IsOwnedBy</c>：</b> 那道门判的是
/// 「子代理是不是由<b>那一个父代理</b>创建的」（条目上记的 <c>Owner</c> 引用），
/// 属于运行时谱系；本条判的是「这个 id 在注册表里登记的那个代理，是不是
/// <b>眼前这一个</b>」（条目上的 <c>Agent</c> 引用，上游 <c>this.agent === agent</c>），
/// 属于身份防冒。两个观察面、两个失败方向：前者问"谁创建了我"，后者问"你是不是就是他"。
/// 把这条并进 <c>IsOwnedBy</c> 会让"根代理拥有自己"与"同 id 冒充者"两档互相顶掉。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游
/// <c>sessions.get(agent.session.id)</c> 收成委托 <c>resolveOwner(SessionId)</c>；
/// 上游 <c>record?.owns(agent) === true</c> 收成 <see cref="Owns"/> 的引用相等；
/// 上游「<c>record === undefined || callId === undefined</c> ⇒ <c>return next()</c>」
/// 收成显式的 <see cref="ApprovalOutcome.Unavailable"/> —— 本仓没有"链上下一个应答者"
/// 这一层可交回，等价后果是「<b>不提问、也不放行</b>」，与 <c>AcpPermissionPolicy</c>
/// 的无 <c>callId</c> 门同一处置。上游 <c>approval.spec.ts:68</c> 那条判据用
/// 「session id 完全相同、对象不同」的伪造 agent 钉死这格：光比 id 字符串会通过，
/// 只有比引用才会拒。
/// </para>
/// </remarks>
public static class AcpOwnershipGate
{
    /// <summary>
    /// 注册表里这个 id 登记的那个代理，是不是眼前这一个（上游 <c>AcpSession.owns</c>）。
    /// </summary>
    /// <param name="registered">注册表按 id 查到的代理；未登记时为 <see langword="null"/>。</param>
    /// <param name="candidate">请求方交上来的代理。</param>
    /// <returns>两者是同一个引用时为真。</returns>
    /// <remarks>
    /// <b>比的是引用，不是 id、不是 <c>Equals</c>。</b> 上游原文逐字是
    /// <c>return this.agent === agent</c>；一个把 session id 抄成相同值的伪造对象
    /// 在这里必须被拒——这正是 <c>approval.spec.ts:68</c> 那条判据的全部意义。
    /// <c>IAgent</c> 在本仓没有值相等重载，因此 <see cref="object.ReferenceEquals(object?, object?)"/>
    /// 就是唯一正确的判据，也不会被"两个 id 相同的不同对象"骗过。
    /// </remarks>
    public static bool Owns(IAgent? registered, IAgent candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return ReferenceEquals(registered, candidate);
    }

    /// <summary>
    /// 先确认代理身份、再走 <see cref="AcpPermissionPolicy.RequestAsync"/> 的权限提问。
    /// </summary>
    /// <param name="candidate">请求方交上来的代理（可能是同 id 冒充者）。</param>
    /// <param name="callId">这次提问指向的工具调用 id。</param>
    /// <param name="resolveOwner">
    /// 注册表查询：按 id 取回登记的那个代理；没登记返回 <see langword="null"/>。
    /// 本片把这个闭包参数化，不造桥本体的注册表。
    /// </param>
    /// <param name="ask">真正向客户端提问的委托。</param>
    /// <returns>封闭结局；身份门没过时是 <see cref="ApprovalOutcome.Unavailable"/>。</returns>
    /// <remarks>
    /// <b>两道门短路在提问之前。</b> 上游 <c>index.ts:160-162</c> 先判
    /// <c>record === undefined || callId === undefined</c> 才 <c>drainUpdates()</c>：
    /// 身份不对或没有工具调用身份时，客户端<b>根本不会被问</b>。本片把这两道门
    /// 都放在 <paramref name="ask"/> 之前，且两条都收成显式 <see cref="ApprovalOutcome.Unavailable"/>
    /// ——「没有资格问」不是「问了被拒」，更不是「问了被放行」。
    /// </remarks>
    public static Task<ApprovalOutcome> RequestOwnedAsync(
        IAgent candidate,
        ToolCallId? callId,
        Func<SessionId, IAgent?> resolveOwner,
        Func<AcpPermissionPolicy.AcpPermissionRequest, Task<AcpPermissionPolicy.AcpPermissionAnswer>> ask)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(resolveOwner);
        ArgumentNullException.ThrowIfNull(ask);

        // 上游 ownedRecord(agent)：按 id 取条目，再用 owns 的引用相等确认。
        // ⚠️ 不是 candidate.Id == registered?.Id —— 那正是同 id 冒充者要钻的缝。
        var registered = resolveOwner(candidate.Id);
        if (!Owns(registered, candidate))
        {
            return Task.FromResult(ApprovalOutcome.Unavailable);
        }

        // 身份对了才进入上游那一段：callId 门 ＋ 广告两个选项 ＋ 映射应答。
        return AcpPermissionPolicy.RequestAsync(candidate.Id, callId, ask);
    }
}
