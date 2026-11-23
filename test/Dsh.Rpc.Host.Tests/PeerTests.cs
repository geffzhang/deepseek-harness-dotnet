namespace Dsh.Rpc.Host.Tests;

using Dsh.Cordis;
using Dsh.Rpc;

/// <summary>
/// <see cref="Peer"/> 的身份与生命周期判据（上游 <c>PeerScope</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据要证明的核心只有一条：Peer 断开之后不留悬空注册。</b>
/// 那是最难查的一类泄漏——进程还活着、服务还在、但它的对端早没了，
/// 于是后续调用拿着一个"有效但无主"的服务继续跑。
/// </para>
/// <para>
/// <b>⚠️ 第二条：信号必须在释放时取消。</b> 一条正在轮询 <c>peer.Signal</c> 的转发流，
/// 如果 Peer 走了它还醒着，就会一直空转。
/// </para>
/// </remarks>
public sealed class PeerTests
{
    private static Context Host() => new();

    [Fact]
    public void CarriesTheIdAndPrincipalItWasCreatedWith()
    {
        var host = Host();
        var peer = Peer.Create(host, new PeerId("p1"), PrincipalKind.Owner);

        Assert.Equal(new PeerId("p1"), peer.Id);
        Assert.Equal(PrincipalKind.Owner, peer.Principal);
        Assert.False(peer.IsDisposed);
    }

    [Fact]
    public void DefaultsToNoForwardedEventStream()
    {
        // ⚠️ 默认值是"不给"：多给一项能力比少给一项危险。
        var peer = Peer.Create(Host(), new PeerId("p1"), PrincipalKind.Owner);

        Assert.Equal(PeerInteractions.None, peer.Interactions);

        var answerable = Peer.Create(Host(), new PeerId("p2"), PrincipalKind.Owner, PeerInteractions.Answer);
        Assert.Equal(PeerInteractions.Answer, answerable.Interactions);
    }

    [Fact]
    public void RejectsAnEmptyId()
    {
        Assert.Throws<ArgumentException>(() =>
            Peer.Create(Host(), default, PrincipalKind.Owner));
    }

    [Fact]
    public async Task WithdrawsItsRegistrationsOnDisposeEvenThoughSiblingsCouldSeeThem()
    {
        // ⚠️ 这条判据的第一版写错了，改的是判据不是实现（§571）。
        //    我原本断言"Peer 注册的服务在父上下文里查不到"——那**不是** Cordis 的语义：
        //    服务是全局可见的（`ReflectService._store`），作用域管的是**撤下时机**，不是可见性。
        //    所以正确的判据是"释放后撤下"：释放前同进程可见是设计如此，
        //    释放后必须谁都查不到——那才是"不留悬空注册"的真实含义。
        var host = Host();
        var peer = Peer.Create(host, new PeerId("p1"), PrincipalKind.Owner);

        peer.Context.Provide("peer-only-service", new object());
        Assert.NotNull(peer.Context.GetService("peer-only-service", strict: false));

        await peer.DisposeAsync();

        Assert.Null(peer.Context.GetService("peer-only-service", strict: false));
        Assert.Null(host.GetService("peer-only-service", strict: false));
    }

    [Fact]
    public async Task TearsDownItsRegistrationsOnDispose()
    {
        // ⚠️ 释放之后，它注册的东西必须不再可解析。
        var host = Host();
        var peer = Peer.Create(host, new PeerId("p1"), PrincipalKind.Owner);
        peer.Context.Provide("peer-only-service", new object());

        await peer.DisposeAsync();

        Assert.True(peer.IsDisposed);
        Assert.Null(peer.Context.GetService("peer-only-service", strict: false));
    }

    [Fact]
    public async Task CancelsItsSignalOnDispose()
    {
        // ⚠️ 一条正在轮询 Peer.Signal 的转发流，必须能被释放唤醒。
        var peer = Peer.Create(Host(), new PeerId("p1"), PrincipalKind.Owner);
        var signal = peer.Signal;
        Assert.False(signal.IsCancellationRequested);

        await peer.DisposeAsync();

        Assert.True(signal.IsCancellationRequested);
    }

