namespace Dsh.Infra;

/// <summary>分段控件里的一个选项；只保留导航需要的值与禁用位。</summary>
public sealed record SegmentedOption(string Value, bool Disabled = false);

/// <summary>导航键：四个方向键与 Home/End，与 WAI-ARIA tabs 一致。</summary>
public enum SegmentedWalkKey
{
    ArrowLeft,
    ArrowRight,
    ArrowUp,
    ArrowDown,
    Home,
    End,
}

/// <summary>
/// 从上游 SegmentedControl 剥出的纯导航规则：方向键按显示下标环绕，
/// 跳过禁用项；Home/End 跳到第一个/最后一个可用项。不含 React 与 DOM 焦点。
/// </summary>
public static class SegmentedNavigationRules
{
    /// <summary>只有这六个键会触发导航；其余键交给宿主。</summary>
    public static bool IsWalkKey(string? key) => key switch
    {
        "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown" or "Home" or "End" => true,
        _ => false,
    };

    /// <summary>
    /// 返回导航落点的显示下标；没有落点（全禁用或越界）时返回 null。
    /// </summary>
    /// <param name="options">按显示顺序排列的选项。</param>
    /// <param name="from">当前选中项的显示下标。</param>
    /// <param name="key">导航键。</param>
    public static int? WalkIndex(IReadOnlyList<SegmentedOption> options, int from, SegmentedWalkKey key)
    {
        if (options.Count == 0) return null;

        if (key == SegmentedWalkKey.Home)
        {
            for (var index = 0; index < options.Count; index += 1)
            {
                if (!options[index].Disabled) return index;
            }
            return null;
        }

        if (key == SegmentedWalkKey.End)
        {
            for (var index = options.Count - 1; index >= 0; index -= 1)
            {
                if (!options[index].Disabled) return index;
            }
            return null;
        }

        var step = key is SegmentedWalkKey.ArrowRight or SegmentedWalkKey.ArrowDown ? 1 : -1;
        var count = options.Count;
        for (var offset = 1; offset < count; offset += 1)
        {
            var candidate = ((from + step * offset) % count + count) % count;
            if (!options[candidate].Disabled) return candidate;
        }
        return null;
    }

    /// <summary>导航落点的值；无落点时返回 null。</summary>
    public static string? Walk(
        IReadOnlyList<SegmentedOption> options,
        int from,
        SegmentedWalkKey key)
    {
        var index = WalkIndex(options, from, key);
        return index is null ? null : options[index.Value].Value;
    }
}
