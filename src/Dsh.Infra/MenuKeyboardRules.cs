namespace Dsh.Infra;

/// <summary>Menu 主列表消费的四个行走键；左右方向键不属于菜单列表。</summary>
public enum MenuWalkKey
{
    ArrowDown,
    ArrowUp,
    Home,
    End,
}

/// <summary>Escape 在处理后要不要 preventDefault、关闭与回焦。</summary>
public sealed record MenuEscapeDecision(bool PreventDefault, bool Close, bool Refocus);

/// <summary>Tab 在处理后要不要吞键、关闭、带焦点环回焦、选中当前行或进入列表。</summary>
public sealed record MenuTabDecision(
    bool PreventDefault,
    bool Close,
    bool RefocusWithRing,
    bool SelectFocusedRow,
    bool EnterList);

/// <summary>
/// Menu 键盘走位的纯规则：拦截门、锚点/列表归属、Escape 与 Tab 决策、
/// 箭头/Home/End 行走落点、autoFocus 与关闭后的回焦门。
/// 不含 React/DOM 焦点、事件监听、CompositionGuard 与 ModalLayer 的实现。
/// </summary>
public static class MenuKeyboardRules
{
    /// <summary>组合输入、模态遮挡或已阻止默认事件的按键都不由菜单处理。</summary>
    public static bool ShouldIntercept(
        bool compositionGuarded,
        bool behindModal,
        bool defaultPrevented,
        bool ctrl,
        bool alt,
        bool meta) =>
        !compositionGuarded && !behindModal && !defaultPrevented && !ctrl && !alt && !meta;

    /// <summary>portal 列表不在锚点子树内，所以列表内焦点要单独算作菜单持有键盘。</summary>
    public static bool OwnsKeyboard(bool anchorContainsFocus, bool insideList) =>
        anchorContainsFocus || insideList;

    /// <summary>Shift+Escape 不关闭；repeat 只吞掉默认动作，不重复触发关闭。</summary>
    public static MenuEscapeDecision Escape(
        bool isEscape,
        bool shift,
        bool repeat,
        bool anchored,
        bool autoFocus)
    {
        if (!isEscape || shift) return new MenuEscapeDecision(false, false, false);
        if (repeat) return new MenuEscapeDecision(true, false, false);
        return new MenuEscapeDecision(true, true, anchored || autoFocus);
    }

    /// <summary>
    /// Shift+Tab 关闭并带焦点环回焦；列表内 Tab 只吞在真正的 menuitem 上；
    /// 从锚点进入列表要先有可用行。归属外或没有落点都交还浏览器。
    /// </summary>
    public static MenuTabDecision Tab(
        bool listPresent,
        bool anchored,
        bool insideList,
        bool shift,
        bool focusedIsMenuItem,
        bool hasEnabledRow)
    {
        if (!listPresent || !anchored) return new MenuTabDecision(false, false, false, false, false);
        if (shift) return new MenuTabDecision(true, true, true, false, false);
        if (insideList)
        {
            return focusedIsMenuItem
                ? new MenuTabDecision(true, false, false, true, false)
                : new MenuTabDecision(false, false, false, false, false);
        }
        return hasEnabledRow
            ? new MenuTabDecision(true, false, false, false, true)
            : new MenuTabDecision(false, false, false, false, false);
    }

    /// <summary>只有下/上/Home/End 会走列表；左右键属于别处。</summary>
    public static MenuWalkKey? ParseWalkKey(string? key) => key switch
    {
        "ArrowDown" => MenuWalkKey.ArrowDown,
        "ArrowUp" => MenuWalkKey.ArrowUp,
        "Home" => MenuWalkKey.Home,
        "End" => MenuWalkKey.End,
        _ => null,
    };

    /// <summary>
    /// 返回行走落点的可用行下标。焦点在某行时以它为准，否则沿用上次走到的位置；
    /// 两者都没有时从近端进入。Home/End 取两端，方向键在两端环绕。
    /// </summary>
    public static int? WalkTarget(
        MenuWalkKey key,
        int? focusedIndex,
        int? walkIndex,
        int rowCount)
    {
        if (rowCount <= 0) return null;
        if (key == MenuWalkKey.Home) return 0;
        if (key == MenuWalkKey.End) return rowCount - 1;

        var from = focusedIndex ?? walkIndex;
        if (from is null) return key == MenuWalkKey.ArrowDown ? 0 : rowCount - 1;

        var step = key == MenuWalkKey.ArrowDown ? 1 : -1;
        return ((from.Value + step) % rowCount + rowCount) % rowCount;
    }

    /// <summary>autoFocus 只在确有可用行时才把初始落点设为第一行。</summary>
    public static int? AutoFocusIndex(bool autoFocus, int enabledRowCount) =>
        autoFocus && enabledRowCount > 0 ? 0 : null;

    /// <summary>页面失焦只有在焦点进入 iframe 时才关闭菜单。</summary>
    public static bool WindowBlurCloses(bool activeElementIsIframe) => activeElementIsIframe;

    /// <summary>选择后菜单已关闭且焦点落在列表/空主体时才回焦锚点。</summary>
    public static bool RefocusAfterSelection(bool stillOpen, bool focusOnBodyOrList) =>
        !stillOpen && focusOnBodyOrList;
}
