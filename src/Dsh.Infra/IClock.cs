namespace Dsh.Infra;

/// <summary>
/// 时间的唯一来源。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么有两个时间。</b> <see cref="UtcNow"/> 是墙钟，用来打时间戳；
/// <see cref="MonotonicNow"/> 是单调时钟，用来算间隔。两者不能混用：
/// 墙钟会因为校时、夏令时、闰秒往回跳，用它算"过了多久"会得到负数或荒谬的间隔。
/// 上游 dsh 里同样区分（ISO 时间戳 vs 采样计时）。
/// </para>
/// <para>
/// <b>为什么有 <see cref="DelayAsync"/>。</b> 如果只提供"读时间"，重试退避之类的东西就只能
/// 真的去睡；测试要么慢，要么依赖真实时间。把等待也变成可注入的，测试才能断言
/// "它请求等多久"，而不是"它真的等了多久"。
/// </para>
/// </remarks>
public interface IClock
{
    /// <summary>当前的墙钟时间（UTC）。</summary>
    DateTimeOffset UtcNow { get; }

    /// <summary>
    /// 单调递增的时间读数，单位由实现自行决定，<b>只保证不倒退</b>。
    /// </summary>
    /// <remarks>
    /// 用它算间隔（<c>after - before</c>），不要用它的绝对值做任何展示。
    /// </remarks>
    TimeSpan MonotonicNow { get; }

    /// <summary>等待一段时间。</summary>
    /// <param name="delay">等待时长；零或负数应立即完成。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>等待完成或被取消。</returns>
    ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default);
}