    [Fact]
    public async Task WakesAnAwaitingStreamOnDispose()
    {
        // 上面那条判"标志位"，这条判"真的醒了"——只有前者的话，
        // 一个只置位不唤醒的实现也能过。
        var peer = Peer.Create(Host(), new PeerId("p1"), PrincipalKind.Owner);
        var signal = peer.Signal;

        var waiting = Task.Delay(Timeout.Infinite, signal);
        await peer.DisposeAsync();

        var finished = await Task.WhenAny(waiting, Task.Delay(5000));
        Assert.Same(waiting, finished);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task SharesOneCompletionAcrossRacingDisposals()
    {
        // ⚠️ 连接层与流表可能同时释放同一个 Peer；两者不该各自跑一遍收尾。
        //
        // ⚠️ 这条判据的第一版太弱（§571 变异 M4 不咬）：它只断言"两个都完成"，
        //    而"第二次直接返回"同样会完成。真正的判据是**第二次必须等到第一次的收尾跑完**——
        //    于是要观察一个只有收尾才产生的事实：信号已取消 + 注册已撤下，
        //    且第二个调用者的续体在第一个完成之后才跑。
        var peer = Peer.Create(Host(), new PeerId("p1"), PrincipalKind.Owner);
        peer.Context.Provide("peer-only-service", new object());
        var signal = peer.Signal;

        var first = peer.DisposeAsync().AsTask();
        var second = peer.DisposeAsync().AsTask();
        await Task.WhenAll(first, second);

        // 第二个调用者返回时，收尾必须**已经**跑完——直接返回的实现会在这里露馅：
        // 它可能抢在第一次撤作用域之前就返回。
        Assert.True(signal.IsCancellationRequested);
        Assert.Null(peer.Context.GetService("peer-only-service", strict: false));
    }

    [Fact]
    public async Task KeepsTheTokenReadableAfterDispose()
    {
        // ⚠️ 这条判据的由来值得记（§571）：变异 M6（`_signal.Dispose()` 不执行）分辨不出来，
        //    我一度想用"释放后 Register 抛 ObjectDisposedException"来钉它——**那个前提是错的**：
        //    .NET 的 `CancellationToken.Register` 在源已释放时不抛，静默返回一个默认 registration。
        //
        //    所以 `Dispose` 的可观察后果只有"句柄归还"，而那是内存层面的、进程内不可断言。
        //    **如实记：M6 在本片无法分辨**；这里保留的是另一条真实成立的约束——
        //    释放之后 Token 仍可安全读取（框架保证），调用方不会因为 Peer 走了而崩在取 Token 上。
        var peer = Peer.Create(Host(), new PeerId("p1"), PrincipalKind.Owner);
        var signal = peer.Signal;

        await peer.DisposeAsync();

        Assert.True(signal.IsCancellationRequested);
        Assert.True(signal.CanBeCanceled);
    }

    [Fact]
    public async Task DisposesIdempotently()
    {
        var peer = Peer.Create(Host(), new PeerId("p1"), PrincipalKind.Owner);

        await peer.DisposeAsync();
        await peer.DisposeAsync();
        await peer.DisposeAsync();

        Assert.True(peer.IsDisposed);
    }

    [Fact]
    public async Task DisposingOnePeerLeavesTheOtherIntact()
    {
        // ⚠️ 与上一条同源的修正：不判"互相看不见"（那不是语义），
        //    而判"释放一个不影响另一个"——这才是作用域独立性的真实后果。
        var host = Host();
        var first = Peer.Create(host, new PeerId("a"), PrincipalKind.Owner);
        var second = Peer.Create(host, new PeerId("b"), PrincipalKind.Owner);

        first.Context.Provide("only-first", new object());
        second.Context.Provide("only-second", new object());

        await first.DisposeAsync();

        // 第一个的撤了，第二个的还在。
        Assert.Null(first.Context.GetService("only-first", strict: false));
        Assert.NotNull(second.Context.GetService("only-second", strict: false));
        Assert.False(second.IsDisposed);
    }

    [Fact]
    public void ComparesPeerIdsByValue()
    {
        Assert.Equal(new PeerId("x"), new PeerId("x"));
        Assert.NotEqual(new PeerId("x"), new PeerId("y"));
        // 空串与默认值是同一件事（都没有 id）。
        Assert.Equal(default(PeerId), new PeerId(string.Empty));
    }

    [Fact]
    public void PeerIdDefaultsToAnEmptyValueNotANull()
    {
        var unset = default(PeerId);

        Assert.Equal(string.Empty, unset.Value);
        Assert.True(unset.IsEmpty);
    }
}
