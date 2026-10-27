namespace Dsh.Cli;

using Dsh.Boot.Cmdline;

/// <summary>
/// 启动器持有的"启动成功"闩（上游 <c>apps/cli/src/profile-boot.ts</c> 的 <c>createAppReady()</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的理由是"启动中失败"要压得过"外部让停"。</b> stdin 的 EOF 可能比启动完成先到；
/// 那时若直接退出，一次正在失败的启动就被改写成"正常退出 0"。所以监听器只在
/// <see cref="Commit"/> 之后才跑——失败或被外部掐掉的启动<b>永不</b>提交。
/// </para>
/// <para>
/// <b>提交之后注册的监听器立刻跑，摘除是空操作。</b> 这是"迟到者"那一侧：
/// 提交早已发生，它要求的工作本来就已经可以开始了，返回一个"能取消"的句柄是在骗人。
/// </para>
/// <para>
/// <b>提交时遍历的是快照。</b> 监听器可以在自己那一轮里再注册一个（那一个会被
/// <c>_ready</c> 立刻执行，只跑一次），也可以摘掉同批里的另一个（<b>摘不掉</b>——快照已经取走）。
/// C# 里这还是硬性的：直接遍历 <see cref="HashSet{T}"/> 时改它会抛
/// <see cref="InvalidOperationException"/>。
/// </para>
/// <para>
/// <b>两处可能在不同线程上。</b> <see cref="Commit"/> 由启动流程的续体调用，
/// <see cref="OnReady"/> 由正在挂载的插件调用；在 .NET 里这不保证同一个线程。
/// 所以集合与标志位在锁里改。<b>这一条本仓没有判据</b>（造不出稳定的交错），写在这里
/// 是因为它决定了"为什么有锁"，不是因为测过。
/// </para>
/// </remarks>
public sealed class AppReadyLatch : IAppReady
{
    private readonly Lock _gate = new();
    private readonly HashSet<Action> _listeners = [];
    private bool _ready;

    /// <summary>交给树的那一面（上游 <c>service</c>）。</summary>
    public IAppReady Service => this;

    /// <summary>启动是否已经提交。</summary>
    public bool IsCommitted
    {
        get
        {
            lock (_gate) return _ready;
        }
    }

    /// <inheritdoc />
    public IDisposable OnReady(Action listener)
    {
        ArgumentNullException.ThrowIfNull(listener);

        lock (_gate)
        {
            if (!_ready)
            {
                _listeners.Add(listener);
                return new Subscription(this, listener);
            }
        }

        // 已提交：现在就跑，返回空句柄（"取消一个已经发生过的事"没有意义）。
        listener();
        return NoSubscription.Instance;
    }

    /// <summary>提交启动成功：把攒着的监听器各跑一次。重复提交是空操作。</summary>
    /// <remarks>
    /// <b>先摘快照、再在锁外跑。</b> 监听器可能回头再注册（那时 <c>_ready</c> 已为真，立刻执行）
    /// 或者做很慢的工作，把锁握着跑等于把提交做成串行的门闩。
    /// </remarks>
    public void Commit()
    {
        Action[] pending;
        lock (_gate)
        {
            if (_ready) return;
            _ready = true;
            pending = [.. _listeners];
            _listeners.Clear();
        }

        foreach (var listener in pending) listener();
    }

    private void Unsubscribe(Action listener)
    {
        lock (_gate) _listeners.Remove(listener);
    }

    /// <summary>提交之前可以摘掉的注册句柄。</summary>
    private sealed class Subscription(AppReadyLatch owner, Action listener) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            owner.Unsubscribe(listener);
        }
    }

    /// <summary>已提交时才拿到的那只句柄：摘不掉任何东西，也不许抛。</summary>
    private sealed class NoSubscription : IDisposable
    {
        /// <summary>唯一实例（无状态）。</summary>
        internal static readonly NoSubscription Instance = new();

        public void Dispose()
        {
            // 上游这里返回的是 `() => {}`：一个空函数。什么都不做是契约的一部分。
        }
    }
}
