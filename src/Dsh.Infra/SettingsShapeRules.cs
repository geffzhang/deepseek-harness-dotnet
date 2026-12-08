namespace Dsh.Infra;

using System.Collections;

/// <summary>settings 写入侧的 JSON 形状门禁：只允许能无损落盘的数据。</summary>
public static class SettingsShapeRules
{
    /// <summary>对象里 undefined 表示稀疏缺席；数组里 undefined 是错误。</summary>
    public static readonly object Undefined = new SettingsUndefined();

    /// <summary>校验并脱离复制一个写输入；共享但不成环的引用允许重复出现。</summary>
    public static Dictionary<string, object?> CloneJsonShaped(object? root)
    {
        if (!SettingsEditRules.IsPlainObject(root))
            throw new InvalidDataException("Config $ contains a non-plain root");

        var visiting = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return (Dictionary<string, object?>)Clone(root!, "$", visiting)!;
    }

    private static object? Clone(object? value, string path, HashSet<object> visiting)
    {
        if (ReferenceEquals(value, Undefined) || value is null or string or bool)
            return value;
        if (value is double number)
        {
            if (!double.IsFinite(number))
                throw new InvalidDataException($"Config {path} contains a non-finite number");
            return number;
        }
        if (value is int or long)
            return value;
        if (value is IList list)
        {
            Enter(list, path, visiting);
            var result = new ArrayList(list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (ReferenceEquals(item, Undefined))
                    throw new InvalidDataException($"Config {path}[{i}] contains undefined");
                result.Add(Clone(item, $"{path}[{i}]", visiting));
            }
            visiting.Remove(list);
            return result;
        }
        if (SettingsEditRules.IsPlainObject(value))
        {
            Enter(value, path, visiting);
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, entry) in (IDictionary<string, object?>)value)
            {
                if (ReferenceEquals(entry, Undefined)) continue;
                result[key] = Clone(entry, path + "." + key, visiting);
            }
            visiting.Remove(value);
            return result;
        }
        throw new InvalidDataException($"Config {path} contains {SettingsEditRules.DescribeRejected(value)}");
    }

    private static void Enter(object value, string path, HashSet<object> visiting)
    {
        if (!visiting.Add(value))
            throw new InvalidDataException($"Config {path} contains a circular reference");
    }

    private sealed class SettingsUndefined;
}
