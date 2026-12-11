namespace Dsh.Desktop.Host.Tests;

using Dsh.Ai;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// DesktopSession 的实时事件流：回合中途可读、按序不重不漏、会话隔离、取消与异常收口、历史重放。
/// </summary>
public sealed class DesktopSessionStreamTests
{
    [Fact]
    public async Task T2495FirstTextDeltaIsReadableBeforeTheTurnCompletes()
    {
        using var fixture = FileSystemFixture.Create("dsh-stream-first-delta");
        var adapter = new GatedEchoAdapter();
        var session = CreateSession(fixture.Root, fixture.PathOf("config.json"), adapter);

        await using var reader = session.StreamAsync(replayHistory: false).GetAsyncEnumerator();
        var firstTask = ReadFirstDeltaAsync(reader, "early");
        var send = session.SendAsync("hi");

        var first = await firstTask.WaitAsync(TimeSpan.FromSeconds(10));
        if (first.Event is not DesktopTurnEvent.TextDelta delta)
        {
            throw new InvalidOperationException($"expected TextDelta, got {first.Event}");
        }

        Assert.Equal("early", delta.Text);
        Assert.True(first.Sequence > 0);
        Assert.False(send.IsCompleted, "首个 TextDelta 必须在回合收敛前就到达订阅者");

        adapter.Release();
        await send.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task T2496EachSessionGetsItsOwnOrderedUniqueStream()
    {
        using var fixture = FileSystemFixture.Create("dsh-stream-isolation");
        var config = fixture.PathOf("config.json");
        var state = DesktopBoot.RunWorkspace(
            [DesktopBoot.WorkspaceArgument, fixture.Root, DesktopBoot.ConfigArgument, config],
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", new EchoingAdapter())] },
            provider: "mock",
            model: "mock");
        Assert.False(state.Status.HasError, state.Status.Error);
        var workspace = state.Workspace ?? throw new InvalidOperationException("successful boot has no workspace");

        var first = workspace.Current;
        var second = workspace.Create();
        var firstSeen = new List<DesktopStreamEvent>();
        var secondSeen = new List<DesktopStreamEvent>();
        using var firstSub = first.Subscribe(firstSeen.Add, replayHistory: false);
        using var secondSub = second.Subscribe(secondSeen.Add, replayHistory: false);

        await Task.WhenAll(first.SendAsync("alpha"), second.SendAsync("beta"));

        AssertSeenOnly(firstSeen, "alpha", "beta");
        AssertSeenOnly(secondSeen, "beta", "alpha");
        AssertSequences(firstSeen, first.Timeline());
        AssertSequences(secondSeen, second.Timeline());
    }

    [Fact]
    public async Task T2497CancellationEndsThatSubscriptionOnly()
    {
        using var fixture = FileSystemFixture.Create("dsh-stream-cancel");
        var adapter = new TwoDeltaGatedAdapter();
        var session = CreateSession(fixture.Root, fixture.PathOf("config.json"), adapter);

        var seen = new List<DesktopStreamEvent>();
        var completed = 0;
        using var cts = new CancellationTokenSource();
        using var subscription = session.Subscribe(
            seen.Add,
            onCompleted: () => Interlocked.Increment(ref completed),
            replayHistory: false,
            cancellationToken: cts.Token);

        var send = session.SendAsync("hi");
        await WaitUntilAsync(() => seen.Any(e => e.Event is DesktopTurnEvent.TextDelta { Text: "one" }));
        var countAtCancel = seen.Count;
        cts.Cancel();
        adapter.Release();
        await send.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(countAtCancel, seen.Count);
        Assert.DoesNotContain(seen, e => e.Event is DesktopTurnEvent.TextDelta { Text: "two" });
        Assert.Equal(1, Volatile.Read(ref completed));
        Assert.True(session.Events().Count(e => e is DesktopTurnEvent.TextDelta) >= 2,
            "取消订阅不能把发布方或其它订阅者一起停掉");
    }

    [Fact]
    public async Task T2498AThrowingSubscriberIsDetachedWithoutBreakingOtherSubscribers()
    {
        using var fixture = FileSystemFixture.Create("dsh-stream-throwing");
        var session = CreateSession(
            fixture.Root, fixture.PathOf("config.json"), new EchoingAdapter());

        var badCalls = 0;
        var errors = new List<Exception>();
        var healthy = new List<DesktopStreamEvent>();
        using var bad = session.Subscribe(
            _ =>
            {
                if (Interlocked.Increment(ref badCalls) == 1) throw new InvalidOperationException("boom");
            },
            onError: errors.Add,
            replayHistory: false);
        using var good = session.Subscribe(healthy.Add, replayHistory: false);

        await session.SendAsync("hi");

        Assert.Equal(1, Volatile.Read(ref badCalls));
        var error = Assert.Single(errors);
        Assert.Equal("boom", error.Message);
        AssertSequences(healthy, session.Timeline());
    }

    [Fact]
    public async Task T2499HistorySnapshotReplaysOnceAndThenContinuesLive()
    {
        using var fixture = FileSystemFixture.Create("dsh-stream-replay");
        var session = CreateSession(
            fixture.Root, fixture.PathOf("config.json"), new EchoingAdapter());

        await session.SendAsync("first");
        var replayed = new List<DesktopStreamEvent>();
        using var subscription = session.Subscribe(replayed.Add);

        AssertSequences(replayed, session.Timeline());
        Assert.Contains(replayed, e => e.Event is DesktopTurnEvent.UserText { Text: "first" });

        await session.SendAsync("second");
        AssertSequences(replayed, session.Timeline());
        Assert.Single(replayed, e => e.Event is DesktopTurnEvent.UserText { Text: "first" });
        Assert.Single(replayed, e => e.Event is DesktopTurnEvent.UserText { Text: "second" });
    }

    [Fact]
    public async Task T2500CancelledTurnPublishesACanceledTerminalEvent()
    {
        using var fixture = FileSystemFixture.Create("dsh-stream-turn-cancel");
        var adapter = new TwoDeltaGatedAdapter();
        var session = CreateSession(fixture.Root, fixture.PathOf("config.json"), adapter);
        using var cts = new CancellationTokenSource();

        var send = session.SendAsync("hi", cts.Token);
        await WaitUntilAsync(() => session.Events().Any(e => e is DesktopTurnEvent.TextDelta));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        adapter.Release();

        Assert.Contains(session.Events(), e => e is DesktopTurnEvent.Canceled);
        Assert.DoesNotContain(session.Events(), e => e is DesktopTurnEvent.Completed);
    }

    private static DesktopSession CreateSession(
        string root, string config, LlmAdapter adapter) =>
        DesktopBoot.RunSession(
            [DesktopBoot.WorkspaceArgument, root, DesktopBoot.ConfigArgument, config],
            new DesktopHostOptions { LlmAdapters = [new DesktopLlmAdapter("mock", adapter)] },
            provider: "mock",
            model: "mock").Session
            ?? throw new InvalidOperationException("successful boot has no session");

    private static async Task<DesktopStreamEvent> ReadFirstDeltaAsync(
        IAsyncEnumerator<DesktopStreamEvent> reader, string text)
    {
        while (await reader.MoveNextAsync())
        {
            if (reader.Current.Event is DesktopTurnEvent.TextDelta delta && delta.Text == text)
            {
                return reader.Current;
            }
        }

        throw new InvalidOperationException($"no TextDelta({text}) before the stream ended");
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("condition was not observed");
            await Task.Delay(10);
        }
    }

