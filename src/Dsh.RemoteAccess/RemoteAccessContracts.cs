namespace Dsh.RemoteAccess;

using Dsh.Rpc;

/// <summary>
/// 一次调用或一个转发事件触碰的**资源**（上游 <c>RemoteAccessResource</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 两种形态：无 id 的 <c>global</c>，与带一种 kind 的具名身份。</b>
/// 上游注释：*"Resources are independent: access to one resource implies no access to any other."*
/// 这句是这套控制的根——**没有继承、没有层级**，每一次判定只看它自己那一份绑定。
/// </para>
/// <para>
/// <b>⚠️ 与上游的结构性差异（<c>§568</c> 的教训）。</b> 上游是
/// <c>TypertResourceKind</c> 上的 merge-extensible 映射（各 domain 用 <c>declare module</c>
/// 加一种 kind）。本仓没有那个机制，**也不该为它造一个开放映射**——那会造出
/// "看起来能扩展、其实没人扩展"的空壳。改用 `kind` 字符串 + 可选 `id`：
/// <c>global</c> 是唯一天生无 id 的那种，其余 kind 带 id，而"哪些 kind 合法"
/// 由注册方在建立绑定时给出。
/// </para>
/// </remarks>
public sealed record RemoteAccessResource
{
    /// <summary>无身份的资源 kind（上游 <c>'global'</c>）。</summary>
    public const string GlobalKind = "global";

    /// <summary>资源 kind。</summary>
    public required string Kind { get; init; }

    /// <summary>具名身份；<c>global</c> 时为 <see langword="null"/>。</summary>
    /// <remarks>
    /// <b>⚠️ 身份是**线上值**</b>（上游：*"Identities are wire values, read before any lookup
    /// resolves or validates them"*）。这条很关键：访问判定发生在 lookup **之前**，
    /// 所以它拿到的是对端写过来的那个字符串，不是一个已解析的对象。
    /// </remarks>
    public string? Id { get; init; }

    /// <summary>无身份的 <c>global</c> 资源。</summary>
    public static RemoteAccessResource Global { get; } = new() { Kind = GlobalKind };

    /// <summary>一种具名身份的资源。</summary>
    /// <param name="kind">kind；不能是 <c>global</c>。</param>
    /// <param name="id">该 kind 下的身份（线上值）。</param>
    /// <returns>资源。</returns>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 为空或是 <c>global</c>。</exception>
    public static RemoteAccessResource Of(string kind, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(id);
        if (string.Equals(kind, GlobalKind, StringComparison.Ordinal))
        {
            throw new ArgumentException("the global resource carries no id", nameof(kind));
        }

        return new RemoteAccessResource { Kind = kind, Id = id };
    }
}

/// <summary>
/// 一次访问判定的结果（上游 <c>RemoteAccessDecision</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 只有两种结局，且拒绝必须带理由。</b> 理由是给对端看的（上游把它塞进
/// <c>remote-access/denied</c> 的诊断里），所以它不该是"不许"这种话，而该说清"为什么不许"。
/// </remarks>
public sealed record RemoteAccessDecision
{
    private RemoteAccessDecision(bool allowed, string? reason)
    {
        IsAllow = allowed;
        Reason = reason;
    }

    /// <summary>是否允许。</summary>
    public bool IsAllow { get; }

    /// <summary>拒绝的理由；允许时为 <see langword="null"/>。</summary>
    public string? Reason { get; }

    /// <summary>允许。</summary>
    public static RemoteAccessDecision Allow { get; } = new(true, null);

    /// <summary>拒绝。</summary>
    /// <param name="reason">稳定理由词（上游用 <c>no-allow</c>／<c>policy-failed</c> 这类短词）。</param>
    /// <returns>拒绝。</returns>
    public static RemoteAccessDecision Deny(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new RemoteAccessDecision(false, reason);
    }
}

/// <summary>一个角色：在某一种 kind 的资源上允许的一组动作（上游 <c>RemoteAccessRole</c>）。</summary>
/// <remarks>
/// <b>⚠️ <see cref="Name"/> 只用于诊断。</b> 上游注释：*"Name for diagnostics; decisions read
/// only <c>resource</c> and <c>actions</c>."* 所以判定链里**一次都不读它**——
/// 读它会让"改个名字"这种无害操作影响判定结果。
/// </remarks>
public sealed record RemoteAccessRole
{
    /// <summary>显示名（仅诊断）。</summary>
    public required string Name { get; init; }

