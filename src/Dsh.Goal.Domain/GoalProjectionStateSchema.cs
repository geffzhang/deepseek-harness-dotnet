namespace Dsh.Goal.Domain;

using System.Text.Json.Nodes;

using Dsh.Schema;

/// <summary>
/// goal 投影状态的 JSON 编解码（上游 <c>goalProjectionSchema</c>／<c>goalProjectionStateSchema</c>
/// 的「值形状」那一半：zod 在这边既是校验器也是类型，本仓把校验与解码分开）。
/// </summary>
/// <remarks>
/// <b>字段集合是精确相等的。</b> 与 <see cref="GoalChanges"/> 的持久变更一样，多一个键意味着
/// 写方与读方版本不一致；静默接受会让未知字段在回放→重写时丢字节。上游的
/// <c>goalProjectionStateSchema.strict()</c> 和它对 <c>seenGoalIds</c> 唯一性的
/// <c>refine</c>、对 current 的三条 <c>superRefine</c> 都在这里落。
/// </remarks>
public static class GoalProjectionStateCodec
{
    /// <summary>把检查点状态编码成 JSON 树。</summary>
    public static JsonObject ToJson(GoalProjectionState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        JsonNode? current = null;
        if (state.Current is { } projection)
        {
            current = new JsonObject
            {
                ["goal"] = GoalToJson(projection.Goal),
                ["roundsStarted"] = projection.RoundsStarted,
                ["createdAt"] = projection.CreatedAt,
                ["updatedAt"] = projection.UpdatedAt,
            };
        }

        var ids = new JsonArray();
        foreach (var id in state.SeenGoalIds)
        {
            // 走非泛型 Add(JsonNode?) 重载；Add<T>(string) 会触发 IL2026/IL3050（AOT 下泛型
            // JsonValue 创建要动态生成代码），仓库统一用 JsonValue.Create 显式造节点。
            // 必须显式转成 JsonNode?：否则重载决议挑 Add<T>(T)（T=JsonValue），同样触发 AOT 警告。
            ids.Add((JsonNode?)JsonValue.Create(id.Value));
        }

        return new JsonObject
        {
            ["current"] = current,
            ["seenGoalIds"] = ids,
            ["failure"] = state.Failure,
        };
    }

    /// <summary>把 JSON 树解码成检查点状态；格式错抛 <see cref="FormatException"/>。</summary>
    /// <remarks>调用方必须先过 <see cref="GoalProjectionStateSchema"/>；这里只做"已验形状"的读取。</remarks>
    public static GoalProjectionState FromJson(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is not JsonObject record)
        {
            throw new FormatException("goal projection state must be an object");
        }

        GoalProjection? current = null;
        if (record["current"] is JsonObject currentNode)
        {
            if (currentNode["goal"] is not JsonObject goalNode)
            {
                throw new FormatException("goal projection current must carry a goal");
            }

            current = new GoalProjection(
                GoalFromJson(goalNode),
                ReadInt(currentNode, "roundsStarted") ?? throw new FormatException("goal projection roundsStarted is missing"),
                ReadLong(currentNode, "createdAt"),
                ReadLong(currentNode, "updatedAt"));
        }

        var seen = new List<GoalId>();
        if (record["seenGoalIds"] is JsonArray ids)
        {
            foreach (var id in ids)
            {
                if (id is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0)
                {
                    seen.Add(new GoalId(text));
                }
                else
                {
                    throw new FormatException("goal projection seenGoalIds must be non-empty strings");
                }
            }
        }

        string? failure = null;
        if (record["failure"] is JsonValue failureValue
            && failureValue.TryGetValue<string>(out var failureText))
        {
            failure = failureText;
        }

