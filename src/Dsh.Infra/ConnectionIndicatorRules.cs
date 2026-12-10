namespace Dsh.Infra;

/// <summary>连接恢复指示器的三种可见反馈；无反馈用 null 表示。</summary>
public enum ConnectionFeedbackState
{
    Disconnected,
    Connecting,
    Recovered,
}

/// <summary>恢复态是无按钮的 status，其余可见态是重连按钮。</summary>
public enum ConnectionIndicatorRole
{
    None,
    Status,
    Button,
}

/// <summary>恢复态用 success 样式，断线与重试态用 warning 样式。</summary>
public enum ConnectionIndicatorVisual
{
    None,
    Success,
    Warning,
}

/// <summary>三种可见状态对应的图标；ongoing 点只属于重试态。</summary>
public enum ConnectionIndicatorIcon
{
    None,
    Check,
    Refresh,
    OngoingDot,
}

/// <summary>
/// ConnectionIndicator 的纯规则与渲染状态机：rendered/leaving 迁移、退出延迟、
/// role/样式/图标/data-phase/aria/文案分支。不含 React effect、定时器句柄与 CSS。
/// </summary>
public static class ConnectionIndicatorRules
{
    /// <summary>上游离开动画等待 150ms 后才卸载 rendered 节点。</summary>
    public const int ExitDelayMs = 150;

    /// <summary>null 即退出中的可见态；恢复态是 status，其余可见态是按钮。</summary>
    public static ConnectionIndicatorRole Role(ConnectionFeedbackState? state) => state switch
    {
        null => ConnectionIndicatorRole.None,
        ConnectionFeedbackState.Recovered => ConnectionIndicatorRole.Status,
        _ => ConnectionIndicatorRole.Button,
    };

    /// <summary>恢复态走 success，断线与重试走 warning。</summary>
    public static ConnectionIndicatorVisual Visual(ConnectionFeedbackState? state) => state switch
    {
        null => ConnectionIndicatorVisual.None,
        ConnectionFeedbackState.Recovered => ConnectionIndicatorVisual.Success,
        _ => ConnectionIndicatorVisual.Warning,
    };

    /// <summary>恢复态画勾，重试态画 ongoing 点，断线态画刷新图标。</summary>
    public static ConnectionIndicatorIcon Icon(ConnectionFeedbackState? state) => state switch
    {
        null => ConnectionIndicatorIcon.None,
        ConnectionFeedbackState.Recovered => ConnectionIndicatorIcon.Check,
        ConnectionFeedbackState.Connecting => ConnectionIndicatorIcon.OngoingDot,
        _ => ConnectionIndicatorIcon.Refresh,
    };

    /// <summary>只有按钮态写 data-phase；恢复态的 status 没有该属性。</summary>
    public static string? DataPhase(ConnectionFeedbackState? state) => state switch
    {
        ConnectionFeedbackState.Disconnected => "disconnected",
        ConnectionFeedbackState.Connecting => "connecting",
        _ => null,
    };

    /// <summary>重试态在可见文案后追加三个动画点；其他态没有。</summary>
    public static bool ShowAnimatedDots(ConnectionFeedbackState? state) =>
        state == ConnectionFeedbackState.Connecting;

    /// <summary>aria-label 用的是操作文案，不是按钮子节点里的可见文案。</summary>
    public static string AriaLabel(
        ConnectionFeedbackState? state,
        string recoveredLabel,
        string reconnectActionLabel,
        string restartActionLabel) => state switch
    {
        ConnectionFeedbackState.Recovered => recoveredLabel,
        ConnectionFeedbackState.Connecting => restartActionLabel,
        ConnectionFeedbackState.Disconnected => reconnectActionLabel,
        _ => string.Empty,
    };

    /// <summary>按钮/状态节点里的可见文案；重试态显示调用方提供的重试文案。</summary>
    public static string VisibleText(
        ConnectionFeedbackState? state,
        string disconnectedLabel,
        string connectingLabel,
        string recoveredLabel) => state switch
    {
        ConnectionFeedbackState.Recovered => recoveredLabel,
        ConnectionFeedbackState.Connecting => connectingLabel,
        ConnectionFeedbackState.Disconnected => disconnectedLabel,
        _ => string.Empty,
    };

    /// <summary>上游用 input 清空而 rendered 仍在的窗口表示 leaving。</summary>
    public static bool Leaving(ConnectionFeedbackState? input, ConnectionFeedbackState? rendered) =>
        input is null && rendered is not null;

    /// <summary>只有 rendered 非空才渲染节点；进入 leaving 后仍短暂可见。</summary>
    public static bool ShouldRender(ConnectionFeedbackState? rendered) => rendered is not null;
}

/// <summary>
/// 上游 useState/effect 的纯投影：初始 rendered 跟随首个 input；新反馈立即替换 rendered；
/// input 清空时保留 rendered 并进入 leaving，退出完成后才卸载。
/// </summary>
public sealed class ConnectionIndicatorState
{
    private ConnectionFeedbackState? _rendered;

    public ConnectionIndicatorState(ConnectionFeedbackState? initial = null)
    {
        Input = initial;
        _rendered = initial;
    }

    /// <summary>当前上游 prop；null 表示没有连接反馈。</summary>
    public ConnectionFeedbackState? Input { get; private set; }

    /// <summary>当前实际渲染的反馈；leaving 期间仍保留旧值。</summary>
    public ConnectionFeedbackState? Rendered => _rendered;

    /// <summary>input 已清空但 rendered 尚未卸载。</summary>
    public bool Leaving => ConnectionIndicatorRules.Leaving(Input, _rendered);

    /// <summary>是否仍有 rendered 节点。</summary>
    public bool Visible => ConnectionIndicatorRules.ShouldRender(_rendered);

    /// <summary>
    /// 观察一次上游输入。返回 true 表示应启动 ExitDelayMs 的退出定时器；
    /// 非 null 输入会取消 leaving 并立即替换 rendered。
    /// </summary>
    public bool Observe(ConnectionFeedbackState? state)
    {
        Input = state;
        if (state is not null)
        {
            _rendered = state;
            return false;
        }

        return _rendered is not null;
    }

    /// <summary>退出定时器到点后调用；只有 input 仍为空且 rendered 仍存在才卸载。</summary>
    public bool FinishExit()
    {
        if (!ConnectionIndicatorRules.Leaving(Input, _rendered)) return false;
        _rendered = null;
        return true;
    }
}
