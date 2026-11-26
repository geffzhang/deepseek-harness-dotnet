namespace Dsh.Goal.Domain;

/// <summary>
/// 持久 goal 变更的严格解码器（上游 <c>fold.ts</c> 的
/// <c>decodeGoalChange</c>／<c>decodeSnapshot</c>／<c>decodeRef</c>／<c>decodeBlockReason</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 无关的元数据返回 <see langword="null"/>，自称 goal 变更但格式错的必须抛。</b>
/// 上游原话：unrelated values return <c>undefined</c>; malformed goal changes fail replay loudly。
/// 把后者也变成 <see langword="null"/> 会让一份坏日志看起来"没有 goal"——
/// 用户丢失目标却没有任何错误。
/// </para>
/// <para>
/// <b>⚠️ 字段集合是精确相等的，不是"至少要有"。</b> 每个解码点都校验
/// <c>Object.keys(value).sort().join(',')</c> 的完全相等。
/// 上游把持久格式当协议：多一个字段意味着写方与读方版本不一致，静默接受会让
/// 未知字段在回放→重写时丢字节。
/// </para>
/// <para>
/// <b>⚠️ <c>blockedReason.message</c> 必须是已归一的非空白文本。</b>
/// 上游要求 <c>message === message.trim()</c> 且非空——这是"呈现给人的解释"的规范形状，
/// 前后空白在写入那一刻就该被拒，而不是留给读侧去猜。
/// </para>
/// </remarks>
public static class GoalChanges
{
    /// <summary>持久格式版本（上游 <c>GOAL_CHANGE_VERSION</c>）。</summary>
    public const int ChangeVersion = 1;

    private static readonly HashSet<string> SnapshotOperations = new(StringComparer.Ordinal)
    {
        "create", "edit", "pause", "resume", "complete", "block",
    };

    /// <summary>
    /// 把一段来源变更数据解成 <see cref="GoalChange"/>；无关数据返回 <see langword="null"/>。
    /// </summary>
    /// <param name="value">候选数据（通常是会话事件的 <c>data</c>）。</param>
    /// <returns>校验后的变更，或 <see langword="null"/>（别的事件种类）。</returns>
    /// <exception cref="FormatException">自称 goal 变更但字段、版本、类型或取值不合法。</exception>
    public static GoalChange? Decode(object? value)
    {
        if (value is not IReadOnlyDictionary<string, object?> record
            || !record.TryGetValue("kind", out var kind)
            || !string.Equals(kind as string, "goal/change", StringComparison.Ordinal))
        {
            return null;
        }

        if (!TryInteger(record, "version", out var version) || version != ChangeVersion)
        {
            throw new FormatException($"unsupported goal change version {Describe(record, "version")}");
        }

        if (record.TryGetValue("operation", out var operation)
            && string.Equals(operation as string, "clear", StringComparison.Ordinal))
        {
            RequireKeys(record, "cleared", "clearedAt", "kind", "operation", "version");
            var cleared = DecodeRef(record["cleared"]);
            var clearedAt = NonNegativeLong(record["clearedAt"], "clearedAt");
            return new GoalChange.Clear(new GoalClearChange(cleared, clearedAt));
        }

        if (record["operation"] is not string op || !SnapshotOperations.Contains(op))
        {
            throw new FormatException("goal change operation is invalid");
        }

        RequireKeys(record, "createdAt", "goal", "kind", "operation", "roundsStarted", "updatedAt", "version");
        var createdAt = NonNegativeLong(record["createdAt"], "createdAt");
        var updatedAt = NonNegativeLong(record["updatedAt"], "updatedAt");
        if (updatedAt < createdAt)
        {
            throw new FormatException("goal change updatedAt cannot precede createdAt");
        }

        var snapshot = DecodeSnapshot(record["goal"]);
        var rounds = NonNegativeInteger(record["roundsStarted"], "roundsStarted");
        return new GoalChange.Snapshot(new GoalSnapshotChange(op, snapshot, rounds, createdAt, updatedAt));
    }

    /// <summary>解码 <c>goal</c> 快照：字段名集合随 phase 而变（blocked 才带 blockedReason）。</summary>
    private static GoalSnapshot DecodeSnapshot(object? value)
    {
        if (value is not IReadOnlyDictionary<string, object?> record)
        {
            throw new FormatException("goal change goal must be a record");
        }

        if (record["phase"] is not string phaseText
            || ParsePhase(phaseText) is not { } phase)
        {
            throw new FormatException("goal change goal.phase is invalid");
        }

        var expected = phase == GoalPhase.Blocked
            ? new[] { "blockedReason", "id", "maxGoalRounds", "objective", "phase", "revision" }
            : new[] { "id", "maxGoalRounds", "objective", "phase", "revision" };
        RequireKeys(record, expected);

        if (record["id"] is not string id || id.Length == 0)
        {
            throw new FormatException("goal change goal.id must be a non-empty string");
        }

        if (record["objective"] is not string objective
            || objective.Trim().Length == 0
            || !string.Equals(objective, objective.Trim(), StringComparison.Ordinal))
        {
            throw new FormatException("goal change goal.objective must be non-empty and normalized");
        }

        var reason = phase == GoalPhase.Blocked
            ? DecodeBlockReason(record["blockedReason"])
            : null;

        return new GoalSnapshot(
            new GoalId(id),
            PositiveInteger(record["revision"], "goal.revision"),
            objective,
            phase,
            PositiveInteger(record["maxGoalRounds"], "goal.maxGoalRounds"),
            reason);
    }

