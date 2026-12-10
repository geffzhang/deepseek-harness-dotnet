namespace Dsh.Infra;

/// <summary>指针相对列表与活动卡片所在的位置；DOM 祖先判定由宿主完成。</summary>
public enum HoverCardPointerRegion
{
    Outside,
    List,
    Card,
}

/// <summary>
/// HoverCardGroup 的纯协调状态机：共享首次停留热度、活动卡片所有权与切换时的立即关闭。
/// 不含 React context、portal、DOM 节点包含判定与定时器。
/// </summary>
public sealed class HoverCardGroupCoordinator
{
    private HoverCardPointerRegion _pointer;
    private bool _warm;
    private string? _activeOwner;
    private Action? _activeDismiss;
    private readonly List<string> _dismissedOwners = [];

    /// <summary>当前指针区域。</summary>
    public HoverCardPointerRegion Pointer => _pointer;

    /// <summary>列表或活动卡片是否已完成首次显示、允许后续立即切换。</summary>
    public bool IsWarm => _warm;

    /// <summary>当前持有可见卡片的卡片所有者。</summary>
    public string? ActiveOwner => _activeOwner;

    /// <summary>按切换发生顺序记录被要求立即关闭的旧所有者。</summary>
    public IReadOnlyList<string> DismissedOwners => _dismissedOwners;

    /// <summary>
    /// 活动卡片是否包含给定目标。真正的子树判定由宿主回调，本状态机只管「有没有活动卡片」。
    /// </summary>
    public bool ContainsCard(string? target, Func<string, bool> activeCardContains)
    {
        ArgumentNullException.ThrowIfNull(activeCardContains);
        return _activeOwner is not null && target is not null && activeCardContains(target);
    }

    /// <summary>指针进入列表或活动卡片；进入卡片同时预热共享停留。</summary>
    public void Enter(bool overCard)
    {
        _pointer = overCard ? HoverCardPointerRegion.Card : HoverCardPointerRegion.List;
        if (overCard) _warm = true;
    }

    /// <summary>指针离开列表与活动卡片；只有没有活动卡片持有宽限时才冷却。</summary>
    public void Leave()
    {
        _pointer = HoverCardPointerRegion.Outside;
        if (_activeOwner is null) _warm = false;
    }

    /// <summary>
    /// 卡片变为可见：指针在卡片上则连热度一起清掉，指针在列表里则预热；
    /// 不同所有者接手时先换所有权，再让旧所有者立即关闭。
    /// </summary>
    public string? Shown(string owner, Action dismiss)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(dismiss);

        if (_pointer == HoverCardPointerRegion.Card)
        {
            _pointer = HoverCardPointerRegion.Outside;
            _warm = false;
        }
        if (_pointer == HoverCardPointerRegion.List) _warm = true;

        var previousOwner = _activeOwner;
        var previousDismiss = _activeDismiss;
        _activeOwner = owner;
        _activeDismiss = dismiss;

        if (previousOwner is null || string.Equals(previousOwner, owner, StringComparison.Ordinal)) return null;

        previousDismiss?.Invoke();
        _dismissedOwners.Add(previousOwner);
        return previousOwner;
    }

    /// <summary>只有当前所有者能释放卡片；在列表内释放保留热度，否则冷却。</summary>
    public void Release(string owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!string.Equals(_activeOwner, owner, StringComparison.Ordinal)) return;

        _activeOwner = null;
        _activeDismiss = null;
        if (_pointer != HoverCardPointerRegion.List)
        {
            _pointer = HoverCardPointerRegion.Outside;
            _warm = false;
        }
    }

    /// <summary>指针进入列表本身，或落在活动卡片上，交给 group 的 over 捕获。</summary>
    public static bool EntersGroup(bool targetWithinList, bool overCard) =>
        targetWithinList || overCard;

    /// <summary>从 group 出来且没有进入 group 的另一处，才离开；进入活动卡片不算离开。</summary>
    public static bool LeavesGroup(bool fromGroup, bool intoGroup) =>
        fromGroup && !intoGroup;
}
