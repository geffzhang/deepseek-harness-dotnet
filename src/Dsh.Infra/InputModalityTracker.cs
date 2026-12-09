namespace Dsh.Infra;

/// <summary>tooltip 与焦点环共用的输入形态状态机；纯逻辑，不碰 DOM。</summary>
public sealed class InputModalityTracker
{
    /// <summary>发布到文档根的属性值。</summary>
    public const string Pointer = "pointer";
    /// <summary>发布到文档根的属性值。</summary>
    public const string Keyboard = "keyboard";

    private static readonly string[] FocusNavigation = ["Tab", "Home", "End", "PageUp", "PageDown"];

    private bool pointer;
    private bool pointerOwnsFocus;
    private object? keyFocusOrigin;

    /// <summary>最近一次输入是否来自指针。</summary>
    public bool PointerModality => pointer;

    /// <summary>当前发布到文档根的形态。</summary>
    public string Published => pointerOwnsFocus ? Pointer : Keyboard;

    /// <summary>指针按下：tooltip 跟随指针，焦点也归指针。</summary>
    public void PointerDown()
    {
        pointer = true;
        pointerOwnsFocus = true;
        keyFocusOrigin = null;
    }

    /// <summary>按键：tooltip 回键盘；焦点导航键才把焦点环切回键盘。</summary>
    public void KeyDown(string key, object? origin, bool isComposing = false)
    {
        pointer = false;
        if (isComposing)
        {
            keyFocusOrigin = null;
            return;
        }
        keyFocusOrigin = origin;
        if (!FocusNavigation.Contains(key, StringComparer.Ordinal)
            && !key.StartsWith("Arrow", StringComparison.Ordinal)) return;
        pointerOwnsFocus = false;
    }

    /// <summary>焦点落到另一个控件时，才消费待处理的按键。</summary>
    public void FocusIn(object? origin)
    {
        if (keyFocusOrigin is null || ReferenceEquals(origin, keyFocusOrigin)) return;
        keyFocusOrigin = null;
        if (!pointerOwnsFocus) return;
        pointerOwnsFocus = false;
    }

    /// <summary>窗口失焦清掉待处理的按键，不误判下一次聚焦。</summary>
    public void Blur() => keyFocusOrigin = null;
}
