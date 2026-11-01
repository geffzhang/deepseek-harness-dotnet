namespace Dsh.Approval;

using Dsh.Schema;
using Dsh.Session;

/// <summary>部署级的审批默认值（上游 <c>Config</c>）。</summary>
/// <param name="Policy">没有 <c>approval/policy</c> 覆盖的会话用的策略；缺省 <see cref="ApprovalPolicy.Ask"/>。</param>
/// <remarks>
/// <para>
/// <b>缺省是 <c>ask</c>。</b> 上游的读法是"没有应答者时失败关闭"——于是缺省 <c>ask</c>
/// 在无人值守场景里**不会**静默放行：它问不到人就判 <see cref="ApprovalOutcome.Unavailable"/>，
/// 而调用方必须把 <c>unavailable</c> 当成"没有批准"。反过来缺省 <c>never</c> 会让
/// "忘了配"变成"整台机器上所有需要审批的操作都自动拒绝"，那是一种更难察觉的故障。
/// </para>
/// </remarks>
public sealed record ApprovalConfig(ApprovalPolicy Policy)
{
    /// <summary>部署默认策略（上游 <c>policy</c> 的 <c>.default('ask')</c>）。</summary>
    public const ApprovalPolicy DefaultPolicy = ApprovalPolicy.Ask;

    /// <summary>一份"什么都没写"的配置。</summary>
    public static readonly ApprovalConfig Empty = new(DefaultPolicy);
}

/// <summary><see cref="ApprovalConfig"/> 的 schema 与解析入口（上游 <c>static Config</c>）。</summary>
/// <remarks>
/// <para>
/// <b>逐字对应上游那条 schemastery 链：</b><c>policy: z.union(['ask','never'] as const).default('ask')</c>。
/// 两个字面量是**成员**，与 <c>SANDBOX_MODES</c> 那一格同构：这个值同时是落盘拼法、
/// 选项公告与事件载荷的同一个词表，把它写进正则就等于写两遍。
/// </para>
/// <para>
/// <b>schema 与 <see cref="Parse"/> 各管一件事，不是双闸门。</b> 前者管"能不能加载"
/// （内核在 <c>Fiber.ResolveConfig</c> 里跑它，失败抛 <c>ValidationException</c>），
/// 后者管"加载之后是什么形状"；删任一处都有判据红。
/// </para>
/// </remarks>
public static class ApprovalConfigSchema
{
    /// <summary>配置的 schema 声明（上游 <c>ApprovalService.Config</c>）。</summary>
    public static readonly SchemaNode Node = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
    {
        ["policy"] = SchemaNode
            .Union(
                SchemaNode.Const(ApprovalPolicies.ToWire(ApprovalPolicy.Ask)),
                SchemaNode.Const(ApprovalPolicies.ToWire(ApprovalPolicy.Never)))
            .Default(ApprovalPolicies.ToWire(ApprovalConfig.DefaultPolicy)),
    });

    /// <summary>把内核已规范化的配置翻成 <see cref="ApprovalConfig"/>。</summary>
    /// <param name="raw">原始或已规范化的配置。</param>
    /// <returns>配置记录。</returns>
    /// <exception cref="InvalidOperationException">schema 拒绝了它，或词表里没有那个拼法。</exception>
    public static ApprovalConfig Parse(object? raw)
    {
        var result = Node.Validate(raw);
        if (result.Issues is { Count: > 0 } issues)
        {
            throw new InvalidOperationException($"invalid config: {issues[0].Message}");
        }

        var data = (IDictionary<string, object?>)result.Value!;
        var wire = data.TryGetValue("policy", out var value) ? value as string : null;
        if (!ApprovalPolicies.TryParse(wire, out var policy))
        {
            throw new InvalidOperationException($"invalid config: {wire ?? "policy"} is not an approval policy");
        }

        return new ApprovalConfig(policy);
    }
}
