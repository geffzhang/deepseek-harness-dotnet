namespace Dsh.Infra;

/// <summary>
/// Tooltip 的触发状态机：hover 与 focus 是两个独立触发，气泡只在两者都清除时隐藏。
/// 虚拟时钟与指针模态由宿主注入；不含 React、portal、定位与标签渲染。
/// </summary>
public sealed class TooltipTriggerState
{
    private long _now;
    private long _due;
    private bool _pending;
    private bool _hover;
    private bool _focus;
    private bool _visible;
    private bool _disposed;

    /// <summary>hover 触发；按 hover 延迟排显示。</summary>
    public void MouseEnter(long delayMs)
    {
        if (_disposed) return;
        _hover = true;
        ScheduleShow(delayMs);
    }

    /// <summary>离开锚点：清 hover、撤待显示；没有其它触发就隐藏。</summary>
    public void MouseLeave()
    {
        if (_disposed) return;
        _hover = false;
        CancelShow();
        HideIfUntriggered();
    }

    /// <summary>
    /// 键盘聚焦；指针模态下不排延迟（也不置 focus 触发），避免关闭菜单回焦时弹出。
    /// </summary>
    public void Focus(long delayMs, bool viaPointer)
    {
        if (_disposed || viaPointer) return;
        _focus = true;
        ScheduleShow(delayMs);
    }

    /// <summary>失焦：清 focus 触发；没有其它触发就隐藏。</summary>
    public void Blur()
    {
        if (_disposed) return;
        _focus = false;
        CancelShow();
        HideIfUntriggered();
    }

    /// <summary>点击等动作：清触发、撤待显示并隐藏。</summary>
    public void Dismiss()
    {
        if (_disposed) return;
        _hover = false;
        _focus = false;
        CancelShow();
        _visible = false;
    }

    /// <summary>推进虚拟时钟；到期时显示，边界为 delay 含等号（>= 触发）。</summary>
    public void Advance(long milliseconds)
    {
        if (_disposed) return;
        _now += milliseconds;
        if (!_pending || _now < _due) return;
        _pending = false;
        _visible = true;
    }

    /// <summary>当前是否可见。</summary>
    public bool Visible => _visible;

    /// <summary>是否有待显示的定时器在飞。</summary>
    public bool HasPendingShow => _pending;

    /// <summary>卸载：撤销一切触发与待显示。</summary>
    public void Dispose()
    {
        _disposed = true;
        _hover = false;
        _focus = false;
        _pending = false;
        _visible = false;
    }

    private void ScheduleShow(long delayMs)
    {
        CancelShow();
        if (delayMs <= 0)
        {
            _visible = true;
            return;
        }
        _pending = true;
        _due = _now + delayMs;
    }

    private void CancelShow() => _pending = false;

    private void HideIfUntriggered()
    {
        if (!_hover && !_focus) _visible = false;
    }
}
