namespace Dsh.Rpc.Host;

using Dsh.Cordis;
using Dsh.Rpc;

/// <summary>
/// 一个被接进来的连接对端（上游 <c>typert/protocol</c> 的 <c>PeerScope</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它是一份"连接会话"，不是一次调用。</b> 一个 Peer 上可以跑多条逻辑流、
/// 多次 RPC 调用；它自己的生命周期由连接层决定（连上来 → 断开 → 释放）。
/// </para>
/// <para>
/// <b>⚠️ 五个成员各自回答一个问题，缺一个都会让某条路径无从落地：</b>
/// </para>
/// <list type="bullet">
/// <item><see cref="Id"/>——谁。诊断与日志的锚点。</item>
/// <item><see cref="Context"/>——它注册的东西住哪儿。**这是释放语义的载体**（见下）。</item>
/// <item><see cref="Principal"/>——它被允许做什么。授权层只读这个。</item>
/// <item><see cref="Signal"/>——它结束了吗。流要说"为这个 Peer 说话的流随它一起结束"。</item>
/// <item><see cref="Interactions"/>——它能不能收转发事件。注意这**不授予业务权限**。</item>
/// </list>
/// <para>
/// <b>⚠️ 为什么 <see cref="Context"/> 必须是"可独立释放的作用域"。</b>
/// 上游注释：*"Connection-lifetime registrations; disposed with the Peer."*
/// 本仓用 <see cref="Context.Inject"/> 建一个**独立 Fiber** 来承载：用它 <c>Provide</c>
/// 的一切会在 <see cref="DisposeAsync"/> 时撤下。**若复用父上下文，Peer 断开后会留下
/// 悬空的服务注册**——那是最难查的一类泄漏：进程还活着、服务还在、但它的对端早没了。
/// </para>
/// </remarks>
public sealed class Peer : IAsyncDisposable
{
    private readonly Fiber _fiber;
    private readonly CancellationTokenSource _signal;

    // ⚠️ 缓存 token，不每次读 `_signal.Token`。
    //    `CancellationTokenSource.Dispose()` 之后再读 `.Token` 会抛 ObjectDisposedException，
    //    而**释放之后探"这个 Peer 还能用吗"恰恰是最需要读它的时刻**（`WireStream.AssertPeerLive`）。
    //    CancellationToken 是 struct，复制一份无副作用。
    private readonly CancellationToken _signalToken;
    private readonly TaskCompletionSource _quiesced =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    private Peer(
        PeerId id,
        Context context,
        Fiber fiber,
        PrincipalKind principal,
        GuestPrincipal? guest,
        PeerInteractions interactions,
        CancellationTokenSource signal)
    {
        Id = id;
        Context = context;
        _fiber = fiber;
        Principal = principal;
        Guest = guest;
        Interactions = interactions;
        _signal = signal;
        _signalToken = signal.Token;
    }

    /// <summary>这个 Peer 的身份。</summary>
    public PeerId Id { get; }

    /// <summary>连接生命周期的作用域：用它注册的一切随 Peer 释放。</summary>
    public Context Context { get; }

    /// <summary>创建时固定的调用方身份；**没有任何线上字段能设置它**。</summary>
    /// <remarks>
    /// 上游注释：*"Caller identity fixed at creation by in-process Host code; no wire field can
    /// set it."* 这条是安全性的根：如果身份能从线路上设置，对端就能自称 owner。
    /// </remarks>
    public PrincipalKind Principal { get; }

    /// <summary>Authenticated guest attribution; absent on an owner peer.</summary>
    public GuestPrincipal? Guest { get; }

    /// <summary>这个 Peer 是否可开一条转发事件流。</summary>
    /// <remarks>
    /// <b>⚠️ 这不授予业务权限。</b> 上游注释：*"Whether the Peer may open a forwarded-event
    /// stream; this does not grant business permissions."* 两件事的层次不同：
    /// 这个说的是"载具允许它订阅事件"，业务权限由 <see cref="Principal"/> 那条路判。
    /// </remarks>
    public PeerInteractions Interactions { get; }

    /// <summary>Peer 被释放时取消；为这个 Peer 说话的流随它一起结束。</summary>
    public CancellationToken Signal => _signalToken;

