namespace Dsh.Session.TurnOutline;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Schema;

/// <summary><c>turnOutline</c> 的 JSON 读取小工具与键表。</summary>
internal static class TurnOutlineJson
{
    /// <summary>条目四格的键与声明序（上游条目对象字段序）。</summary>
    public static readonly string[] EntryKeys = ["turn", "seq", "prompt", "response"];

    /// <summary>状态两格的键与声明序（上游 <c>turnOutlineStateSchema</c>）。</summary>
    public static readonly string[] StateKeys = ["turns", "draft"];

    /// <summary>读一个非负整数值；小数、负数、非数字一律拒。</summary>
    /// <param name="node">待读的节点。</param>
    /// <param name="value">读出来的值；不合规时是 <c>0</c>。</param>
    /// <returns>是否通过。</returns>
    /// <remarks>
    /// <b>两种数字背书都认</b>：<see cref="JsonValue.Create(long)"/> 给 <see cref="long"/>，
    /// <see cref="JsonNode.Parse(string)"/> 给 <see cref="JsonElement"/> 背书的数字。
    /// 小数一律拒（上游 <c>.int()</c> 只收没有小数部分的数）。
    /// </remarks>
    public static bool TryReadNonNegativeInteger(JsonNode? node, out long value)
    {
        value = 0;
        if (node is not JsonValue json)
        {
            return false;
        }

        if (json.TryGetValue<long>(out var integer))
        {
            if (integer < 0)
            {
                return false;
            }

            value = integer;
            return true;
        }

        if (json.TryGetValue<double>(out var real))
        {
            if (double.IsNaN(real)
                || double.IsInfinity(real)
                || Math.Floor(real) != real
                || real < 0
                || real > long.MaxValue)
            {
                return false;
            }

            value = (long)real;
            return true;
        }

        if (json.TryGetValue<JsonElement>(out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt64(out var parsed)
            && parsed >= 0)
        {
            value = parsed;
            return true;
        }

        return false;
    }

    /// <summary>读一个字符串值；非字符串拒。</summary>
    /// <param name="node">待读的节点。</param>
    /// <param name="value">读出来的字符串；不合规时是空串。</param>
    /// <returns>是否通过。</returns>
    public static bool TryReadString(JsonNode? node, out string value)
    {
        value = string.Empty;
        if (node is JsonValue json)
        {
            if (json.TryGetValue<string>(out var text))
            {
                value = text;
                return true;
            }

            if (json.TryGetValue<JsonElement>(out var element)
                && element.ValueKind == JsonValueKind.String)
            {
                value = element.GetString() ?? string.Empty;
                return true;
            }
        }

        return false;
    }

    /// <summary>对象是否恰好带 <paramref name="keys"/> 这些键（不多不少）。</summary>
    /// <param name="record">对象。</param>
    /// <param name="keys">期望键集。</param>
    /// <returns>恰好匹配为 <see langword="true"/>。</returns>
    public static bool HasExactKeys(JsonObject record, string[] keys)
    {
        if (record.Count != keys.Length)
        {
            return false;
        }

        foreach (var key in keys)
        {
            if (!record.ContainsKey(key))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// <c>turnOutline</c> 的客户端视图校验器（上游 <c>turnOutlineEntriesSchema</c>，严格对象＋回合号严格递增）。
/// </summary>
/// <remarks>
/// <para>
/// <b>严格：条目少了字段、多出字段、超出预算或回合号不严格递增都是错。</b>
/// 视图离开宿主前是最后一道关口；上游 <c>superRefine</c> 的检查在这里与条目校验共用一趟扫描。
/// </para>
/// <para>
/// <b>归一化后返回一棵新的规范树。</b> 键序＝声明序、数字统一成 <see cref="long"/> 背书。
/// </para>
/// </remarks>
public sealed class TurnOutlineEntriesSchema : IConfigSchema
{
    /// <summary>唯一的实例（schema 无状态）。</summary>
    public static TurnOutlineEntriesSchema Instance { get; } = new();

    private TurnOutlineEntriesSchema()
    {
    }

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonArray array)
        {
            return Invalid("turnOutline view must be an array of turn outline entries");
        }

        var normalized = new JsonArray();
        long previous = -1;
        foreach (var item in array)
        {
            if (item is not JsonObject entry || !TurnOutlineJson.HasExactKeys(entry, TurnOutlineJson.EntryKeys))
            {
                return Invalid(
                    "turnOutline entries must be objects declaring exactly turn, seq, prompt and response");
            }

            if (!entry.TryGetPropertyValue("turn", out var turnNode)
                || !TurnOutlineJson.TryReadNonNegativeInteger(turnNode, out var turn))
            {
                return Invalid("turnOutline entry turn must be a non-negative integer");
            }

            if (!entry.TryGetPropertyValue("seq", out var seqNode)
                || !TurnOutlineJson.TryReadNonNegativeInteger(seqNode, out var seq))
            {
                return Invalid("turnOutline entry seq must be a non-negative integer");
            }

            if (!entry.TryGetPropertyValue("prompt", out var promptNode)
                || !TurnOutlineJson.TryReadString(promptNode, out var prompt))
            {
                return Invalid("turnOutline entry prompt must be a string");
            }

            if (prompt.Length > TurnOutlinePreview.PromptPreviewLimit)
            {
                return Invalid("turnOutline entry prompt must be at most 50 characters");
            }

            if (!entry.TryGetPropertyValue("response", out var responseNode)
                || !TurnOutlineJson.TryReadString(responseNode, out var response))
            {
                return Invalid("turnOutline entry response must be a string");
            }

            if (response.Length > TurnOutlinePreview.ResponsePreviewLimit)
            {
                return Invalid("turnOutline entry response must be at most 120 characters");
            }

            if (turn <= previous)
            {
                return Invalid("turn outline entries must be strictly increasing by turn");
            }

            previous = turn;
            JsonNode entryNode = new JsonObject
            {
                ["turn"] = JsonValue.Create(turn),
                ["seq"] = JsonValue.Create(seq),
                ["prompt"] = JsonValue.Create(prompt),
                ["response"] = JsonValue.Create(response),
            };
            normalized.Add(entryNode);
        }

        return ConfigValidationResult.Ok(normalized);
    }

    private static ConfigValidationResult Invalid(string message) =>
        ConfigValidationResult.Invalid(new ConfigIssue(message));
}

/// <summary>
/// <c>turnOutline</c> 的折叠状态校验器（上游 <c>turnOutlineStateSchema</c>，严格对象）。
/// </summary>
/// <remarks>
/// <b><c>turns</c> 与 <c>draft</c> 都不可缺席、不可多键。</b> <c>turns</c> 复用视图校验器的
/// 条目规则（含严格递增）；<c>draft</c> 是至多 120 个码元的字符串。归一化返回一棵新的规范树。
/// </remarks>
public sealed class TurnOutlineStateSchema : IConfigSchema
{
    /// <summary>唯一的实例（schema 无状态）。</summary>
    public static TurnOutlineStateSchema Instance { get; } = new();

    private TurnOutlineStateSchema()
    {
    }

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is not JsonObject state)
        {
            return Invalid("turnOutline state must be a JSON object");
        }

        if (!TurnOutlineJson.HasExactKeys(state, TurnOutlineJson.StateKeys))
        {
            return Invalid("turnOutline state must declare exactly turns and draft");
        }

        if (!state.TryGetPropertyValue("turns", out var turnsNode) || turnsNode is null)
        {
            return Invalid("turnOutline state turns must be an array");
        }

        var turns = TurnOutlineEntriesSchema.Instance.Validate(turnsNode);
        if (turns.Issues is { Count: > 0 } issues)
        {
            return ConfigValidationResult.Invalid(issues.ToArray());
        }

        if (!state.TryGetPropertyValue("draft", out var draftNode)
            || !TurnOutlineJson.TryReadString(draftNode, out var draft))
        {
            return Invalid("turnOutline state draft must be a string");
        }

        if (draft.Length > TurnOutlinePreview.ResponsePreviewLimit)
        {
            return Invalid("turnOutline state draft must be at most 120 characters");
        }

        return ConfigValidationResult.Ok(new JsonObject
        {
            ["turns"] = turns.Value as JsonNode,
            ["draft"] = JsonValue.Create(draft),
        });
    }

    private static ConfigValidationResult Invalid(string message) =>
        ConfigValidationResult.Invalid(new ConfigIssue(message));
}
