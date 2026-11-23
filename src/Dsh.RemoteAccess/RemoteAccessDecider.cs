namespace Dsh.RemoteAccess;

using Dsh.Rpc;

/// <summary>
/// 远端访问的**判定链**（上游 <c>RemoteAccessService.decide</c>／<c>allows</c>／<c>snapshotFor</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个类不碰 <c>Context</c>，也不发帧。</b> 上游把那三条判定与"快照流 + 通知"放在同一个
/// <c>RemoteAccessService</c> 里（424 行），本仓切开：判定的输入只有四个值，输出一个决定；
/// 通知与流是装配层的事（要 `AbortSignal` 与订阅者表）。
/// </para>
/// <para>
/// <b>⚠️ 三道门，顺序不可换：</b>
/// </para>
/// <list type="number">
/// <item><b>owner 直接放行</b>——本地用户的操作不该被自己的授权层挡住（上游第一行）。</item>
/// <item><b><c>remoteAccess/follow</c> 直接放行</b>——每个 Peer 都要能读自己的快照，
/// 否则它会看不见自己有什么权限。</item>
/// <item><b>没注册策略 ⇒ 拒绝</b>（<c>no-allow</c>）——**缺省是关，不是开**。</item>
/// </list>
/// </remarks>
public sealed class RemoteAccessDecider
{
    /// <summary>"读自己快照"的动作名（上游 <c>FOLLOW_ACTION</c>）。</summary>
    public const string FollowAction = "remoteAccess/follow";

    /// <summary>没有任何绑定覆盖时的拒绝理由（上游 <c>NO_ALLOW</c>）。</summary>
    public const string NoAllow = "no-allow";

    /// <summary>策略自己抛了时的拒绝理由（上游 <c>POLICY_FAILED</c>）。</summary>
    public const string PolicyFailed = "policy-failed";

    private readonly Dictionary<PrincipalKind, RemoteAccessPolicy> _policies = [];
    private static void NoopReport(string message, Exception? error)
    {
        _ = message;
        _ = error;
    }

    private readonly Action<string, Exception?> _report;

    /// <summary>建一个判定器。</summary>
    /// <param name="report">策略抛错时的上报回调（上游用 <c>ctx.logger.warn</c>）。</param>
    public RemoteAccessDecider(Action<string, Exception?>? report = null)
    {
        _report = report ?? NoopReport;
    }

