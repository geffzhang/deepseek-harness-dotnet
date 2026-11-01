namespace Dsh.Session;

/// <summary>把一次 <c>approval/asked</c> 与它必然跟随的 <c>approval/decided</c> 配成一对的标识。</summary>
/// <remarks>
/// <para>
/// 上游给它打了名义类型（<c>Branded&lt;'ApprovalRequestId'&gt;</c>），本仓照 <see cref="SessionId"/>
/// 的写法手写一层：默认值取空串而不是 <see langword="null"/>，相等按序数比。
/// </para>
/// <para>
/// <b>它由服务侧发，一次 <c>request()</c> 一个。</b> 判据里那两条
/// （"每请求一个新 id"、"decided 的 id 与 asked 的相同"）都挂在这一点上——
/// 如果它退化成"工具调用 id 的别名"，两条判据会同时失去意义：同一个工具调用当然只有一个 id，
/// 而重试一次工具调用也不该把两对审计记成一对。
/// </para>
/// </remarks>
public readonly struct ApprovalRequestId : IEquatable<ApprovalRequestId>
{
    private readonly string? _value;

    /// <summary>构造一个审批请求标识。</summary>
    /// <param name="value">不透明的标识字符串。</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    public ApprovalRequestId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串。</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>是否为默认值。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <inheritdoc />
    public bool Equals(ApprovalRequestId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ApprovalRequestId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>相等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否相等。</returns>
    public static bool operator ==(ApprovalRequestId left, ApprovalRequestId right) => left.Equals(right);

    /// <summary>不等。</summary>
    /// <param name="left">左。</param>
    /// <param name="right">右。</param>
    /// <returns>是否不等。</returns>
    public static bool operator !=(ApprovalRequestId left, ApprovalRequestId right) => !left.Equals(right);
}

/// <summary>一次审批提问的封闭结局（上游 <c>ApprovalOutcome</c> 的四值字符串联合）。</summary>
/// <remarks>
/// <para>
/// <b>四值，而且调用方一律把 <see cref="Unavailable"/> 当"没有批准"。</b>
/// 上游把"要问的人不在"与"问了、被拒绝"分成两个值，是因为前者的正确处置是
/// **失败关闭**（fail closed），而不是"再问一次"或"当成拒绝去提示用户"。
/// </para>
/// <para>
/// 枚举而不是 <c>union</c>：四个值没有载荷、没有事例类型（§190／§194 那条判据）。
/// 落盘拼法是契约，只写一遍（<see cref="ApprovalOutcomes.ToWire"/> /
/// <see cref="ApprovalOutcomes.TryParse"/>）。
/// </para>
/// </remarks>
public enum ApprovalOutcome
{
    /// <summary>一次性放行：只对这一次请求有效。</summary>
    AllowedOnce,

    /// <summary>明确拒绝。</summary>
    Rejected,

    /// <summary>请求被撤回（信号被取消），或提问期间被取消。</summary>
    Cancelled,

    /// <summary>没有可用的应答者——调用方必须失败关闭。</summary>
    Unavailable,
}

/// <summary><see cref="ApprovalOutcome"/> 的落盘拼法与解析（上游 <c>OUTCOMES</c> 那一格的等价物）。</summary>
/// <remarks>
/// <b>解析是严格的。</b> 认不出的拼法抛而不是落回 <see cref="ApprovalOutcome.Unavailable"/>：
/// 落回默认值会把"日志里有第五种结局"静默改写成"当时没人应答"，
/// 而重放出来的会话看起来完全正常——这与 <see cref="SandboxModes.TryParse"/> 的理由同源。
/// </remarks>
public static class ApprovalOutcomes
{
    /// <summary>全部结局，顺序与上游一致（运行期归一化非词表返回值也用它）。</summary>
    public static readonly IReadOnlyList<ApprovalOutcome> All =
    [
        ApprovalOutcome.AllowedOnce,
        ApprovalOutcome.Rejected,
        ApprovalOutcome.Cancelled,
        ApprovalOutcome.Unavailable,
    ];

    /// <summary>取一个结局的落盘拼法。</summary>
    /// <param name="outcome">结局。</param>
    /// <returns><c>allowed-once</c> / <c>rejected</c> / <c>cancelled</c> / <c>unavailable</c>。</returns>
    /// <exception cref="ArgumentOutOfRangeException">结局不在 <see cref="All"/> 里。</exception>
    public static string ToWire(ApprovalOutcome outcome) => outcome switch
    {
        ApprovalOutcome.AllowedOnce => "allowed-once",
        ApprovalOutcome.Rejected => "rejected",
        ApprovalOutcome.Cancelled => "cancelled",
        ApprovalOutcome.Unavailable => "unavailable",
        _ => throw new ArgumentOutOfRangeException(
            nameof(outcome),
            outcome,
            "not an approval outcome: the wire spelling would be invented"),
    };

    /// <summary>把一个落盘拼法解析成结局。</summary>
    /// <param name="wire">落盘拼法。</param>
    /// <param name="outcome">解析结果。</param>
    /// <returns>认得则真。</returns>
    public static bool TryParse(string? wire, out ApprovalOutcome outcome)
    {
        switch (wire)
        {
            case "allowed-once":
                outcome = ApprovalOutcome.AllowedOnce;
                return true;

            case "rejected":
                outcome = ApprovalOutcome.Rejected;
                return true;

            case "cancelled":
                outcome = ApprovalOutcome.Cancelled;
                return true;

            case "unavailable":
                outcome = ApprovalOutcome.Unavailable;
                return true;

            default:
                outcome = default;
                return false;
        }
    }
}

/// <summary>一个会话的审批策略：问题**先**过这一层，再轮到任何交互式应答者。</summary>
/// <remarks>
/// <para>
/// <b><see cref="Never"/> 不是"默认拒绝"，而是"连问都不问"。</b> 上游把它写成
/// "不问任何人、确定性地判 <see cref="ApprovalOutcome.Rejected"/>"，因为
/// 无人值守场景（CI）里一次提问就是一次挂起——而挂起比拒绝难诊断得多。
/// </para>
/// <para>
/// <b>闸门必须在服务自己的请求路径上，不能做成一个监听器。</b> 监听器的顺序由注册顺序决定，
/// 一个 <c>prepend: true</c> 注册的应答者会排到闸门前面；只有"派发之前就在服务内部判掉"
/// 才能兑现"无论注册顺序如何都拒绝"这条承诺。上游为这件事写了两条判据，本仓都要有。
/// </para>
/// </remarks>
public enum ApprovalPolicy
{
    /// <summary>交给应答者链；一个都没有时失败关闭。</summary>
    Ask,

    /// <summary>不问任何人，每个提问都判拒绝。</summary>
    Never,
}

/// <summary><see cref="ApprovalPolicy"/> 的落盘拼法与解析（上游 <c>APPROVAL_POLICIES</c> 的等价物）。</summary>
/// <remarks>
/// <b>这条词表有第二个读者：拒绝文案。</b> 上游 <c>setApprovalPolicy</c> 在 append **之前**
/// 用同一份词表拒掉越界值，抛的是 <c>approval policy must be one of "ask" or "never"</c>——
/// 那句文案把词表又写了一遍，所以它只能由判据钉住（照 <c>C244</c> 的形状）。
/// </remarks>
public static class ApprovalPolicies
{
    /// <summary>全部策略，顺序与上游一致（选项公告用它）。</summary>
    public static readonly IReadOnlyList<ApprovalPolicy> All =
    [
        ApprovalPolicy.Ask,
        ApprovalPolicy.Never,
    ];

    /// <summary><c>approval/policy</c> 的 <c>source</c> 唯一合法值（上游 <c>source?: 'delegation'</c>）。</summary>
    public const string DelegationSource = "delegation";

    /// <summary>取一个策略的落盘拼法。</summary>
    /// <param name="policy">策略。</param>
    /// <returns><c>ask</c> / <c>never</c>。</returns>
    /// <exception cref="ArgumentOutOfRangeException">策略不在 <see cref="All"/> 里。</exception>
    public static string ToWire(ApprovalPolicy policy) => policy switch
    {
        ApprovalPolicy.Ask => "ask",
        ApprovalPolicy.Never => "never",
        _ => throw new ArgumentOutOfRangeException(
            nameof(policy),
            policy,
            "not an approval policy: the wire spelling would be invented"),
    };

    /// <summary>把一个落盘拼法解析成策略。</summary>
    /// <param name="wire">落盘拼法。</param>
    /// <param name="policy">解析结果。</param>
    /// <returns>认得则真。</returns>
    public static bool TryParse(string? wire, out ApprovalPolicy policy)
    {
        switch (wire)
        {
            case "ask":
                policy = ApprovalPolicy.Ask;
                return true;

            case "never":
                policy = ApprovalPolicy.Never;
                return true;

            default:
                policy = default;
                return false;
        }
    }
}
