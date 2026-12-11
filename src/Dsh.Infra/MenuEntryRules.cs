namespace Dsh.Infra;

/// <summary>菜单主列表的三种条目。</summary>
public enum MenuEntryKind
{
    Item,
    Separator,
    Label,
}

/// <summary>选中标记方式：尾部勾选或行内高亮。</summary>
public enum MenuSelectionMode
{
    Check,
    Fill,
}

/// <summary>条目激活后的归属：不激活、只开子菜单、或回调选择。</summary>
public enum MenuActivation
{
    None,
    OpenSubmenu,
    Select,
}

/// <summary>给可滚动门使用的条目形状，不携带 React 节点。</summary>
public sealed record MenuEntryShape(MenuEntryKind Kind, int SubmenuCount);

/// <summary>Menu 数据条目在给定局部状态下的结构投影。</summary>
public sealed record MenuEntryView(
    MenuEntryKind Kind,
    MenuActivation Activation,
    bool HasSubmenu,
    bool SubmenuOpen,
    bool Selected,
    bool CheckVisible,
    bool FillSelected,
    bool DangerClass,
    bool LeadingIconVisible,
    bool ShortcutVisible,
    string? AriaKeysShortcuts,
    string? AriaHasPopup,
    string? AriaExpanded);

/// <summary>
/// Menu 主列表的条目纯规则：数据条目分类、子菜单门、选中标记、激活归属、
/// aria 投影、可滚动门与 footer 门。不含 React/portal/键盘走位/CSS。
/// MenuGroup 的分组结构、MenuSurface 的 compact 与 ShortcutKeys 的键帽均属独立切片。
/// </summary>
public static class MenuEntryRules
{
    /// <summary>子菜单父行的 aria-haspopup 固定值。</summary>
    public const string SubmenuHasPopup = "menu";

    /// <summary>未知 type 回落成普通可选项；只有精确串才转成非选择行。</summary>
    public static MenuEntryKind KindOf(string? type) => type switch
    {
        "separator" => MenuEntryKind.Separator,
        "label" => MenuEntryKind.Label,
        _ => MenuEntryKind.Item,
    };

    /// <summary>空 submenu 不算子菜单。</summary>
    public static bool HasSubmenu(int submenuCount) => submenuCount > 0;

    /// <summary>只有带子菜单且 id 命中当前打开项才算展开。</summary>
    public static bool SubmenuOpen(bool hasSubmenu, string? openSubmenuId, string id) =>
        hasSubmenu && openSubmenuId == id;

    /// <summary>selectedId 与 selectedIds 任一命中即选中；空集合不算。</summary>
    public static bool Selected(string id, string? selectedId, IReadOnlyList<string>? selectedIds) =>
        id == selectedId || selectedIds?.Contains(id) == true;

    /// <summary>check 模式才画尾部勾选；fill 模式不画。</summary>
    public static bool CheckVisible(bool selected, MenuSelectionMode mode) =>
        selected && mode == MenuSelectionMode.Check;

    /// <summary>fill 模式只保持行高亮，不加尾部勾选。</summary>
    public static bool FillSelected(bool selected, MenuSelectionMode mode) =>
        selected && mode == MenuSelectionMode.Fill;

    /// <summary>禁用行不激活；子菜单父行只开卡片，普通行才回调选择。</summary>
    public static MenuActivation Activation(bool disabled, bool hasSubmenu) =>
        disabled ? MenuActivation.None
        : hasSubmenu ? MenuActivation.OpenSubmenu
        : MenuActivation.Select;

    /// <summary>aria-keyshortcuts 走非 null 门，空串仍写出。</summary>
    public static string? AriaKeysShortcuts(string? aria) => aria;

    /// <summary>只有子菜单父行写 aria-haspopup；普通行是缺席。</summary>
    public static string? AriaHasPopup(bool hasSubmenu) => hasSubmenu ? SubmenuHasPopup : null;

    /// <summary>子菜单父行写 true/false；普通行完全不写 aria-expanded。</summary>
    public static string? AriaExpanded(bool hasSubmenu, bool submenuOpen) =>
        hasSubmenu ? (submenuOpen ? "true" : "false") : null;

    /// <summary>icon/shortcut 按存在性开门。</summary>
    public static bool LeadingIconVisible(bool hasIcon) => hasIcon;

    /// <summary>shortcut 节点与 aria 属性分属两条投影线。</summary>
    public static bool ShortcutVisible(bool hasShortcut) => hasShortcut;

    /// <summary>有非空子菜单的行会撑破高度上限，因此整表取消可滚动裁剪。</summary>
    public static bool Scrollable(IEnumerable<MenuEntryShape> entries) =>
        !entries.Any(entry => entry.Kind == MenuEntryKind.Item && entry.SubmenuCount > 0);

    /// <summary>footer 有条目才画固定区；空数组不画。</summary>
    public static bool FooterVisible(int footerCount) => footerCount > 0;

    /// <summary>把单条数据行与局部状态折成可判据视图。</summary>
    public static MenuEntryView Project(
        string? type,
        string id,
        bool disabled = false,
        bool danger = false,
        bool hasIcon = false,
        bool hasShortcut = false,
        string? shortcutAria = null,
        int submenuCount = 0,
        string? openSubmenuId = null,
        string? selectedId = null,
        IReadOnlyList<string>? selectedIds = null,
        MenuSelectionMode selection = MenuSelectionMode.Check)
    {
        var kind = KindOf(type);
        var hasSubmenu = kind == MenuEntryKind.Item && HasSubmenu(submenuCount);
        var submenuOpen = SubmenuOpen(hasSubmenu, openSubmenuId, id);
        var selected = kind == MenuEntryKind.Item && Selected(id, selectedId, selectedIds);
        var activation = kind == MenuEntryKind.Item
            ? Activation(disabled, hasSubmenu)
            : MenuActivation.None;

        return new MenuEntryView(
            kind,
            activation,
            hasSubmenu,
            submenuOpen,
            selected,
            CheckVisible(selected, selection),
            FillSelected(selected, selection),
            danger,
            LeadingIconVisible(hasIcon),
            ShortcutVisible(hasShortcut),
            AriaKeysShortcuts(shortcutAria),
            AriaHasPopup(hasSubmenu),
            AriaExpanded(hasSubmenu, submenuOpen));
    }
}
