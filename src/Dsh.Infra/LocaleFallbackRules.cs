namespace Dsh.Infra;

/// <summary>一个可选语言及其下一跳回退语言。</summary>
public sealed record LocaleDefinition(string Id, string Label, string? Fallback);

/// <summary>locale 回退链、文本解析与新增语言校验；不依赖浏览器或插件容器。</summary>
public static class LocaleFallbackRules
{
    /// <summary>内置目录：zh 落到 en，en 是唯一终点。</summary>
    public static IReadOnlyDictionary<string, LocaleDefinition> BuiltIns() =>
        new Dictionary<string, LocaleDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            ["zh"] = new("zh", "中文", "en"),
            ["en"] = new("en", "English", null),
        };

    /// <summary>按注册顺序展开回退链，缺 en 时直接补上。</summary>
    public static IReadOnlyList<string> Chain(
        IReadOnlyDictionary<string, LocaleDefinition> catalog, string start)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        catalog.TryGetValue(start, out var current);
        while (current is not null && seen.Add(current.Id))
        {
            chain.Add(current.Id);
            current = current.Fallback is null
                ? null
                : catalog.TryGetValue(current.Fallback, out var next) ? next : null;
        }
        if (!seen.Contains("en")) chain.Add("en");
        return chain;
    }

    /// <summary>沿回退链从弱到强覆盖；空字符串也是一条合法翻译。</summary>
    public static string ResolveText(
        IReadOnlyDictionary<string, LocaleDefinition> catalog,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> dictionaries,
        string active, string ns, string key, string fallback)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(dictionaries);
        var resolved = fallback;
        if (!dictionaries.TryGetValue(ns, out var namespaceDict)) return resolved;
        var chain = Chain(catalog, active);
        for (var index = chain.Count - 1; index >= 0; index -= 1)
        {
            if (namespaceDict.TryGetValue($"{chain[index]}:{key}", out var text)) resolved = text;
        }
        return resolved;
    }

    /// <summary>显式偏好只在已注册时生效，否则回到浏览器推导值。</summary>
    public static string ResolveActive(
        IReadOnlyDictionary<string, LocaleDefinition> catalog, string? preference, string provisional)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (preference is null) return provisional;
        return catalog.TryGetValue(preference, out var registered) ? registered.Id : provisional;
    }

    /// <summary>校验语言包新增项，并返回规范化后的定义。</summary>
    public static LocaleDefinition ValidateAddition(
        IReadOnlyDictionary<string, LocaleDefinition> catalog, LocaleDefinition input)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(input);
        if (!LocaleBootstrapRules.IsValidId(input.Id))
            throw new InvalidDataException($"locale id \"{input.Id}\" is not a BCP 47-style tag");
        if (input.Label.Trim().Length == 0)
            throw new InvalidDataException("locale label must not be empty");
        if (!LocaleBootstrapRules.IsValidId(input.Fallback ?? string.Empty))
            throw new InvalidDataException($"locale fallback \"{input.Fallback}\" is not a BCP 47-style tag");
        if (catalog.ContainsKey(input.Id))
            throw new InvalidDataException($"locale \"{input.Id}\" is already registered");
        if (!catalog.TryGetValue(input.Fallback!, out var fallback))
            throw new InvalidDataException($"locale fallback \"{input.Fallback}\" is not registered");

        var candidate = new LocaleDefinition(input.Id, input.Label, fallback.Id);
        var next = new Dictionary<string, LocaleDefinition>(catalog, StringComparer.OrdinalIgnoreCase)
        {
            [candidate.Id] = candidate,
        };
        AssertReachesEnglish(next, candidate.Id);
        return candidate;
    }

    private static void AssertReachesEnglish(
        IReadOnlyDictionary<string, LocaleDefinition> catalog, string start)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var key = start;
        while (catalog.TryGetValue(key, out var current) && seen.Add(key))
        {
            if (string.Equals(key, "en", StringComparison.OrdinalIgnoreCase)) return;
            if (current.Fallback is null)
                throw new InvalidDataException("locale fallback chain does not reach \"en\"");
            key = current.Fallback;
        }
        throw new InvalidDataException($"locale fallback cycle includes \"{start}\"");
    }
}