    /// <summary>是否已经释放。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// 创建一个 Peer。
    /// </summary>
    /// <param name="host">承接它的父上下文（通常是 Host 的根）。</param>
    /// <param name="id">对端身份。</param>
    /// <param name="principal">调用方身份。</param>
    /// <param name="interactions">是否允许转发事件流；省略时**不允许**。</param>
    /// <returns>已就绪的 Peer。</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/> 是默认值。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ <paramref name="interactions"/> 的默认值是 <see cref="PeerInteractions.None"/>。</b>
    /// 上游的形状里它是必填的 <c>'answer' | 'none'</c>；本仓给"不给"作为默认，
    /// 因为**多给一项能力比少给一项危险**——忘了传就该是"不给"。
    /// </para>
    /// <para>
    /// <b>⚠️ 用 <see cref="Context.Inject"/> 而不是 <see cref="Context.Extend"/>。</b>
    /// 后者共享父 <see cref="Fiber"/>，于是这个 Peer 注册的东西**无法单独撤下**——
    /// 那正是要避免的泄漏。`Inject` 建的是独立 Fiber，可以精确释放。
    /// </para>
    /// </remarks>
    public static Peer Create(
        Context host,
        PeerId id,
        PrincipalKind principal,
        PeerInteractions interactions = PeerInteractions.None)
    {
        if (principal == PrincipalKind.Guest)
        {
            throw new ArgumentException("use CreateGuest to supply a guest identity", nameof(principal));
        }

        return CreateCore(host, id, principal, null, interactions);
    }

    /// <summary>Create a peer for a guest already authenticated by the host.</summary>
    public static Peer CreateGuest(Context host, PeerId id, GuestPrincipal guest,
        PeerInteractions interactions = PeerInteractions.None)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return CreateCore(host, id, PrincipalKind.Guest, guest, interactions);
    }

    private static Peer CreateCore(Context host, PeerId id, PrincipalKind principal,
        GuestPrincipal? guest, PeerInteractions interactions)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (id.IsEmpty)
        {
            throw new ArgumentException("a Peer must have a non-empty id", nameof(id));
        }

        // 先建信号：它要在整个连接期都有效，且释放时必须能唤醒所有等待者。
        var signal = new CancellationTokenSource();

        // 独立 Fiber 承载连接期注册。回调里什么都不做——注册由调用方随后通过
        // peer.Context 完成；这里要的只是"一个可独立释放的作用域"。
        var fiber = host.Inject(
            inject: new Dictionary<string, object?>(StringComparer.Ordinal),
            callback: static (_, _) => Effect.None.Instance,
            name: $"peer:{id.Value}");

        return new Peer(id, fiber.Ctx, fiber, principal, guest, interactions, signal);
    }

    /// <summary>
    /// 释放这个 Peer：撤下它注册的一切、取消它的信号、等在途的收尾跑完。
    /// </summary>
    /// <returns>作用域静止之后完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 顺序有意：先取消信号，再撤作用域。</b> 反过来的话，一条正卡在
    /// "等 Peer 结束"上的流会先看到自己的服务被撤掉，于是收尾时读到
    /// 一个已失效的服务——**"边撤边用"是最难查的收尾竞态**。
    /// </para>
    /// <para>
    /// <b>⚠️ 竞态调用共享同一次完成</b>（上游：*"racing calls share one completion"*）。
    /// 连接层与流表的关闭路径可能同时释放同一个 Peer，两者不该各自跑一遍收尾。
    /// </para>
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            // 已经有人开始释放了：等它的完成，不重复跑一遍。
            await _quiesced.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            // ① 先取消：让所有"为这个 Peer 说话的流"立刻醒来。
            await _signal.CancelAsync().ConfigureAwait(false);

            // ② 再撤作用域：连接期的注册在这里失效。
            await _fiber.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _signal.Dispose();
            // 即使中途抛了，也要让并发的第二个调用者走掉——否则它会永远等下去。
            _quiesced.TrySetResult();
        }
    }
}

/// <summary>一个 Peer 是否可开转发事件流（上游 <c>interactions: 'answer' | 'none'</c>）。</summary>
/// <remarks>
/// <b>⚠️ 与业务权限无关。</b> 见 <see cref="Peer.Interactions"/> 的说明。
/// </remarks>
public enum PeerInteractions
{
    /// <summary>不允许转发事件流（默认）。</summary>
    None,

    /// <summary>允许。</summary>
    Answer,
}
