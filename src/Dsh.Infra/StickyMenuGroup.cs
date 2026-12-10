namespace Dsh.Infra;

/// <summary>粘性菜单头的纯几何规则；不含 DOM 观察器与 CSS 写入。</summary>
public static class StickyMenuGroupRules
{
    /// <summary>
    /// strip 观察器的下边距（上游 `Math.min(1, height) - height`）；高度小于 1 时不再外扩。
    /// </summary>
    public static double StripInset(double viewportHeight) => Math.Min(1d, viewportHeight) - viewportHeight;
}

/// <summary>
/// 粘性菜单头的双观察流状态机：start sentinel 只更新「越过顶部」，
/// strip 同时更新「压在顶部」与「越过顶部」；两流各自按 entry.time 丢弃旧样本。
/// </summary>
public sealed class StickyMenuGroupState
{
    private bool _atTop;
    private bool _above;
    private long _topTime = long.MinValue;
    private long _aboveTime = long.MinValue;
    private bool _disposed;

    /// <summary>只有两条观察流都报出交叉，标题才处于 stuck 状态。</summary>
    public bool Stuck => !_disposed && _atTop && _above;

    /// <summary>start sentinel 样本；rootBounds 缺席或时间倒退时整条丢弃。</summary>
    public void ApplyStart(long time, double? rootTop, double sentinelTop)
    {
        if (_disposed || rootTop is null || time < _aboveTime) return;
        _above = sentinelTop < rootTop.Value;
        _aboveTime = time;
    }

    /// <summary>section strip 样本；atTop 与 above 各自按时间决定是否接受。</summary>
    public void ApplyStrip(
        long time,
        double? rootTop,
        bool isIntersecting,
        double sectionTop,
        double sectionBottom)
    {
        if (_disposed || rootTop is null) return;
        var top = rootTop.Value;
        if (time >= _topTime)
        {
            _atTop = isIntersecting && sectionBottom > top;
            _topTime = time;
        }

        if (time >= _aboveTime)
        {
            _above = sectionTop < top;
            _aboveTime = time;
        }
    }

    /// <summary>卸载：清掉 stuck 与后续样本资格。</summary>
    public void Dispose()
    {
        _disposed = true;
        _atTop = false;
        _above = false;
    }
}
