namespace Dsh.Infra;

/// <summary>原图预览中可按下鼠标的目标；DOM 命中判定由宿主完成。</summary>
public enum LightboxPointerTarget
{
    Mask,
    CloseButton,
    Image,
    Stage,
}

/// <summary>一次键事件要施加的四个可观察效果。</summary>
public sealed record LightboxKeyEffect(
    bool Close,
    bool StopPropagation,
    bool PreventDefault,
    bool FocusClose);

/// <summary>挂载时文档活动元素的纯形状。</summary>
public sealed record FocusCandidate(string Id, bool IsHtmlElement);

/// <summary>
/// ImageLightbox 的纯交互规则：文档级键事件、关闭目标与卸载时的焦点恢复候选。
/// 不含 React portal、DOM 监听、img/button 渲染与 CSS。
/// </summary>
public static class ImageLightboxRules
{
    private static readonly LightboxKeyEffect None = new(false, false, false, false);

    /// <summary>
    /// Escape 在捕获阶段关闭并阻止外层监听器看到；Tab 被留在关闭按钮上；
    /// 其他键不改变预览状态。
    /// </summary>
    public static LightboxKeyEffect DecideKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key switch
        {
            "Escape" => new LightboxKeyEffect(true, true, false, false),
            "Tab" => new LightboxKeyEffect(false, false, true, true),
            _ => None,
        };
    }

    /// <summary>只有遮罩与关闭按钮请求关闭；点到图片或舞台不关闭。</summary>
    public static bool ShouldClose(LightboxPointerTarget target) =>
        target == LightboxPointerTarget.Mask || target == LightboxPointerTarget.CloseButton;

    /// <summary>只有挂载时的 HTMLElement 活动元素能在卸载时恢复焦点。</summary>
    public static string? RestoreFocusOwner(FocusCandidate? activeAtMount) =>
        activeAtMount is { IsHtmlElement: true } ? activeAtMount.Id : null;
}