    /// <summary>注册一种 principal kind 的策略。</summary>
    /// <param name="policy">策略。</param>
    /// <exception cref="InvalidOperationException">该 kind 已有策略。</exception>
    /// <remarks>
    /// <b>⚠️ 重复注册必须抛。</b> 两份策略同时生效会让判定结果取决于注册顺序——
    /// 那是不可复现的行为，比"少一份策略"难查得多。
    /// </remarks>
    public void Register(RemoteAccessPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!_policies.TryAdd(policy.PrincipalKind, policy))
        {
            throw new InvalidOperationException(
                $"a remote access policy for {policy.PrincipalKind} is already registered");
        }
    }

    /// <summary>撤下一份策略（上游 <c>invalidate</c> 的注册那一半）。</summary>
    /// <param name="kind">要撤的 kind。</param>
    /// <returns>是否撤到了。</returns>
    public bool Unregister(PrincipalKind kind) => _policies.Remove(kind);

    /// <summary>
    /// 判定一次请求（上游 <c>decide</c>）。
    /// </summary>
    /// <param name="request">请求。</param>
    /// <returns>允许，或带理由的拒绝。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 每一个资源都必须通过。</b> 上游对 <c>request.resources</c> 逐个判定，任一拒绝即整体拒绝。
    /// 理由：一次调用触碰多份资源时，"其中一份没权限"就足以构成拒绝——
    /// 放行会让调用方以为自己碰得到全部。
    /// </para>
    /// <para>
    /// <b>⚠️ 空资源列表 ⇒ 允许。</b> 这不是捷径：一个不触碰任何资源的动作（例如
    /// <c>listProviders</c>）在资源这个维度上没有可拒的东西，它的准入由前三道门管。
    /// 上游的 <c>for</c> 循环在空列表上直接落到 <c>return ALLOW</c>，语义相同。
    /// </para>
    /// </remarks>
    public RemoteAccessDecision Decide(RemoteAccessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 门 1：owner 放行。
        if (request.Principal == PrincipalKind.Owner) return RemoteAccessDecision.Allow;

        // 门 2：读自己快照的动作放行——否则 Peer 看不见自己有什么权限。
        if (string.Equals(request.Action, FollowAction, StringComparison.Ordinal))
        {
            return RemoteAccessDecision.Allow;
        }

        // 门 3：没策略 ⇒ 拒绝。缺省是关。
        if (!_policies.TryGetValue(request.Principal, out var policy))
        {
            return RemoteAccessDecision.Deny(NoAllow);
        }

        var bindings = BindingsOf(policy, request.Action);
        if (bindings is null) return RemoteAccessDecision.Deny(PolicyFailed);

        foreach (var resource in request.Resources)
        {
            var evaluation = Evaluate(policy, bindings, request.Action, resource, request.Args);
            switch (evaluation.Kind)
            {
                case EvaluationKind.Allow:
                    continue;
                case EvaluationKind.Failed:
                    return RemoteAccessDecision.Deny(PolicyFailed);
                case EvaluationKind.Refuse:
                    // ⚠️ 条件是唯一能给出**具体**理由的地方；没有条件拒绝过就用默认词。
                    return evaluation.Refusal ?? Explain(policy, request);
                default:
                    throw new InvalidOperationException($"unreachable evaluation {evaluation.Kind}");
            }
        }

        return RemoteAccessDecision.Allow;
    }

    /// <summary>
    /// 列表过滤：这份资源在**不带实参**时是否允许（上游 <c>allows</c> 的判定那一半）。
    /// </summary>
    /// <param name="principal">调用方身份。</param>
    /// <param name="action">当前调用对应的动作。</param>
    /// <param name="resource">一个结果项的资源。</param>
    /// <returns>是否允许。</returns>
    /// <remarks>
    /// <b>⚠️ 带 <c>principal</c> 与 <c>action</c> 作参数，而不是从上下文读。</b>
    /// 上游的 <c>allows</c> 从 <c>this.ctx.invocation</c> 里取这两样，于是它只能被
    /// "正在处理一次远端调用"的代码调用。本仓把输入显式化，判定链因此可独立测试；
    /// **装配层负责从上下文取出这两个值再传进来**。
    /// </remarks>
    public bool Allows(PrincipalKind principal, string action, RemoteAccessResource resource)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(resource);

        // 与 Decide 同源的三道门，只是没有资源列表要遍历。
        if (principal == PrincipalKind.Owner) return true;
        if (string.Equals(action, FollowAction, StringComparison.Ordinal)) return true;

        if (!_policies.TryGetValue(principal, out var policy)) return false;

        var bindings = BindingsOf(policy, action);
        return bindings is not null
            && Evaluate(policy, bindings, action, resource, args: null).Kind == EvaluationKind.Allow;
    }

    /// <summary>列出一份策略当前列出的绑定数（判据与诊断用）。</summary>
    /// <param name="kind">principal kind。</param>
    /// <returns>绑定数；未注册时 0。</returns>
    public int BindingCount(PrincipalKind kind) =>
        _policies.TryGetValue(kind, out var policy) ? policy.Bindings().Count : 0;

    /// <summary>取一份策略的绑定；策略抛了时上报并给 <see langword="null"/>。</summary>
    /// <param name="policy">策略。</param>
    /// <param name="purpose">为什么读（进日志）。</param>
    /// <returns>绑定列表；失败时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 策略失败必须被**容纳**在这一次问话里。</b> 上游注释：
    /// *"A policy failure is contained to this question, so one faulty rule cannot break a shared
    /// event stream."* 一条坏规则不该让整条共享事件流崩掉。
    /// </remarks>
    private IReadOnlyList<RemoteAccessBinding>? BindingsOf(RemoteAccessPolicy policy, string purpose)
    {
        try
        {
            return policy.Bindings();
        }
        catch (Exception error)
        {
            _report($"remote access: the {policy.PrincipalKind} policy failed to list bindings for {purpose}", error);
            return null;
        }
    }

    /// <summary>在一份资源上找一个允许该动作的绑定。</summary>
    /// <param name="policy">策略（只为上报）。</param>
    /// <param name="bindings">当前绑定。</param>
    /// <param name="action">被问的动作。</param>
    /// <param name="resource">被问的资源。</param>
    /// <param name="args">实参；无实参时为 <see langword="null"/>。</param>
    /// <returns>判定。</returns>
    /// <remarks>
    /// <b>⚠️ 三个"only"都是判据点：</b> 资源不匹配的绑定**不调用**条件；角色动作表里没有这个动作的
    /// **不调用**条件；没有条件的绑定直接允许。任何一个放松，都会让"条件被无谓地执行"
    /// ——而那些条件可能查库、可能计费。
    /// </remarks>
    private Evaluation Evaluate(
        RemoteAccessPolicy policy,
        IReadOnlyList<RemoteAccessBinding> bindings,
        string action,
        RemoteAccessResource resource,
        IReadOnlyDictionary<string, object?>? args)
    {
        RemoteAccessDecision? refusal = null;
        foreach (var binding in bindings)
        {
            if (!SameResource(binding.Resource, resource)) continue;
            if (!binding.Role.Actions.Contains(action, StringComparer.Ordinal)) continue;
            if (binding.Condition is null) return Evaluation.Allowed;

            RemoteAccessDecision decision;
            try
            {
                decision = binding.Condition(new RemoteAccessConditionRequest
                {
                    Action = action,
                    Resource = resource,
                    Args = args,
                });
            }
            catch (Exception error)
            {
                _report($"remote access: the {policy.PrincipalKind} policy failed to evaluate a condition for {action}", error);
                return Evaluation.Failed;
            }

            if (decision.IsAllow) return Evaluation.Allowed;

            // ⚠️ 只记**第一份**拒绝：后续绑定的拒绝理由不该覆盖它（上游 `refusal ??= decision`）。
            refusal ??= decision;
        }

        return Evaluation.Refused(refusal);
    }

    /// <summary>问策略要一个拒绝理由；它抛了就是策略失败。</summary>
    /// <param name="policy">策略。</param>
    /// <param name="request">原请求。</param>
    /// <returns>拒绝决定。</returns>
    private RemoteAccessDecision Explain(RemoteAccessPolicy policy, RemoteAccessRequest request)
    {
        if (policy.Explain is null) return RemoteAccessDecision.Deny(NoAllow);

        string? reason;
        try
        {
            reason = policy.Explain(request);
        }
        catch (Exception error)
        {
            _report($"remote access: the {policy.PrincipalKind} policy failed to explain a refusal of {request.Action}", error);
            return RemoteAccessDecision.Deny(PolicyFailed);
        }

        // ⚠️ 空理由按"没给"处理——一个空的拒绝理由对调用方毫无用处，不如给稳定词。
        return string.IsNullOrEmpty(reason) ? RemoteAccessDecision.Deny(NoAllow) : RemoteAccessDecision.Deny(reason);
    }

    /// <summary>两份资源是否同一份（kind 与 id 都相等）。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相同。</returns>
    private static bool SameResource(RemoteAccessResource left, RemoteAccessResource right) =>
        string.Equals(left.Kind, right.Kind, StringComparison.Ordinal)
        && string.Equals(left.Id, right.Id, StringComparison.Ordinal);

    /// <summary>一次评估的结局。</summary>
    private enum EvaluationKind
    {
        Allow,
        Refuse,
        Failed,
    }

    /// <summary>一次评估（上游 <c>Evaluation</c>）。</summary>
    /// <param name="Kind">结局。</param>
    /// <param name="Refusal">拒绝时第一份条件给出的决定；没有条件跑过时为 <see langword="null"/>。</param>
    private sealed record Evaluation(EvaluationKind Kind, RemoteAccessDecision? Refusal)
    {
        public static Evaluation Allowed { get; } = new(EvaluationKind.Allow, null);

        public static Evaluation Failed { get; } = new(EvaluationKind.Failed, null);

        public static Evaluation Refused(RemoteAccessDecision? refusal) => new(EvaluationKind.Refuse, refusal);
    }
}
