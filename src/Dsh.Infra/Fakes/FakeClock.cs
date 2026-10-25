namespace Dsh.Infra.Fakes;

/// <summary>
/// 可手动推进的时钟。
/// </summary>
/// <remarks>
/// <para>
/// <b>默认不真的等待。</b> <see cref="DelayAsync"/> 把请求记录进
/// <see cref="Delays"/> 后立即完成——测试断言的是"它请求等多久"，不是"它真的等了多久"。
/// 后者会让测试又慢又飘，而且无法断言语义（只能断言"至少等了 90ms"，那不是行为）。
/// </para>
/// <para>
/// <see cref="AutoAdvance"/> 默认关闭。打开后每次 <see cref="DelayAsync"/> 会同时推进时钟，
/// 适合"用墙钟算耗时"的代码；但对只关心请求的测试，自动推进会让他们误以为时间真的过去了。
/// </para>
/// </remarks>
public sealed class FakeClock : IClock
{
    private DateTimeOffset _utcNow;
    private TimeSpan _monotonic;

    /// <summary>创建假时钟。</summary>
    /// <param name="start">初始墙钟时间；默认 2020-01-01T00:00:00Z（固定值，保证可复现）。</param>
    public FakeClock(DateTimeOffset? start = null)
    {
        _utcNow = start ?? new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <inheritdoc />
    public DateTimeOffset UtcNow => _utcNow;

    /// <inheritdoc />
    public TimeSpan MonotonicNow => _monotonic;

    /// <summary>是否在 <see cref="DelayAsync"/> 时自动推进时钟。</summary>
    public bool AutoAdvance { get; init; }

    /// <summary>被请求过的等待，按请求顺序。</summary>
    public List<TimeSpan> Delays { get; } = [];

    /// <summary>推进时钟。</summary>
    /// <param name="delta">推进量；负数会抛。</param>
    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            // 假时钟不允许倒退：允许了就会让"单调时钟"这个词失去意义，
            // 而想验"时钟回跳时会不会出错"的测试应当自己造一个新的时钟。
            throw new ArgumentOutOfRangeException(nameof(delta), delta, "a clock cannot move backwards");
        }

        _utcNow += delta;
        _monotonic += delta;
    }

    /// <inheritdoc />
    public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Delays.Add(delay);
        if (AutoAdvance && delay > TimeSpan.Zero)
        {
            Advance(delay);
        }

        return ValueTask.CompletedTask;
    }
}