    /// <summary>
    /// 上游 phase 是小写短字符串（<c>'active'</c> 等），不是 C# 枚举名 —— 显式映射，
    /// 不靠 <c>Enum.TryParse</c> 的大小写规则（那会把 C# 名字的形状当成线上协议）。
    /// </summary>
    private static GoalPhase? ParsePhase(string text) => text switch
    {
        "active" => GoalPhase.Active,
        "paused" => GoalPhase.Paused,
        "blocked" => GoalPhase.Blocked,
        "complete" => GoalPhase.Complete,
        _ => null,
    };

    /// <summary>解码 clear 墓碑的 ref：必须恰有 id/revision 两个字段。</summary>
    private static GoalRef DecodeRef(object? value)
    {
        if (value is not IReadOnlyDictionary<string, object?> record)
        {
            throw new FormatException("goal clear tombstone must have exactly id and revision fields");
        }

        RequireKeys(record, "id", "revision");
        if (record["id"] is not string id || id.Length == 0)
        {
            throw new FormatException("goal clear tombstone id must be a non-empty string");
        }

        return new GoalRef(new GoalId(id), PositiveInteger(record["revision"], "cleared.revision"));
    }

    /// <summary>解码 blocker 解释：code 小写短横线、message 非空且已归一。</summary>
    private static GoalBlockReason DecodeBlockReason(object? value)
    {
        if (value is not IReadOnlyDictionary<string, object?> record)
        {
            throw new FormatException("goal change goal.blockedReason must have exactly code and message fields");
        }

        RequireKeys(record, "code", "message");
        if (record["code"] is not string code || !IsLowerKebab(code))
        {
            throw new FormatException("goal change goal.blockedReason.code must be lower-kebab-case");
        }

        if (record["message"] is not string message
            || message.Trim().Length == 0
            || !string.Equals(message, message.Trim(), StringComparison.Ordinal))
        {
            throw new FormatException("goal change goal.blockedReason.message must be non-empty and normalized");
        }

        return new GoalBlockReason(code, message);
    }

    /// <summary>小写短横线分类：<c>a</c>／<c>a-b1</c> 合法，<c>A-b</c>／<c>-a</c>／<c>a--b</c> 不合法。</summary>
    private static bool IsLowerKebab(string value)
    {
        if (value.Length == 0 || value[0] is < 'a' or > 'z')
        {
            return false;
        }

        var segmentStart = false;
        foreach (var character in value)
        {
            if (character == '-')
            {
                if (segmentStart) return false;
                segmentStart = true;
            }
            else if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                segmentStart = false;
            }
            else
            {
                return false;
            }
        }

        return !segmentStart;
    }

    /// <summary>字段名集合**精确相等**（多一个字段就拒）。</summary>
    private static void RequireKeys(IReadOnlyDictionary<string, object?> record, params string[] expected)
    {
        if (record.Count != expected.Length || expected.Any(key => !record.ContainsKey(key)))
        {
            throw new FormatException($"fields must be exactly {string.Join(",", expected.OrderBy(static key => key, StringComparer.Ordinal))}");
        }
    }

    private static int PositiveInteger(object? value, string field)
    {
        if (value is not int number || number < 1)
        {
            throw new FormatException($"goal change {field} must be a positive safe integer");
        }

        return number;
    }

    /// <summary>非负安全整数（时间戳用）：接受 <see cref="int"/> 与 <see cref="long"/>。</summary>
    private static long NonNegativeLong(object? value, string field)
    {
        switch (value)
        {
            case int small when small >= 0:
                return small;
            case long wide when wide >= 0 && wide <= 9007199254740991L:
                return wide;
            default:
                throw new FormatException($"goal change {field} must be a non-negative safe integer");
        }
    }

    private static int NonNegativeInteger(object? value, string field)
    {
        if (value is not int number || number < 0)
        {
            throw new FormatException($"goal change {field} must be a non-negative safe integer");
        }

        return number;
    }

    private static bool TryInteger(
        IReadOnlyDictionary<string, object?> record, string key, out int value)
    {
        if (record.TryGetValue(key, out var raw) && raw is int number)
        {
            value = number;
            return true;
        }

        value = 0;
        return false;
    }

    private static string Describe(IReadOnlyDictionary<string, object?> record, string key) =>
        record.TryGetValue(key, out var raw) ? raw?.ToString() ?? "null" : "undefined";
}
