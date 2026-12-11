namespace Dsh.Infra;

/// <summary>Modal 在给定 props 下的结构投影；不含 portal/焦点/事件监听。</summary>
public sealed record ModalView(
    bool Visible,
    bool Headless,
    bool CloseButtonVisible,
    bool HeaderVisible,
    bool DescriptionVisible,
    bool BodyVisible,
    bool FooterVisible,
    bool BackdropFilterDisabled,
    string RootRole,
    string DialogRole,
    string AriaModal,
    string AriaLabel,
    string? ShortcutModal,
    string CloseButtonType);

/// <summary>
/// Modal 的纯规则：open/headless 分支、默认 chrome 各段可见性、aria 常量、
/// backdropBlur 反向门与 shortcutModal 透传。不含 React portal、document.body、
/// useModalLayer、DOM 事件与 CSS 模块。
/// </summary>
public static class ModalRules
{
    /// <summary>外层 overlay 是无语义 presentation 节点。</summary>
    public const string RootRole = "presentation";

    /// <summary>对话框卡片固定 role=dialog。</summary>
    public const string DialogRole = "dialog";

    /// <summary>对话框固定 aria-modal=true。</summary>
    public const string AriaModal = "true";

    /// <summary>关闭按钮是 button，避免表单提交。</summary>
    public const string CloseButtonType = "button";

    /// <summary>open=false 直接不渲染。</summary>
    public static bool Visible(bool open) => open;

    /// <summary>headless 分支直出 children，跳过默认 header/body/footer chrome。</summary>
    public static bool Headless(bool headless) => headless;

    /// <summary>默认 chrome 要求 open 且非 headless。</summary>
    public static bool ChromeVisible(bool open, bool headless) => open && !headless;

    /// <summary>关闭按钮同样只在 open + 默认 chrome 下出现。</summary>
    public static bool CloseButtonVisible(bool open, bool headless) => open && !headless;

    /// <summary>description 只在 open + 默认 chrome + 非 null/空串时出现。</summary>
    public static bool DescriptionVisible(bool open, bool headless, string? description) =>
        ChromeVisible(open, headless) && !string.IsNullOrEmpty(description);

    /// <summary>children body 只在 open + 默认 chrome + 非 null 时出现。</summary>
    public static bool BodyVisible(bool open, bool headless, object? children) =>
        ChromeVisible(open, headless) && children is not null;

    /// <summary>footer 只在 open + 默认 chrome + 非 null 时出现。</summary>
    public static bool FooterVisible(bool open, bool headless, object? footer) =>
        ChromeVisible(open, headless) && footer is not null;

    /// <summary>backdropBlur 默认 true；false 时写 backdropFilter:none。</summary>
    public static bool BackdropFilterDisabled(bool backdropBlur) => !backdropBlur;

    /// <summary>shortcutModal 原样写到 data-shortcut-modal，省略时为 null。</summary>
    public static string? ShortcutModal(string? shortcutModal) => shortcutModal;

    /// <summary>把上游 props 投影成可判据视图。</summary>
    public static ModalView Project(
        bool open,
        string title,
        bool headless = false,
        bool backdropBlur = true,
        string? description = null,
        object? children = null,
        object? footer = null,
        string? shortcutModal = null) =>
        new ModalView(
            Visible(open),
            Headless(headless),
            CloseButtonVisible(open, headless),
            ChromeVisible(open, headless),
            DescriptionVisible(open, headless, description),
            BodyVisible(open, headless, children),
            FooterVisible(open, headless, footer),
            BackdropFilterDisabled(backdropBlur),
            RootRole,
            DialogRole,
            AriaModal,
            title,
            ShortcutModal(shortcutModal),
            CloseButtonType);
}
