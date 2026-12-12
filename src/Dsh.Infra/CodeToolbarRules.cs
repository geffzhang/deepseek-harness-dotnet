namespace Dsh.Infra;

/// <summary>CodeToolbar 在给定 props 下的结构投影。</summary>
public sealed record CodeToolbarView(
    string Language,
    string WrapLabel,
    string UnwrapLabel,
    string CopyLabel,
    string CopiedLabel,
    bool TitleVisible,
    bool StatusVisible,
    bool WrapButtonVisible,
    bool CopyButtonVisible,
    string WrapTooltip,
    string WrapAriaLabel,
    bool WrapPressed,
    string ClipboardTooltip,
    string CopyAriaLabel,
    string DataBanner);

/// <summary>
/// CodeToolbar 的纯规则：语言 label 回退、wrap/copy 的 tooltip 分支、两个
/// 不同的 aria-label 来源、按钮回调门、aria-pressed 与 banner 标记。
/// 不含 React、Tooltip portal、图标与 CSS 模块。
/// </summary>
public static class CodeToolbarRules
{
    /// <summary>工具栏根节点上的固定标记属性。</summary>
    public const string DataBanner = "data-code-block-banner";

    /// <summary>受支持的语言显示原提示，未知/缺席显示 caller 的 fallback。</summary>
    public static string Language(string? lang, string codeLabel) =>
        lang is not null && GrammarHints.SupportsHighlighting(lang) ? lang : codeLabel;

    /// <summary>title 走属性/节点存在性门，空串仍渲染。</summary>
    public static bool TitleVisible(string? title) => title is not null;

    /// <summary>status 存在才渲染，空串仍渲染。</summary>
    public static bool StatusVisible(string? status) => status is not null;

    /// <summary>onWrap 缺席就不渲染 wrap 按钮。</summary>
    public static bool WrapButtonVisible(bool hasOnWrap) => hasOnWrap;

    /// <summary>onCopy 缺席就不渲染 copy 按钮。</summary>
    public static bool CopyButtonVisible(bool hasOnCopy) => hasOnCopy;

    /// <summary>wrap tooltip 随状态在 wrap/unwrap 文案间切换。</summary>
    public static string WrapTooltip(bool wrapped, string wrapLabel, string unwrapLabel) =>
        wrapped ? unwrapLabel : wrapLabel;

    /// <summary>wrap 按钮的 aria-label 始终是 wrapLabel，不随状态切换。</summary>
    public static string WrapAriaLabel(string wrapLabel) => wrapLabel;

    /// <summary>aria-pressed 直接跟随 wrapped。</summary>
    public static bool WrapPressed(bool wrapped) => wrapped;

    /// <summary>copy tooltip 与 aria-label 都在 copy/copied 文案间切换。</summary>
    public static string ClipboardLabel(bool copied, string copyLabel, string copiedLabel) =>
        copied ? copiedLabel : copyLabel;

    /// <summary>copy 按钮的 aria-label 与 tooltip 同源。</summary>
    public static string CopyAriaLabel(bool copied, string copyLabel, string copiedLabel) =>
        ClipboardLabel(copied, copyLabel, copiedLabel);

    /// <summary>把上游 props 投影成可判据视图。</summary>
    public static CodeToolbarView Project(
        string? lang,
        string codeLabel,
        string? title,
        string? status,
        string wrapLabel,
        string unwrapLabel,
        string copyLabel,
        string copiedLabel,
        bool wrapped = false,
        bool copied = false,
        Action? onWrap = null,
        Action? onCopy = null) =>
        new CodeToolbarView(
            Language(lang, codeLabel),
            wrapLabel,
            unwrapLabel,
            copyLabel,
            copiedLabel,
            TitleVisible(title),
            StatusVisible(status),
            WrapButtonVisible(onWrap is not null),
            CopyButtonVisible(onCopy is not null),
            WrapTooltip(wrapped, wrapLabel, unwrapLabel),
            WrapAriaLabel(wrapLabel),
            WrapPressed(wrapped),
            ClipboardLabel(copied, copyLabel, copiedLabel),
            CopyAriaLabel(copied, copyLabel, copiedLabel),
            DataBanner);
}
