namespace Dsh.Infra;

/// <summary>标签页索引导航；与分段控件不同，这里没有禁用项，所有标签都可落点。</summary>
public static class TabStripNavigationRules
{
    /// <summary>
    /// 求导航落点索引；不能识别的键返回 null，表示事件不被消费。
    /// </summary>
    /// <param name="count">标签总数，必须大于 0。</param>
    /// <param name="from">当前标签索引。</param>
    /// <param name="key">按下的键。</param>
    public static int? NextIndex(int count, int from, string? key)
    {
        if (count <= 0) return null;
        return key switch
        {
            "ArrowLeft" => (from + count - 1) % count,
            "ArrowRight" => (from + 1) % count,
            "Home" => 0,
            "End" => count - 1,
            _ => null,
        };
    }

    /// <summary>只有四个导航键会被消费；Tab 与其他键交还宿主。</summary>
    public static bool Consumes(string? key) => NextIndex(1, 0, key) is not null;
}
