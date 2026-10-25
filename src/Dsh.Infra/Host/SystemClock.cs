namespace Dsh.Infra.Host;

using System.Diagnostics;

/// <inheritdoc />
/// <remarks>
/// <see cref="MonotonicNow"/> 取 <see cref="Stopwatch"/> 的时间戳：它不随系统校时改变，
/// 正好是"算间隔"需要的东西。<see cref="UtcNow"/> 取真实墙钟。
/// </remarks>
public sealed class SystemClock : IClock
{
    /// <summary>共享实例。系统时钟没有状态，共享是安全的。</summary>
    public static SystemClock Instance { get; } = new();

    /// <inheritdoc />
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public TimeSpan MonotonicNow => Stopwatch.GetElapsedTime(0);

    /// <inheritdoc />
    public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default) =>
        delay <= TimeSpan.Zero
            ? ValueTask.CompletedTask
            : new ValueTask(Task.Delay(delay, cancellationToken));
}
