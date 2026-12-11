namespace Dsh.Infra;

/// <summary>HoverCard 自身的可见阶段；closing 只用于预览卡淡出保留。</summary>
public enum HoverCardPhase
{
    Closed,
    Open,
    Closing,
}

/// <summary>HoverCard 的两种卡片形态；preview 保留淡出，compact 立即关闭。</summary>
public enum HoverCardVariant
{
    Compact,
    Preview,
}

/// <summary>指针设备类型；inline 卡片忽略 touch 进入。</summary>
public enum HoverPointerKind
{
    Mouse,
    Pen,
    Touch,
}

/// <summary>指针进入后是拒绝、恢复、立即打开还是等待停留计时。</summary>
public enum HoverCardEnterAction
{
    Rejected,
    RestoreOpen,
    OpenNow,
    ArmTimer,
}

/// <summary>一次指针进入的副作用计划；宿主负责真实计时器与 DOM 焦点。</summary>
public sealed record HoverCardEnterDecision(
    HoverCardEnterAction Action,
    bool CancelClose,
    bool ClearTimer,
    int DelayMs);

/// <summary>一次复制尝试的受理与反馈计划；旧 epoch 的异步结果不得回写。</summary>
public sealed record HoverCardCopyDecision(
    bool Start,
    bool Feedback,
    int? RetainedHeight,
    int ResetMs);

/// <summary>卡片可见性、样式归属与可访问性投影；CSS 类名由宿主映射。</summary>
public sealed record HoverCardView(
    bool CardVisible,
    bool Closing,
    bool PreviewStyle,
    bool InlineStyle,
    bool CopyableStyle,
    bool FeedbackStyle,
    bool RetainsMinHeight,
    int? MinHeight,
    string FadeVarName,
    string FadeVarValue,
    bool ButtonRole,
    int? TabIndex,
    string? AriaLabel,
    bool ShowsCopiedLabel,
    bool StatusVisible,
    string StatusText);

/// <summary>
/// HoverCard 组件自身的阶段、触发、Escape、复制时效与卡片投影纯规则。
/// 不含定位公式、HoverCardGroup 协调、React/portal、真实计时器、clipboard API 与 CSS。
/// </summary>
public static class HoverCardRules
{
    public const int DefaultOpenDelayMs = 500;
    public const int PreviewFadeMs = 100;
    public const int PreviewMaxHeight = 420;
    public const int PreviewInset = 24;
    public const int InlinePreviewWidth = 300;
    public const int AnchorGap = 8;
    public const int ViewportMargin = 8;
    public const int CopiedResetMs = 1000;
    public const string FadeVarName = "--dsh-hover-preview-fade";

    public static bool IsOpen(HoverCardPhase phase) => phase != HoverCardPhase.Closed;

    public static bool IsClosing(HoverCardPhase phase) => phase == HoverCardPhase.Closing;

    public static HoverCardPhase Close(HoverCardPhase phase, HoverCardVariant variant) =>
        variant == HoverCardVariant.Preview && phase != HoverCardPhase.Closed
            ? HoverCardPhase.Closing
            : HoverCardPhase.Closed;

    public static HoverCardPhase Dismiss(HoverCardPhase phase) => HoverCardPhase.Closed;

    public static HoverCardPhase AfterFade(HoverCardPhase phase) =>
        phase == HoverCardPhase.Closing ? HoverCardPhase.Closed : phase;

    public static HoverCardEnterDecision Enter(
        bool disabled,
        bool inline,
        HoverPointerKind pointer,
        HoverCardPhase phase,
        bool groupWarm,
        int openDelayMs = DefaultOpenDelayMs)
    {
        if (disabled || (inline && pointer == HoverPointerKind.Touch))
        {
            return new HoverCardEnterDecision(HoverCardEnterAction.Rejected, false, false, 0);
        }

        if (IsOpen(phase))
        {
            return new HoverCardEnterDecision(HoverCardEnterAction.RestoreOpen, true, false, 0);
        }

        if (groupWarm)
        {
            return new HoverCardEnterDecision(HoverCardEnterAction.OpenNow, true, true, 0);
        }

        return new HoverCardEnterDecision(HoverCardEnterAction.ArmTimer, true, true, openDelayMs);
    }

    public static (bool ClearTimer, bool ArmClose) Leave(HoverCardPhase phase) =>
        (true, IsOpen(phase));

    public static bool GroupVisible(HoverCardPhase phase, bool positioned) =>
        IsOpen(phase) && positioned;

    public static bool EscapeDismisses(
        bool open,
        HoverCardVariant variant,
        bool inline,
        string key) =>
        open && (variant == HoverCardVariant.Preview || inline) && key == "Escape";

    public static bool EscapeStopsPropagation(bool inline) => inline;

    public static int? RetainHeight(bool feedback, int height) =>
        feedback && height > 0 ? height : null;

    public static HoverCardCopyDecision Copy(
        bool copied,
        bool copying,
        bool accepted,
        bool mounted,
        bool epochMatches,
        bool cardPresent,
        int height)
    {
        var start = !copied && !copying;
        var feedback = start && accepted && mounted && epochMatches && cardPresent;
        return new HoverCardCopyDecision(start, feedback, RetainHeight(feedback, height), CopiedResetMs);
    }

    public static HoverCardView Project(
        HoverCardPhase phase,
        bool positioned,
        HoverCardVariant variant,
        bool inline,
        bool copyable,
        bool copied,
        int? retainedHeight,
        string? copyText,
        string copyLabel,
        string copiedLabel)
    {
        var open = IsOpen(phase);
        var cardVisible = open && positioned;
        var retains = cardVisible && copied && retainedHeight is not null;

        return new HoverCardView(
            cardVisible,
            IsClosing(phase),
            variant == HoverCardVariant.Preview,
            inline,
            copyable,
            copied,
            retains,
            retains ? retainedHeight : null,
            FadeVarName,
            $"{PreviewFadeMs}ms",
            copyable,
            copyable ? 0 : null,
            copyable ? $"{copyLabel}: {copyText}" : null,
            copied,
            open && copyable,
            copied ? copiedLabel : string.Empty);
    }
}