        return new GoalProjectionState(current, seen, failure);
    }

    /// <summary>供 schema 与解码共用：把一个 goal JSON 对象读回 <see cref="GoalSnapshot"/>。</summary>
    internal static GoalSnapshot GoalFromJson(JsonObject goal)
    {
        var id = ReadString(goal, "id") ?? throw new FormatException("goal projection goal.id must be a non-empty string");
        var objective = ReadString(goal, "objective")
            ?? throw new FormatException("goal projection goal.objective must be a non-empty string");
        var phaseText = ReadString(goal, "phase")
            ?? throw new FormatException("goal projection goal.phase is invalid");
        var phase = ParsePhase(phaseText)
            ?? throw new FormatException("goal projection goal.phase is invalid");
        var revision = ReadInt(goal, "revision")
            ?? throw new FormatException("goal projection goal.revision must be a positive integer");
        var max = ReadInt(goal, "maxGoalRounds")
            ?? throw new FormatException("goal projection goal.maxGoalRounds must be a positive integer");

        GoalBlockReason? reason = null;
        if (goal["blockedReason"] is JsonObject reasonNode)
        {
            reason = new GoalBlockReason(
                ReadString(reasonNode, "code") ?? string.Empty,
                ReadString(reasonNode, "message") ?? string.Empty);
        }

        return new GoalSnapshot(new GoalId(id), revision, objective, phase, max, reason);
    }

    internal static JsonObject GoalToJson(GoalSnapshot goal)
    {
        var node = new JsonObject
        {
            ["id"] = goal.Id.Value,
            ["revision"] = goal.Revision,
            ["objective"] = goal.Objective,
            ["phase"] = PhaseText(goal.Phase),
            ["maxGoalRounds"] = goal.MaxGoalRounds,
        };
        if (goal.BlockedReason is { } reason)
        {
            node["blockedReason"] = new JsonObject
            {
                ["code"] = reason.Code,
                ["message"] = reason.Message,
            };
        }

        return node;
    }

    internal static GoalPhase? ParsePhase(string text) => text switch
    {
        "active" => GoalPhase.Active,
        "paused" => GoalPhase.Paused,
        "blocked" => GoalPhase.Blocked,
        "complete" => GoalPhase.Complete,
        _ => null,
    };

    internal static string PhaseText(GoalPhase phase) => phase switch
    {
        GoalPhase.Active => "active",
        GoalPhase.Paused => "paused",
        GoalPhase.Blocked => "blocked",
        GoalPhase.Complete => "complete",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "unknown goal phase"),
    };

    internal static string? ReadString(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : null;

    internal static int? ReadInt(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    internal static long? ReadLong(JsonObject node, string key)
    {
        if (node[key] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<long>(out var wide))
        {
            return wide;
        }

        return value.TryGetValue<int>(out var small) ? small : null;
    }
}

/// <summary>
/// goal 投影状态的严格校验（上游 <c>goalProjectionStateSchema</c> 的 <c>.strict()</c>
/// ＋ <c>refine</c> ＋ 三条 <c>superRefine</c>）。
/// </summary>
public sealed class GoalProjectionStateSchema : IConfigSchema
{
    public static GoalProjectionStateSchema Instance { get; } = new();

    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonObject record)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("goal projection state must be an object"));
        }

        if (HasExtraKeys(record, "current", "seenGoalIds", "failure"))
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("goal projection state has unknown fields"));
        }

        if (record["failure"] is not null
            && (record["failure"] is not JsonValue failureValue
                || !failureValue.TryGetValue<string>(out var failureText)
                || failureText.Length == 0))
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("goal projection failure must be a non-empty string or null"));
        }

        if (record["seenGoalIds"] is not JsonArray ids)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("goal projection seenGoalIds must be an array"));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (id is not JsonValue idValue || !idValue.TryGetValue<string>(out var text) || text.Length == 0)
            {
                return ConfigValidationResult.Invalid(new ConfigIssue("goal projection seen goal ids must be non-empty strings"));
            }

            if (!seen.Add(text))
            {
                return ConfigValidationResult.Invalid(new ConfigIssue("seen goal ids must be unique"));
            }
        }

        if (record["current"] is null or JsonObject)
        {
            if (record["current"] is JsonObject current)
            {
                var currentIssue = ValidateCurrent(current, seen);
                if (currentIssue is not null)
                {
                    return ConfigValidationResult.Invalid(currentIssue);
                }
            }

            return ConfigValidationResult.Ok(record.DeepClone());
        }

        return ConfigValidationResult.Invalid(new ConfigIssue("goal projection current must be an object or null"));
    }

    private static ConfigIssue? ValidateCurrent(JsonObject current, HashSet<string> seen)
    {
        if (HasExtraKeys(current, "createdAt", "goal", "roundsStarted", "updatedAt"))
        {
            return new ConfigIssue("goal projection current has unknown fields");
        }

        if (current["goal"] is not JsonObject goal)
        {
            return new ConfigIssue("goal projection current must carry a goal");
        }

        if (GoalProjectionStateCodec.ReadString(goal, "id") is not { } goalId)
        {
            return new ConfigIssue("goal projection goal.id must be a non-empty string");
        }

        if (GoalProjectionStateCodec.ReadInt(goal, "revision") is not > 0)
        {
            return new ConfigIssue("goal projection goal.revision must be a positive integer");
        }

        if (GoalProjectionStateCodec.ReadString(goal, "objective") is not { } objective)
        {
            return new ConfigIssue("goal projection goal.objective must be a non-empty string");
        }

        if (GoalProjectionStateCodec.ReadString(goal, "phase") is not { } phaseText
            || GoalProjectionStateCodec.ParsePhase(phaseText) is null)
        {
            return new ConfigIssue("goal projection goal.phase is invalid");
        }

        if (GoalProjectionStateCodec.ReadInt(goal, "maxGoalRounds") is not > 0)
        {
            return new ConfigIssue("goal projection goal.maxGoalRounds must be a positive integer");
        }

        if (current["roundsStarted"] is not JsonValue roundsValue
            || !roundsValue.TryGetValue<int>(out var rounds)
            || rounds < 0)
        {
            return new ConfigIssue("goal projection roundsStarted must be a non-negative integer");
        }

        if (current["createdAt"] is not JsonValue createdValue
            || !TryLong(createdValue, out var createdAt))
        {
            return new ConfigIssue("goal projection createdAt must be an integer");
        }

        if (current["updatedAt"] is not JsonValue updatedValue
            || !TryLong(updatedValue, out var updatedAt))
        {
            return new ConfigIssue("goal projection updatedAt must be an integer");
        }

        var maxRounds = GoalProjectionStateCodec.ReadInt(goal, "maxGoalRounds")!.Value;
        if (!seen.Contains(goalId))
        {
            return new ConfigIssue("current goal id must be retained among seen goal ids");
        }

        if (updatedAt < createdAt)
        {
            return new ConfigIssue("current goal update cannot precede its creation");
        }

        if (rounds > maxRounds)
        {
            return new ConfigIssue("current goal rounds cannot exceed its configured limit");
        }

        return null;
    }

    private static bool TryLong(JsonValue value, out long result)
    {
        if (value.TryGetValue<long>(out result))
        {
            return true;
        }

        if (value.TryGetValue<int>(out var small))
        {
            result = small;
            return true;
        }

        result = 0;
        return false;
    }

    private static bool HasExtraKeys(JsonObject node, params string[] expected) =>
        node.Count != expected.Length || expected.Any(key => !node.ContainsKey(key));

    /// <summary>供视图 schema 共用：校验一个 goal 投影值（复用状态层的同一套规则，杜绝漂移）。</summary>
    internal static ConfigValidationResult ValidateProjection(JsonNode? value)
    {
        if (value is null)
        {
            return ConfigValidationResult.Ok(null);
        }

        if (value is not JsonObject current)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("goal projection must be an object or null"));
        }

        // 视图里没有 seenGoalIds 这一半：把 goal 自己的 id 放进集合，让状态层那条
        // "current id 必须仍在 seen 里"对视图恒真——其余全部规则（字段集、phase、
        // 时间戳次序、回合预算）走的仍是同一个 ValidateCurrent，不会两处各写一遍。
        var goalId = current["goal"] is JsonObject goal
            ? GoalProjectionStateCodec.ReadString(goal, "id")
            : null;
        var seenOfOne = new HashSet<string>(StringComparer.Ordinal) { goalId ?? string.Empty };
        var issue = ValidateCurrent(current, seenOfOne);
        return issue is null
            ? ConfigValidationResult.Ok(current.DeepClone())
            : ConfigValidationResult.Invalid(issue);
    }
}

/// <summary>
/// goal 投影的客户端视图校验（上游 <c>goalProjectionSchema</c>）：只认当前投影或其缺席，
/// 不含 <c>seenGoalIds</c>／<c>failure</c> 这些宿主内部字段。
/// </summary>
public sealed class GoalProjectionViewSchema : IConfigSchema
{
    public static GoalProjectionViewSchema Instance { get; } = new();

    public ConfigValidationResult Validate(object? value) => value switch
    {
        null => ConfigValidationResult.Ok(null),
        JsonNode node => GoalProjectionStateSchema.ValidateProjection(node),
        _ => ConfigValidationResult.Invalid(new ConfigIssue("goal projection view must be an object or null")),
    };
}
