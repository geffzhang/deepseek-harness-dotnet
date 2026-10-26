namespace Dsh.Config;

using System.Globalization;

using Dsh.Loader;

/// <summary>
/// 配置文件里的数据与 <see cref="EntryOptions"/> 之间的转换。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层是"名字的边界"，也是唯一该认识配置文件长相的地方。</b>
/// 上游 <c>EntryOptions</c> 是 TypeScript 的结构化类型，配置文件里那段数组
/// 直接就能当它用（键名对得上即可），中间没有转换。C# 没有这回事：
/// <c>EntryOptions</c> 是 record，字典形状对得上不算数。于是这里显式写出映射，
/// 一处例外也不留——两个地方各自猜一遍键名，迟早对不上，而且对不上时不报错。
/// </para>
/// <para>
/// <b>认不出的键直接报错，不静默丢弃（<c>C061</c>）。</b> 上游会保留它们
/// （对象上多一个字段，写回时也带回去）；本仓 <see cref="EntryOptions"/> 字段固定，
/// 丢掉是最省事的选择，也是最坏的选择：用户写了一个本仓不认识的键，
/// 读进来没了、写回也没了，而全程没有一个提示。报错至少当场说得出是哪个键。
/// </para>
/// <para>
/// <b>写回的键序由 <see cref="EntryOptions.ToOrderedPairs"/> 决定，不在这里排。</b>
/// 那是"配置文件可读性契约"的所在地（<c>C046</c>：id、name、其余字母序、config 最后），
/// 在这里再排一遍等于有两份契约。
/// </para>
/// </remarks>
public static class EntryDocument
{
    private const string IdKey = "id";
    private const string NameKey = "name";
    private const string ConfigKey = "config";
    private const string GroupKey = "group";
    private const string DisabledKey = "disabled";
    private const string InjectKey = "inject";
    private const string IsolateKey = "isolate";
    private const string InterceptKey = "intercept";

    /// <summary>把配置文件数据读成配置行。</summary>
    /// <param name="data">顶层数据（必须是数组）。</param>
    /// <returns>配置行。</returns>
    /// <exception cref="FormatException">形状不对、或者出现了本仓不认识的键。</exception>
    /// <remarks>
    /// <b>顶层必须是数组。</b> 上游的检查只到这一层（"config file must be a top-level array
    /// of entries"），元素形状留给后面的加载去炸。本仓把元素也一起验了：
    /// 一个元素不是映射时，等到加载阶段只会得到"插件名是空的"这类间接错误，
    /// 而这种错误最难从日志反推到"文件里第 3 项写错了"。
    /// </remarks>
    public static IReadOnlyList<EntryOptions> Parse(object? data)
    {
        if (data is null)
        {
            // 上游：空文档 → undefined → 非数组 → 抛。这条错误信息是给
            // "编辑器把文件截断成空了"那类情形用的，必须说得出来。
            throw new FormatException("config file must be a top-level array of entries");
        }

        if (data is not IReadOnlyList<object?> rows)
        {
            throw new FormatException("config file must be a top-level array of entries");
        }

        return ParseRows(rows, prefix: null);
    }

    /// <summary>把一段行数据读成行；<paramref name="prefix"/> 只在组里非空，用来写"第几点几点"。</summary>
    private static List<EntryOptions> ParseRows(IReadOnlyList<object?> rows, string? prefix)
    {
        var result = new List<EntryOptions>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            var path = prefix is null
                ? (index + 1).ToString(CultureInfo.InvariantCulture)
                : $"{prefix}.{(index + 1).ToString(CultureInfo.InvariantCulture)}";
            result.Add(ParseRow(rows[index], path));
        }

