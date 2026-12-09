namespace Dsh.Infra;

/// <summary>外部指针关闭判定；宿主负责事件监听与元素树，这里只做包含关系。</summary>
public static class OutsidePointerRules
{
    /// <summary>
    /// 浮层打开时，指针落在 root 与 portal 之外才关闭。
    /// 集合表示「元素自身及其后代」；target 为 null 代表事件目标不是节点。
    /// </summary>
    public static bool ShouldClose(
        bool open,
        string? target,
        IReadOnlySet<string> rootMembers,
        IReadOnlySet<string>? portalMembers = null)
    {
        ArgumentNullException.ThrowIfNull(rootMembers);
        if (!open || target is null) return false;
        var inRoot = rootMembers.Contains(target);
        var inPortal = portalMembers?.Contains(target) == true;  // 变异 M803
        return !inRoot && !inPortal;
    }
}
