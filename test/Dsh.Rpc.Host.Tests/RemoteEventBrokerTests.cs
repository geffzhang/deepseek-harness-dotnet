namespace Dsh.Rpc.Host.Tests;

using System.Runtime.CompilerServices;
using Dsh.Rpc.Host;

/// <summary>
/// 转发事件：ready/emit 帧、waterfall 三态回执与源撤销。
/// </summary>
public sealed class RemoteEventBrokerTests
{
    [Fact]
    public async Task T2480ReadyComesFirstAndBroadcastReachesEveryClient()
    {
        var broker = new RemoteEventBroker();
        using var registration = broker.Register("/home", EmptySource);
        await using var c1 = broker.Open("c1", true).GetAsyncEnumerator();
        await using var c2 = broker.Open("c2", true).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(c1));
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(c2));

        broker.Broadcast("fixture/changed", "[\"settings\"]");

        var emit1 = Assert.IsType<RemoteEventEmitFrame>(await NextAsync(c1));
        var emit2 = Assert.IsType<RemoteEventEmitFrame>(await NextAsync(c2));
        Assert.Equal("fixture/changed", emit1.Event);
        Assert.Equal("[\"settings\"]", emit2.ArgsJson);
    }

    [Fact]
    public async Task T2481OnlyOneForwardedEventSourceMayBeRegistered()
    {
        var broker = new RemoteEventBroker();
        using var first = broker.Register("/home", EmptySource);

        Assert.Throws<InvalidOperationException>(() => broker.Register("/other", EmptySource));
    }

    [Fact]
    public async Task T2482WithdrawingTheSourceEndsEveryClientStream()
    {
        var broker = new RemoteEventBroker();
        var registration = broker.Register("/home", EmptySource);
        await using var c1 = broker.Open("c1", true).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(c1));

        registration.Dispose();

        Assert.False(await MoveAsync(c1));
        Assert.Null(broker.Home);
    }

    [Fact]
    public async Task T2483FirstClientResultWinsAndLateAnswersAreNoOps()
    {
        var broker = new RemoteEventBroker();
        using var registration = broker.Register("/home", EmptySource);
        await using var c1 = broker.Open("c1", true).GetAsyncEnumerator();
        await using var c2 = broker.Open("c2", true).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(c1));
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(c2));

        var task = broker.WaterfallAsync("fixture/ask", "agent-1", "{}");
        var w1 = Assert.IsType<RemoteEventWaterfallFrame>(await NextAsync(c1));
        var w2 = Assert.IsType<RemoteEventWaterfallFrame>(await NextAsync(c2));
        Assert.Equal(w1.EventId, w2.EventId);

        broker.Answer("c1", w1.EventId, RemoteEventAnswer.Result("\"allowed\""));

        Assert.Equal("\"allowed\"", (await task).ValueJson);
        var cancel = Assert.IsType<RemoteEventCancelFrame>(await NextAsync(c2));
        Assert.Equal(w1.EventId, cancel.EventId);
        broker.Answer("c2", w1.EventId, RemoteEventAnswer.Result("\"late\""));
        Assert.Equal("\"allowed\"", (await task).ValueJson);
    }

    [Fact]
    public async Task T2484NextDelegatesOnlyAfterEveryDeliveryStepsAside()
    {
        var broker = new RemoteEventBroker();
        using var registration = broker.Register("/home", EmptySource);
        await using var c1 = broker.Open("c1", true).GetAsyncEnumerator();
        await using var c2 = broker.Open("c2", true).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(c1));
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(c2));

        var task = broker.WaterfallAsync("fixture/ask", "agent-1", "{}");
        var w1 = Assert.IsType<RemoteEventWaterfallFrame>(await NextAsync(c1));
        _ = Assert.IsType<RemoteEventWaterfallFrame>(await NextAsync(c2));

        broker.Answer("c1", w1.EventId, RemoteEventAnswer.Next);
        Assert.False(task.IsCompleted);

        broker.Answer("c2", w1.EventId, RemoteEventAnswer.Next);
        Assert.Equal("next", (await task).Kind);
    }

    [Fact]
    public async Task T2485APendingWaterfallIsReplayedToANewOwnerGeneration()
    {
        var broker = new RemoteEventBroker();
        using var registration = broker.Register("/home", EmptySource);
        using var cts = new CancellationTokenSource();
        var first = broker.Open("old", true, cts.Token).GetAsyncEnumerator();
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(first));

        var task = broker.WaterfallAsync("fixture/ask", "agent-1", "{}");
        var original = Assert.IsType<RemoteEventWaterfallFrame>(await NextAsync(first));
        cts.Cancel();
        await first.DisposeAsync();

        await using var replacement = broker.Open("new", true).GetAsyncEnumerator();
        // 上游把 pending 重放进队列后才 ready，所以重放的 waterfall 先到。
        var replayed = Assert.IsType<RemoteEventWaterfallFrame>(await NextAsync(replacement));
        Assert.IsType<RemoteEventReadyFrame>(await NextAsync(replacement));
        Assert.Equal(original.EventId, replayed.EventId);

        broker.Answer("new", replayed.EventId, RemoteEventAnswer.Result("\"ok\""));
        Assert.Equal("\"ok\"", (await task).ValueJson);
    }

    [Fact]
    public async Task T2486AnUnregisteredBrokerRefusesToOpenAStream()
    {
        var broker = new RemoteEventBroker();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in broker.Open("c1", true))
            {
            }
        });
    }

    private static async IAsyncEnumerable<RemoteEventDispatch> EmptySource([EnumeratorCancellation] CancellationToken signal)
    {
        await Task.CompletedTask;
        yield break;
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