        return result;
    }

    /// <summary>把配置行写成配置文件数据。</summary>
    /// <param name="rows">配置行。</param>
    /// <returns>可以直接交给 YAML/JSON 序列化的数据。</returns>
    public static object? Format(IReadOnlyList<EntryOptions> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var list = new List<object?>(rows.Count);
        foreach (var row in rows)
        {
            list.Add(FormatRow(row));
        }

        return list;
    }

    private static EntryOptions ParseRow(object? item, string path)
    {
        if (item is not IReadOnlyDictionary<string, object?> map)
        {
            throw new FormatException($"config entry {path} must be a mapping (a loader entry)");
        }

        var id = OptionalString(map, IdKey);
        var name = OptionalString(map, NameKey) ?? string.Empty;

        // **组的判定必须在解析 config 之前**：config 那段要不要当成"子行数组"完全取决于
        // `group` 是不是 true。放在后面读（初版就是）会让 config 分支引到一个还没声明的值。
        var group = OptionalBool(map, GroupKey);

        object? config = null;
        if (map.TryGetValue(ConfigKey, out var rawConfig))
        {
            // **组里的子行必须读成行。** 上游的 `EntryOptions` 是结构化类型，文件里那段数组
            // 原样就能当"子行数组"用；本仓的 `EntryOptions` 是名义类型，不转换就只是一堆字典——
            // 而 `EntryPatcher` 下钻成组只认 `IList<EntryOptions>`，于是**按 id 打子行会静默不命中**。
            // 这条与上面"认不出的键直接报错"同源：不转换就等于两个地方各自猜一遍。
            // 只对声明成组的行做：普通插件的 config 里也常有对象数组，那些不是行。
            config = group == true && rawConfig is IReadOnlyList<object?> children
                ? ParseRows(children, path)
                : rawConfig;
        }

        var (disabled, disabledExpression) = ParseDisabled(map);
        var inject = OptionalMap(map, InjectKey);
        var isolate = OptionalMap(map, IsolateKey);
        var intercept = OptionalMap(map, InterceptKey);

        foreach (var key in map.Keys)
        {
            if (key is not (IdKey or NameKey or ConfigKey or GroupKey or DisabledKey
                or InjectKey or IsolateKey or InterceptKey))
            {
                throw new FormatException($"config entry {path} has an unknown key '{key}'");
            }
        }

        return new EntryOptions
        {
            Id = id,
            Name = name,
            Config = config,
            Group = group,
            Disabled = disabled,
            DisabledExpression = disabledExpression,
            Inject = inject,
            Isolate = isolate,
            Intercept = intercept,
        };
    }

    private static object? FormatRow(EntryOptions row)
    {
        var pairs = row.ToOrderedPairs();
        var map = new Dictionary<string, object?>(pairs.Count, StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            // **组的子行必须递归成行**。上游的 `yaml.dump` 直接把普通对象序列化下去，
            // 于是"一行的 config 是另一批行"这件事在 JS 里不需要显式处理；C# 里
            // `EntryOptions` 是 record，序列化器不认识它，会退化成 `ToString()`——
            // 写进文件的是 `EntryOptions { Id = child, ... }` 这种垃圾，而下一次读回直接失败。
            // 这条漏了整整一版：`ConfigDump` 一接上就露出来（§138），修在这里而不是在 dump 里。
            map[key] = key == ConfigKey ? FormatConfig(value) : value;
        }

        return map;

        static object? FormatConfig(object? config) => config switch
        {
            IReadOnlyList<EntryOptions> children => Format(children),
            _ => config,
        };
    }

    internal static string? OptionalString(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value)
            ? value switch
            {
                null => null,
                string text => text,
                _ => throw new FormatException($"config entry key '{key}' must be a string"),
            }
            : null;

    internal static bool? OptionalBool(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value)
            ? value switch
            {
                null => null,
                bool flag => flag,
                _ => throw new FormatException($"config entry key '{key}' must be a boolean"),
            }
            : null;

    internal static IReadOnlyDictionary<string, object?>? OptionalMap(
        IReadOnlyDictionary<string, object?> map,
        string key) =>
        map.TryGetValue(key, out var value)
            ? value switch
            {
                null => null,
                IReadOnlyDictionary<string, object?> nested => nested,
                _ => throw new FormatException($"config entry key '{key}' must be a mapping"),
            }
            : null;

    internal static (bool? Value, string? Expression) ParseDisabled(IReadOnlyDictionary<string, object?> map)
    {
        if (!map.TryGetValue(DisabledKey, out var value))
        {
            return (null, null);
        }

        return value switch
        {
            null => (null, null),
            bool flag => (flag, null),
            // 上游把表达式塞在 `disabled` 键里，运行时是 `{__jsExpr: "..."}`。
            // 本仓拆成两个字段，让"这是表达式"在类型上看得见（EntryOptions 的注释有详述）。
            JsExpression expression => (null, expression.Source),
            _ => throw new FormatException($"config entry key '{DisabledKey}' must be a boolean or a !!js expression"),
        };
    }
}
