namespace Dsh.Rpc.Host.Tests;

using Dsh.Cordis;
using Dsh.Rpc.Host;

/// <summary>
/// 真源接线：Cordis 事件 → 转发事件 emit 帧。
/// </summary>
public sealed class RemoteEventBridgeTests
{
    [Fact]
    public async Task T2491ACordisEmitBecomesAForwardedEmitFrame()
    {
        var ctx = new Context();
        var broker = new RemoteEventBroker();
        using var bridge = RemoteEventBridge.Install(ctx, broker, "/home");
        await using var client = broker.Open("c1", true).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(client));

        ctx.Emit("llm/adapters-updated", "openai", 2);

        var frame = Assert.IsType<RemoteEventEmitFrame>(await NextAsync(client));
        Assert.Equal("llm/adapters-updated", frame.Event);
        Assert.Equal("[\"openai\",2]", frame.ArgsJson);
        Assert.Equal("/home", broker.Home);
    }

    [Fact]
    public async Task T2492EventsOutsideTheAllowlistAreNotForwarded()
    {
        var ctx = new Context();
        var broker = new RemoteEventBroker();
        using var bridge = RemoteEventBridge.Install(ctx, broker, "/home");
        await using var client = broker.Open("c1", true).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(client));

        ctx.Emit("internal/private-change", "secret");
        ctx.Emit("commands/change", "ok");

        var frame = Assert.IsType<RemoteEventEmitFrame>(await NextAsync(client));
        Assert.Equal("commands/change", frame.Event);
        Assert.Equal("[\"ok\"]", frame.ArgsJson);
    }

    [Fact]
    public async Task T2493DisposingTheBridgeWithdrawsTheSourceAndUnsubscribes()
    {
        var ctx = new Context();
        var broker = new RemoteEventBroker();
        var bridge = RemoteEventBridge.Install(ctx, broker, "/home");
        await using var client = broker.Open("c1", true).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(client));

        bridge.Dispose();
        ctx.Emit("llm/adapters-updated", "late");

        Assert.False(await MoveAsync(client));
        Assert.Null(broker.Home);
    }

    private static async Task<RemoteEventFrame> NextAsync(
        IAsyncEnumerator<RemoteEventFrame> enumerator)
    {
        Assert.True(await MoveAsync(enumerator));
        return enumerator.Current;
    }

    private static async Task<bool> MoveAsync(
        IAsyncEnumerator<RemoteEventFrame> enumerator)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var move = enumerator.MoveNextAsync().AsTask();
        var winner = await Task.WhenAny(move, Task.Delay(Timeout.InfiniteTimeSpan, timeout.Token));
        Assert.Same(move, winner);
        return await move;
    }
}
