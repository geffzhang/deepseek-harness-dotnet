namespace Dsh.Infra;

/// <summary>指针离开后的关闭宽限：给指针跨过锚点与浮层间隙的时间。</summary>
public sealed class PointerGrace : IDisposable
{
    /// <summary>宽限时长，与上游 POINTER_GRACE_MS 一致。</summary>
    public const int GraceMs = 200;

    private Action _close;
    private long _now;
    private long _due;
    private bool _pending;
    private bool _disposed;

    public PointerGrace(Action close)
    {
        ArgumentNullException.ThrowIfNull(close);
        _close = close;
    }

    /// <summary>已触发的关闭次数。</summary>
    public int CloseCalls { get; private set; }

    /// <summary>是否还有未触发的关闭。</summary>
    public bool Pending => _pending;

    /// <summary>更新触发时使用的回调；允许调用方每轮渲染传入新闭包。</summary>
    public void SetClose(Action close)
    {
        ArgumentNullException.ThrowIfNull(close);
        _close = close;
    }

    /// <summary>安排一次新的关闭，替换此前尚未触发的那次。</summary>
    public void Arm()
    {
        if (_disposed) return;
        _due = _now + GraceMs;
        _pending = true;
    }

    /// <summary>指针回来了，丢掉待触发的关闭。</summary>
    public void Cancel()
    {
        _pending = false;
        _due = 0;
    }

    /// <summary>推进虚拟时钟；恰好到点就触发，触发后不再重复。</summary>
    public void Advance(long milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        _now += milliseconds;
        if (!_pending || _now < _due) return;
        _pending = false;
        CloseCalls += 1;
        _close();
    }

    /// <summary>卸载时丢掉待触发的关闭。</summary>
    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }
}
