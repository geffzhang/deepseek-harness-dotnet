namespace Dsh.Goal.Domain;

using System.Text.RegularExpressions;

/// <summary>
/// goal 域的调用方输入校验（上游 <c>index.ts</c> 的
/// <c>resolveMaxGoalRounds</c>／<c>resolveObjective</c>／<c>resolveCreateGoal</c>／
/// <c>resolveBlockReason</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这些函数是域边界，不是持久化解码。</b> 持久侧 <see cref="GoalChanges"/> 要求值已经是
/// 规范形状（<c>message === message.trim()</c>），而边界侧负责把调用方给的空白<em>归一</em>：
/// <c>objective</c> 与 <c>blockReason.message</c> 都在返回前 <c>trim()</c>。把两边搞反会让
/// 正常调用被拒，或者让未归一的值写进日志再被回放拒掉。
/// </para>
/// <para>
/// <b>⚠️ 容量参数是 <see cref="double"/> 不是 <see cref="int"/>。</b>
/// 上游判据钉了 <c>1.5</c> 与 <c>Number.MAX_SAFE_INTEGER + 1</c> 都必须被拒；
/// 若签名收窄成 <see cref="int"/>，这两个值在到达函数之前就被调用方/编译器处理掉，
/// 判据无从表达（与 <c>C263</c> 同族）。函数内部自己做「正的安全整数」判定。
/// </para>
/// </remarks>
public static class GoalValidation
{
    /// <summary>上游 <c>Config.defaultMaxGoalRounds</c> 的 schemastery 默认值。</summary>
    public const int DefaultMaxGoalRounds = 256;

    /// <summary>
    /// 下游持久快照用 <see cref="int"/> 承载回合上限——超过这个数无法表示。
    /// 本仓用它充当上游 <c>Number.isSafeInteger</c> 的上界：<c>int.MaxValue</c> 远小于
    /// <c>2^53-1</c>，所以「正的安全整数」里可表示的那一半被这一个上界完整覆盖，
    /// 不会出现两层重叠保护导致某条判据无法单独变异（§582）。差值已记账。
    /// </summary>
    private const int MaxRepresentableRounds = int.MaxValue;

    /// <summary>上游 blocker code 的 lower-kebab-case（全串锚定，<c>\A…\z</c>）。</summary>
    private static readonly Regex LowerKebab = new(
        @"\A[a-z][a-z0-9]*(?:-[a-z0-9]+)*\z",
        RegexOptions.CultureInvariant);

    /// <summary>校验调用方给的回合上限；返回可直接写入 <see cref="GoalSnapshot"/> 的值。</summary>
    /// <param name="value">调用方或部署配置里的数值。</param>
    /// <returns>正的、可表示的整数回合上限。</returns>
    /// <exception cref="GoalError">不是正的安全整数，或超出持久快照的表示范围。</exception>
    public static int ResolveMaxGoalRounds(double value)
    {
        if (value < 1 || value > MaxRepresentableRounds || Math.Floor(value) != value)
        {
            throw new GoalError(
                "maxGoalRounds must be a positive safe integer",
                GoalErrorCodes.InvalidMaxRounds);
        }

        return (int)value;
    }

    /// <summary>解析部署配置里的默认回合上限；缺省时用上游默认 256。</summary>
    /// <exception cref="GoalError">配置值不是正的安全整数。</exception>
    public static int ResolveDefaultMaxGoalRounds(double? configured) =>
        ResolveMaxGoalRounds(configured ?? DefaultMaxGoalRounds);

    /// <summary>校验并归一目标文案。</summary>
    /// <param name="value">调用方给的任意值（上游先判 <c>typeof !== 'string'</c>）。</param>
    /// <returns>去掉首尾空白的非空文案。</returns>
    /// <exception cref="GoalError">不是字符串，或去空白后为空。</exception>
    public static string ResolveObjective(object? value)
    {
        if (value is not string text || text.Trim().Length == 0)
        {
            throw new GoalError(
                "goal objective must be a non-empty string",
                GoalErrorCodes.InvalidObjective);
        }

        return text.Trim();
    }

    /// <summary>把一次创建请求的所有部署默认值坐实并校验（上游 <c>resolveCreateGoal</c>）。</summary>
    /// <param name="objective">调用方给的目标文案。</param>
    /// <param name="maxGoalRounds">请求自带的上限；缺省时取 <paramref name="defaultMaxGoalRounds"/>。</param>
    /// <param name="defaultMaxGoalRounds">已校验过的部署默认值。</param>
    /// <exception cref="GoalError">文案或上限不合法。</exception>
    public static ResolvedCreateGoal ResolveCreateGoal(
        object? objective,
        double? maxGoalRounds,
        double defaultMaxGoalRounds) => new(
            ResolveObjective(objective),
            ResolveMaxGoalRounds(maxGoalRounds ?? defaultMaxGoalRounds));

    /// <summary>校验并归一一条策略自有的阻断理由。</summary>
    /// <param name="reason">调用方给的任意值（上游 <c>unknown</c>）。</param>
    /// <returns>code 已验形状、message 已去首尾空白的理由。</returns>
    /// <exception cref="GoalError">形状、code 或 message 不合法。</exception>
    public static GoalBlockReason ResolveBlockReason(object? reason)
    {
        var record = reason as IReadOnlyDictionary<string, object?>;
        var code = record?.TryGetValue("code", out var rawCode) is true ? rawCode : null;
        var message = record?.TryGetValue("message", out var rawMessage) is true ? rawMessage : null;

        if (code is not string codeText
            || !LowerKebab.IsMatch(codeText)
            || message is not string messageText
            || messageText.Trim().Length == 0)
        {
            throw new GoalError(
                "goal block reason requires a lower-kebab-case code and a non-empty message",
                GoalErrorCodes.InvalidBlockReason);
        }

        return new GoalBlockReason(codeText, messageText.Trim());
    }
}

/// <summary>部署默认值已坐实、可以直接用来创建目标的一次请求。</summary>
/// <param name="Objective">已归一的非空文案。</param>
/// <param name="MaxGoalRounds">已校验的回合上限。</param>
public sealed record ResolvedCreateGoal(string Objective, int MaxGoalRounds);
