namespace Dsh.Infra;

/// <summary>悬停卡复制反馈：写入在途合并、成功提示一秒、关闭与卸载后不再回填。</summary>
public sealed class CardCopyFeedback : IDisposable
{
    /// <summary>成功提示持续时长，与上游 setTimeout 的 1000ms 一致。</summary>
    public const int FeedbackMs = 1000;

    private long _now;
    private long _due;
    private int _epoch;
    private int _pendingEpoch;
    private bool _copied;
    private bool _inFlight;
    private bool _disposed;

    public bool Copied => _copied;

    public bool InFlight => _inFlight;

    public int WriteCalls { get; private set; }

    public string? LastWrittenText { get; private set; }

    /// <summary>发起一次写入；提示显示中或写入在途时都不重复发起。</summary>
    public void Copy(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_disposed) return;
        if (_copied || _inFlight) return;
        _inFlight = true;
        _pendingEpoch = _epoch;
        WriteCalls += 1;
        LastWrittenText = text;
    }

    /// <summary>宿主写入结果回填；拒绝、卡片已关闭或已卸载都不产生提示。</summary>
    public void Resolve(bool accepted)
    {
        if (!_inFlight) return;
        _inFlight = false;
        if (!accepted || _disposed || _pendingEpoch != _epoch) return;
        _copied = true;
        _due = _now + FeedbackMs;
    }

    /// <summary>推进虚拟时钟；恰好一秒时清掉成功提示。</summary>
    public void Advance(long milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        _now += milliseconds;
        if (!_copied || _now < _due) return;
        _copied = false;
    }

    /// <summary>卡片关闭：递增 epoch 并撤掉提示，在途写入随后回填也不生效。</summary>
    public void Close()
    {
        _epoch += 1;
        _copied = false;
    }

    /// <summary>卸载：不再产生任何提示。</summary>
    public void Dispose()
    {
        _disposed = true;
        _copied = false;
    }
}
