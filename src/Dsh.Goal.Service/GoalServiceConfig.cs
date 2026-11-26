namespace Dsh.Goal.Service;

using Dsh.Goal.Domain;
using Dsh.Schema;

/// <summary>goal 服务的部署配置（上游 <c>Config</c>）。</summary>
/// <param name="DefaultMaxGoalRounds">
/// 创建请求自带上限缺省时用的总回合预算；<see langword="null"/> 表示取上游默认 256。
/// </param>
/// <remarks>
/// <b>校验按 <see cref="double"/> 走，不按 <see cref="int"/>。</b> 上游
/// <c>defaultMaxGoalRounds ?? 256</c> 交给同一个 <c>resolveMaxGoalRounds</c>，于是
/// <c>-1</c>／<c>1.5</c>／<c>2^53</c> 都在**加载期**被拒（`C381`）。schema 只声明它是数字——
/// 值的合法性交给 <see cref="GoalValidation.ResolveDefaultMaxGoalRounds"/>，与请求自带上限
/// 走同一条判据，两处不会漂。
/// </remarks>
public sealed record GoalServiceConfig(double? DefaultMaxGoalRounds = null);

/// <summary><see cref="GoalServiceConfig"/> 的 schema 与解析入口（上游 <c>static Config</c>）。</summary>
public static class GoalServiceConfigSchema
{
    /// <summary>配置的 schema 声明（上游 <c>z.object({ defaultMaxGoalRounds: z.number().default(256) })</c>）。</summary>
    /// <remarks>
    /// <b>schema 缺省 256 就够，不在 schema 里判正性。</b> schemastery 的
    /// <c>z.number().default(256)</c> 也只给默认值、不判正负；把正性判断做进 schema 会与
    /// <see cref="GoalValidation.ResolveDefaultMaxGoalRounds"/> 变成两处，而"1.5 该不该拒"
    /// 这种判据只该有一个出处。
    /// </remarks>
    public static readonly SchemaNode Node = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
    {
        ["defaultMaxGoalRounds"] = SchemaNode.Number().Default(GoalValidation.DefaultMaxGoalRounds),
    });

    /// <summary>把内核已规范化的配置翻成 <see cref="GoalServiceConfig"/>。</summary>
    /// <param name="raw">原始或已规范化的配置。</param>
    /// <returns>配置记录。</returns>
    /// <exception cref="InvalidOperationException">schema 拒绝了它。</exception>
    public static GoalServiceConfig Parse(object? raw)
    {
        if (raw is null)
        {
            return new GoalServiceConfig();
        }

        var result = Node.Validate(raw);
        if (result.Issues is { Count: > 0 } issues)
        {
            throw new InvalidOperationException(
                "invalid goal config: " + string.Join("; ", issues.Select(static issue => issue.Message)));
        }

        if (result.Value is IReadOnlyDictionary<string, object?> record
            && record.TryGetValue("defaultMaxGoalRounds", out var value))
        {
            return new GoalServiceConfig(value switch
            {
                double real => real,
                int integer => integer,
                long wide => wide,
                null => null,
                _ => throw new InvalidOperationException("invalid goal config: defaultMaxGoalRounds must be a number"),
            });
        }

        return new GoalServiceConfig();
    }
}