    private static void AssertSeenOnly(
        IReadOnlyList<DesktopStreamEvent> seen, string own, string foreign)
    {
        Assert.Contains(seen, e => e.Event is DesktopTurnEvent.UserText { Text: var text } && text == own);
        Assert.DoesNotContain(seen, e => e.Event is DesktopTurnEvent.UserText { Text: var text } && text == foreign);
    }

    private static void AssertSequences(
        IReadOnlyList<DesktopStreamEvent> seen, IReadOnlyList<DesktopStreamEvent> timeline)
    {
        Assert.Equal(timeline.Count, seen.Count);
        for (var index = 0; index < seen.Count; index++)
        {
            Assert.Equal(index + 1L, seen[index].Sequence);
            Assert.Equal(timeline[index].Event, seen[index].Event);
        }
    }

    private sealed class EchoingAdapter : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            var text = options.Messages.OfType<RequestUserInput>().Last().Content
                .OfType<TextBlock>().Last().Text;
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, text);
            yield return new BlockEndChunk(0, new TextBlock(text));
            yield return new FinishChunk(StopFinish.Instance);
        }
    }

    private sealed class GatedEchoAdapter : LlmAdapter
    {
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.TrySetResult();

        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, "early");
            await _release.Task;
            yield return new BlockEndChunk(0, new TextBlock("early"));
            yield return new FinishChunk(StopFinish.Instance);
        }
    }

    private sealed class TwoDeltaGatedAdapter : LlmAdapter
    {
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.TrySetResult();

        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, "one");
            await _release.Task;
            yield return new TextDeltaChunk(0, "two");
            yield return new BlockEndChunk(0, new TextBlock("onetwo"));
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
