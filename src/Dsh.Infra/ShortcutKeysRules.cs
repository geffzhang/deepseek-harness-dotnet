namespace Dsh.Infra;

/// <summary>上游 variant 默认为 plain；tooltip 是可选的展示变体。</summary>
public enum ShortcutKeysVariant
{
    Plain,
    Tooltip,
}

/// <summary>精确的 "+" 键是分隔符 keycap，其余键是普通 keycap。</summary>
public enum ShortcutKeyKind
{
    Key,
    Separator,
}

/// <summary>ShortcutKeys 在给定 keys/variant/className 下的结构投影。</summary>
public sealed record ShortcutKeysPresentation(
    bool TooltipClass,
    bool JoinedClass,
    bool CustomClass,
    IReadOnlyList<ShortcutKeyKind> Kinds);

/// <summary>
/// ShortcutKeys 的纯规则：variant 默认、tooltip/joined 双门、keycap 分类、
/// 顺序与 caller className。不含 React、clsx、CSS 模块与 keycap 渲染。
/// </summary>
public static class ShortcutKeysRules
{
    /// <summary>只有 tooltip 变体加 tooltip class；plain 不加。</summary>
    public static bool UseTooltipClass(ShortcutKeysVariant variant) =>
        variant == ShortcutKeysVariant.Tooltip;

    /// <summary>分隔符只认精确的 "+"；"++" 或带空格的键都不是。</summary>
    public static bool HasPlus(IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return keys.Any(key => string.Equals(key, "+", StringComparison.Ordinal));
    }

    /// <summary>joined class 要求 tooltip 变体且存在 "+"；plain + "+" 不算。</summary>
    public static bool UseJoinedClass(ShortcutKeysVariant variant, IReadOnlyList<string> keys) =>
        UseTooltipClass(variant) && HasPlus(keys);

    /// <summary>clsx 会忽略 null/空串，但空格串是真值。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>精确 "+" 画 separator，其余键画普通 key。</summary>
    public static ShortcutKeyKind KeyKind(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key == "+" ? ShortcutKeyKind.Separator : ShortcutKeyKind.Key;
    }

    /// <summary>按输入顺序投影每个 keycap 的种类与 span 上的 class 门。</summary>
    public static ShortcutKeysPresentation Present(
        IReadOnlyList<string> keys,
        ShortcutKeysVariant variant = ShortcutKeysVariant.Plain,
        string? className = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return new ShortcutKeysPresentation(
            UseTooltipClass(variant),
            UseJoinedClass(variant, keys),
            UseCustomClass(className),
            keys.Select(KeyKind).ToArray());
    }
}
