namespace Dsh.Infra;

using System.Collections;

/// <summary>settings 用户段的层级合并、路径编辑与异常值描述纯规则。</summary>
public static class SettingsEditRules
{
    /// <summary>只有 plain object 递归合并；数组和其它值整体替换下层。</summary>
    public static object? MergeLayers(object? under, object? over)
    {
        if (!IsPlainObject(under) || !IsPlainObject(over)) return over;
        var lower = (IDictionary<string, object?>)under!;
        var upper = (IDictionary<string, object?>)over!;
        var merged = new Dictionary<string, object?>(lower, StringComparer.Ordinal);
        foreach (var (key, value) in upper)
            merged[key] = merged.TryGetValue(key, out var existing) ? MergeLayers(existing, value) : value;
        return merged;
    }

    /// <summary>按路径改一个 detached 段；缺席中间节点用 schema default 补出。</summary>
    public static object? ApplyPathOp(object? section, SettingsPathOp op, SettingsEditSchemaNode schema)
    {
        ArgumentNullException.ThrowIfNull(op);
        ArgumentNullException.ThrowIfNull(schema);
        var result = Edit(section, op.Path, schema, op);
        if (!IsPlainObject(result))
            throw new InvalidOperationException("Config root must be a plain object");
        return result;
    }

    /// <summary>不可无损 JSON 表示的值的可读标签。</summary>
    public static string DescribeRejected(object? value) => value switch
    {
        null => "undefined",
        string => "a string",
        bool => "a boolean",
        IDictionary<string, object?> => "a non-plain object",
        _ => "a " + value.GetType().Name,
    };

    /// <summary>读 plain object 或数组的成员；own 排除继承成员。</summary>
    public static object? Member(object? node, string key, bool own = false)
    {
        if (node is IDictionary<string, object?> map)
            return map.TryGetValue(key, out var value) ? value : null;
        if (node is IList list && int.TryParse(key, out var index) && index >= 0 && index < list.Count)
            return list[index];
        return null;
    }

    /// <summary>plain object 判据：本仓写输入只有 string-keyed dictionary。</summary>
    public static bool IsPlainObject(object? value) => value is IDictionary<string, object?>;

    private static object? Edit(object? input, IReadOnlyList<string> path, SettingsEditSchemaNode? node, SettingsPathOp op)
    {
        if (path.Count == 0) return op is SettingsSetOp set ? set.Value : null;
        var head = path[0];
        var rest = path.Skip(1).ToArray();
        var value = input ?? node?.Default;

        if (value is IList list)
        {
            var validIndex = int.TryParse(head, out var index)
                && index >= 0
                && index <= list.Count
                && !(index == list.Count && (rest.Length > 0 || op is SettingsUnsetOp));
            if (!validIndex)
                throw new InvalidDataException($"Config array index \"{head}\" is out of range");
            var result = new ArrayList(list);
            if (rest.Length == 0 && op is SettingsUnsetOp) result.RemoveAt(index);
            else
            {
                var editedItem = Edit(index < list.Count ? list[index] : null, rest, node?.Inner, op);
                if (index == list.Count) result.Add(editedItem);
                else result[index] = editedItem;
            }
            return result;
        }

        var map = IsPlainObject(value)
            ? new Dictionary<string, object?>((IDictionary<string, object?>)value!, StringComparer.Ordinal)
            : new Dictionary<string, object?>(StringComparer.Ordinal);
        var childNode = node?.Dict is not null && node.Dict.TryGetValue(head, out var declared)
            ? declared
            : node?.Inner;
        var child = Edit(map.TryGetValue(head, out var existing) ? existing : null, rest, childNode, op);
        if (child is null) map.Remove(head);
        else map[head] = child;
        return map;
    }
}

/// <summary>settings 编辑 schema 的最小投影。</summary>
public sealed record SettingsEditSchemaNode(
    string Type = "object",
    object? Default = null,
    IReadOnlyDictionary<string, SettingsEditSchemaNode>? Dict = null,
    SettingsEditSchemaNode? Inner = null);

/// <summary>一条按路径的编辑。</summary>
public abstract record SettingsPathOp(IReadOnlyList<string> Path);

/// <summary>设置字段。</summary>
public sealed record SettingsSetOp(IReadOnlyList<string> FieldPath, object? Value) : SettingsPathOp(FieldPath);

/// <summary>删除字段。</summary>
public sealed record SettingsUnsetOp(IReadOnlyList<string> FieldPath) : SettingsPathOp(FieldPath);
