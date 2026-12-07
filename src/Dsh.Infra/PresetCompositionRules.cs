namespace Dsh.Infra;

using System.Text.Json.Nodes;

/// <summary>一行 composition 的有效启用状态。</summary>
public enum CompositionEnablement
{
    /// <summary>启用。</summary>
    Enabled,
    /// <summary>禁用。</summary>
    Disabled,
    /// <summary>需要挂载时才能决定。</summary>
    Conditional,
}

/// <summary>扁平化后的一个插件行。</summary>
public sealed record CompositionRow(
    string? EntryId,
    string ModuleName,
    CompositionEnablement Enabled,
    string? Condition = null);

/// <summary>声明清单的扁平化结果。</summary>
public sealed record CompositionResult(
    IReadOnlyList<CompositionRow> Rows,
    string? Broken = null);

/// <summary>agent-preset-registry 的声明清单校验与扁平化纯规则。</summary>
public static class PresetCompositionRules
{
    /// <summary>校验解析后的 entry list；返回第一条问题的诊断文本。</summary>
    public static string? EntryListProblem(JsonNode? rows, string at = "")
    {
        if (rows is not JsonArray array)
        {
            return at.Length == 0
                ? "the composition must be a top-level list of plugin rows"
                : $"group {at} must hold a list of plugin rows";
        }

        for (var index = 0; index < array.Count; index += 1)
        {
            var label = at.Length == 0 ? $"row {index + 1}" : $"{at} row {index + 1}";
            if (array[index] is not JsonObject row)
                return $"{label} is not a plugin row (expected a map with a \"name\")";
            if (row["name"] is not JsonValue { } name || name.GetValueKind() != System.Text.Json.JsonValueKind.String
                || name.GetValue<string>().Length == 0)
                return $"{label} names no plugin (a \"name\" string is required)";
            if (IsTrue(row["group"]))
            {
                var nested = EntryListProblem(row["config"], label);
                if (nested is not null) return nested;
            }
        }
        return null;
    }

    /// <summary>校验并扁平化声明清单；group 行本身不产出插件行。</summary>
    public static CompositionResult DefinitionComposition(JsonNode? rows, Func<string, JsonNode?> evaluateExpression)
    {
        ArgumentNullException.ThrowIfNull(evaluateExpression);
        var problem = EntryListProblem(rows);
        if (problem is not null) return new CompositionResult([], problem);

        var found = new List<CompositionRow>();
        Flatten((JsonArray)rows!, CompositionEnablement.Enabled, evaluateExpression, found);
        return new CompositionResult(found);
    }

    private static void Flatten(
        JsonArray rows,
        CompositionEnablement outer,
        Func<string, JsonNode?> evaluateExpression,
        List<CompositionRow> found)
    {
        foreach (var node in rows)
        {
            var row = (JsonObject)node!;
            var disabled = Combine(outer, DisabledContribution(row["disabled"], evaluateExpression));
            if (IsTrue(row["group"]))
            {
                Flatten((JsonArray)row["config"]!, disabled, evaluateExpression, found);
                continue;
            }

            var entryId = row["id"] is JsonValue { } id
                && id.GetValueKind() == System.Text.Json.JsonValueKind.String
                && id.GetValue<string>().Length > 0
                ? id.GetValue<string>()
                : null;
            var condition = JsExpression(row["disabled"]);
            found.Add(new CompositionRow(
                entryId,
                row["name"]!.GetValue<string>(),
                disabled switch
                {
                    CompositionEnablement.Disabled => CompositionEnablement.Disabled,
                    CompositionEnablement.Conditional => CompositionEnablement.Conditional,
                    _ => CompositionEnablement.Enabled,
                },
                condition));
        }
    }

    private static CompositionEnablement DisabledContribution(JsonNode? value, Func<string, JsonNode?> evaluateExpression)
    {
        var expression = JsExpression(value);
        if (expression is null) return JsTruthy(value) ? CompositionEnablement.Disabled : CompositionEnablement.Enabled;
        try
        {
            return JsTruthy(evaluateExpression(expression))
                ? CompositionEnablement.Disabled
                : CompositionEnablement.Enabled;
        }
        catch
        {
            return CompositionEnablement.Conditional;
        }
    }

    private static CompositionEnablement Combine(CompositionEnablement outer, CompositionEnablement own)
    {
        if (outer == CompositionEnablement.Disabled || own == CompositionEnablement.Disabled)
            return CompositionEnablement.Disabled;
        if (outer == CompositionEnablement.Conditional || own == CompositionEnablement.Conditional)
            return CompositionEnablement.Conditional;
        return CompositionEnablement.Enabled;
    }

    private static string? JsExpression(JsonNode? value) =>
        value is JsonObject { Count: 1 } obj
        && obj.TryGetPropertyValue("__jsExpr", out var expression)
        && expression is JsonValue { } node
        && node.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? node.GetValue<string>()
            : null;

    private static bool IsTrue(JsonNode? value) => JsTruthy(value);

    private static bool JsTruthy(JsonNode? value) => value switch
    {
        null => false,
        JsonValue node when node.GetValueKind() == System.Text.Json.JsonValueKind.False => false,
        JsonValue node when node.GetValueKind() == System.Text.Json.JsonValueKind.True => true,
        JsonValue node when node.GetValueKind() == System.Text.Json.JsonValueKind.String => node.GetValue<string>().Length > 0,
        JsonValue node when node.GetValueKind() == System.Text.Json.JsonValueKind.Number =>
            node.GetValue<decimal>() != 0,
        _ => true,
    };
}