    /// <summary>这个角色管辖的资源 kind。</summary>
    public required string ResourceKind { get; init; }

    /// <summary>在绑定的那份资源上允许的动作。</summary>
    public required IReadOnlyList<string> Actions { get; init; }
}

/// <summary>
/// 把一个角色绑到一份具体资源上（上游 <c>RemoteAccessBinding</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ <see cref="Condition"/> 是这套控制里唯一"可编程"的部分，也是唯一会抛的。</b>
/// 上游注释：*"Called synchronously, only for a binding whose resource matches and whose role
/// lists the action."* 两个"only"都是判据点：**资源不匹配的角色不该被调用，动作不在表里的也不该**。
/// </remarks>
public sealed record RemoteAccessBinding
{
    /// <summary>绑定的角色。</summary>
    public required RemoteAccessRole Role { get; init; }

    /// <summary>这份绑定管辖的具体资源。</summary>
    public required RemoteAccessResource Resource { get; init; }

    /// <summary>
    /// 对某个动作的细化判定；省略时**直接允许**（角色表命中即通过）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 它在资源与动作都匹配之后才被调用</b>，参数里带那次具体调用的具名实参；
    /// 对事件、快照、列表过滤这三处调用，实参为 <see langword="null"/>（它们只回答"这个动作"）。
    /// </remarks>
    public Func<RemoteAccessConditionRequest, RemoteAccessDecision>? Condition { get; init; }
}

/// <summary>条件回调的入参（上游 <c>RemoteAccessCondition</c> 的 request）。</summary>
public sealed record RemoteAccessConditionRequest
{
    /// <summary>被问的动作。</summary>
    public required string Action { get; init; }

    /// <summary>这份绑定管辖的资源。</summary>
    public required RemoteAccessResource Resource { get; init; }

    /// <summary>那次具体调用的具名实参；事件／快照／列表过滤时为 <see langword="null"/>。</summary>
    public IReadOnlyDictionary<string, object?>? Args { get; init; }
}

/// <summary>
/// 一种 principal kind 的授权策略（上游 <c>RemoteAccessPolicy</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 一个 kind 只允许注册一份策略。</b> 上游用 <c>Map&lt;kind, entry&gt;</c>；
/// 重复注册要显式报错——两份策略同时生效会让判定结果取决于注册顺序，
/// 那是**不可复现**的行为。
/// </remarks>
public sealed class RemoteAccessPolicy
{
    /// <summary>这份策略服务的 principal kind。</summary>
    public required PrincipalKind PrincipalKind { get; init; }

    /// <summary>列出该身份当前的全部绑定。</summary>
    /// <remarks>
    /// <b>⚠️ 它每次判定都会被调用一次。</b> 上游 <c>allows</c> 的注释写明了后果：
    /// *"Each check reads the policy's bindings again, so a long-running stream sees binding
    /// changes from the next check on."* 所以它必须是"当前状态的快照"，不能缓存。
    /// </remarks>
    public required Func<IReadOnlyList<RemoteAccessBinding>> Bindings { get; init; }

    /// <summary>拒绝时给出理由；省略时用 <c>no-allow</c>。</summary>
    /// <remarks>
    /// <b>⚠️ 它只在"角色表命中但条件拒绝"时被问</b>——上游 <c>explain</c> 的调用点。
    /// "没有任何绑定覆盖"那种拒绝用默认词，不问策略。
    /// </remarks>
    public Func<RemoteAccessRequest, string?>? Explain { get; init; }
}

/// <summary>一次判定请求（上游 <c>RemoteAccessRequest</c>）。</summary>
public sealed record RemoteAccessRequest
{
    /// <summary>谁在问。</summary>
    public required PrincipalKind Principal { get; init; }

    /// <summary>Host-authenticated public guest identifier, when present.</summary>
    public GuestPrincipal? Guest { get; init; }

    /// <summary>问的是哪个动作：<c>&lt;namespace&gt;/&lt;method&gt;</c> 或 <c>event:&lt;name&gt;</c>。</summary>
    public required string Action { get; init; }

    /// <summary>这次调用触碰的资源；**每一个都判定通过才算通过**。</summary>
    public required IReadOnlyList<RemoteAccessResource> Resources { get; init; }

    /// <summary>那次调用的具名实参（条件可读）；无实参时为 <see langword="null"/>。</summary>
    public IReadOnlyDictionary<string, object?>? Args { get; init; }
}
