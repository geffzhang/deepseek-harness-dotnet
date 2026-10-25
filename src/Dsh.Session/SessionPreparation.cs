namespace Dsh.Session;

/// <summary>一次准备的所有权选项（上游 <c>SessionPreparationOptions</c>）。</summary>
/// <param name="Release">这个会话最终**没有**被发布时，释放 provider 自有状态的回调。</param>
/// <remarks>
/// 发布是否真的发生，由 provider 自己掌握：它可以在发布成功时就把状态换成别的形状，
/// 于是这里的回调变成空操作。
/// </remarks>
public sealed record SessionPreparationOptions(Action? Release = null);

/// <summary>一个尚未发布的会话，以及让它可以继续被使用的那份 provider 状态（上游 <c>preparation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是一个"作用域出口"，不是"容器"。</b> 上游落成 <c>Symbol.dispose</c>，
/// 语义是"我离开这个 <c>using</c> 时，如果没人把会话发布出去，就把准备好的状态放掉"。
/// 本仓落成 <see cref="IDisposable"/>：C# 的 <c>using</c> 就是同一件事。
/// </para>
/// <para>
/// <b>释放是一次性的，且只有一次。</b> 重复释放不重复调 <c>Release</c>——
/// provider 的释放通常是"从缓存里摘掉 / 关掉一条连接"，跑两遍在好的情况下是空操作，
/// 在坏的情况下会摘掉**别人的**那一份。
/// </para>
/// <para>
/// <b>同步而不是异步。</b> 上游的 <c>Symbol.dispose</c> 也是同步的。理由同上：
/// 这些动作都是"从字典里删一项"，为它们引入 <c>IAsyncDisposable</c> 只会让
/// 调用方的 <c>using</c> 变成 <c>await using</c>，把同步的失败点变成任务。
/// </para>
/// </remarks>
public sealed class SessionPreparation : IDisposable
{
    private readonly Action? _release;
    private bool _released;

    /// <summary>用于装配与发布的那个确切会话。</summary>
    public Session Session { get; }

    private SessionPreparation(Session session, SessionPreparationOptions options)
    {
        Session = session;
        _release = options.Release;
    }

    /// <summary>把一个未发布的会话包进一次准备生命周期。</summary>
    /// <param name="session">确切的未发布会话。</param>
    /// <param name="options">可选的 provider 释放行为。</param>
    /// <returns>发布或回滚之后被释放的准备。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    public static SessionPreparation Create(Session session, SessionPreparationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        return new SessionPreparation(session, options ?? new SessionPreparationOptions());
    }

    /// <summary>当调用方离开这个准备时，释放一次 provider 状态。</summary>
    /// <remarks>幂等：第二次调用什么都不做。</remarks>
    public void Dispose()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        _release?.Invoke();
    }
}
