namespace Dsh.Infra;

/// <summary>
/// Toast 的完成生命周期：hold + fade 后报告一次完成。
/// 虚拟时钟与渲染语义由宿主驱动；不含 React、portal、定位与动作渲染。
/// </summary>
public sealed class ToastLifetime
{
    /// <summary>上游默认全透明度保持时长。</summary>
    public const long DefaultHoldMs = 3000;

    /// <summary>淡出时长；与样式表 toast-fade 一致。</summary>
    public const long FadeMs = 1000;

    private long _now;
    private long _due;
    private long _holdMs;
    private bool _scheduled;
    private bool _fired;
    private bool _disposed;
    private Action _onDone = () => { };

    /// <summary>当前生效的 hold 值，与定时器到期计算同源。</summary>
    public long HoldMs => _holdMs;

    /// <summary>交给样式表的 fade delay；与定时器读同一个 hold 值。</summary>
    public string HoldStyleValue => $"{_holdMs}ms";

    /// <summary>
    /// 模拟一次渲染：总是取最新完成回调；只有 holdMs 变化时才重排到期，
    /// 因此单纯重渲染不会延长存活时间。
    /// </summary>
    public void Render(Action onDone, long? holdMs = null)
    {
        ArgumentNullException.ThrowIfNull(onDone);
        var value = holdMs ?? DefaultHoldMs;
        _onDone = onDone;
        if (_disposed) return;
        if (_scheduled && _holdMs == value) return;

        _holdMs = value;
        _scheduled = true;
        _fired = false;
        _due = _now + value + FadeMs;
    }

    /// <summary>推进虚拟时钟；到期时触发一次最新的完成回调。</summary>
    public void Advance(long milliseconds)
    {
        if (_disposed) return;
        _now += milliseconds;
        if (!_scheduled || _fired || _now < _due) return;
        _fired = true;
        _onDone();
    }

    /// <summary>卸载：取消尚未触发的定时器。</summary>
    public void Dispose()
    {
        _disposed = true;
        _scheduled = false;
    }
}
