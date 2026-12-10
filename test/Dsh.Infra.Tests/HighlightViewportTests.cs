namespace Dsh.Infra.Tests;

public class HighlightViewportTests
{
    private sealed class FakeObserver : IHighlightViewportObserver
    {
        public readonly List<string> Observed = [];
        public readonly List<string> Unobserved = [];
        public bool Disconnected;

        public void Observe(HighlightViewportEntry entry) => Observed.Add(entry.Id);
        public void Unobserve(HighlightViewportEntry entry) => Unobserved.Add(entry.Id);
        public void Disconnect() => Disconnected = true;
    }

    private static HighlightViewport WithObserver(out FakeObserver observer)
    {
        var made = new FakeObserver();
        observer = made;
        return new HighlightViewport(() => made);
    }

    [Fact]
    public void T875ActivatesOnlyIntersectingBlocksOnce()
    {
        var viewport = WithObserver(out var observer);
        var calls = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in new[] { "a", "b", "c" })
        {
            viewport.Observe(id, () => calls[id] = calls.GetValueOrDefault(id) + 1);
        }
        Assert.Equal(3, observer.Observed.Count);
        Assert.Equal(0, viewport.Activations);

        viewport.Intersect(("a", true), ("b", true), ("c", false));
        Assert.Equal(2, viewport.Activations);
        Assert.Equal(1, calls["a"]);
        Assert.Equal(1, calls["b"]);
        Assert.False(calls.ContainsKey("c"));
        Assert.Equal(new[] { "a", "b" }, observer.Unobserved);
        Assert.Equal(1, viewport.PendingCount);

        // 再次相交不重复激活，已经永久移出观察集合。
        viewport.Intersect(("a", true), ("b", true));
        Assert.Equal(2, viewport.Activations);
        Assert.Equal(1, calls["a"]);
    }

    [Fact]
    public void T876UnsubscribedBlockNeverActivatesAndUnsubscribeIsIdempotent()
    {
        var viewport = WithObserver(out var observer);
        var calls = 0;
        var unsubscribe = viewport.Observe("code", () => calls += 1);
        viewport.Observe("other", () => { });

        unsubscribe();
        unsubscribe();
        Assert.Equal(new[] { "code" }, observer.Unobserved);
        Assert.Equal(1, viewport.PendingCount);
        Assert.False(observer.Disconnected);

        viewport.Intersect(("code", true));
        Assert.Equal(0, calls);
        Assert.Equal(0, viewport.Activations);
    }

    [Fact]
    public void T877ReleasesSharedObserverAfterLastPendingUnmounts()
    {
        var viewport = WithObserver(out var observer);
        var first = viewport.Observe("a", () => { });
        var second = viewport.Observe("b", () => { });

        Assert.Equal(1, viewport.CreatedObservers);
        Assert.False(viewport.ObserverReleased);
        first();
        Assert.False(observer.Disconnected);
        Assert.False(viewport.ObserverReleased);

        second();
        Assert.True(observer.Disconnected);
        Assert.True(viewport.ObserverReleased);
        // 释放后再次注册会创建新的共享观察器，但不会被多个元素同时持有旧实例。
        viewport.Observe("c", () => { });
        Assert.Equal(2, viewport.CreatedObservers);
    }

    [Fact]
    public void T878WithoutObserverActivatesImmediately()
    {
        var created = 0;
        var viewport = new HighlightViewport(() => { created += 1; return null; });
        var calls = 0;
        var unsubscribe = viewport.Observe("code", () => calls += 1);

        Assert.Equal(1, calls);
        Assert.Equal(1, viewport.Activations);
        Assert.Equal(0, viewport.PendingCount);
        Assert.True(viewport.ObserverReleased);
        unsubscribe();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T879NonIntersectingEntriesLeaveStateUntouched()
    {
        var viewport = WithObserver(out var observer);
        var calls = 0;
        viewport.Observe("code", () => calls += 1);

        viewport.Intersect(("code", false), ("missing", true));
        Assert.Equal(0, calls);
        Assert.Equal(0, viewport.Activations);
        Assert.Equal(1, viewport.PendingCount);
        Assert.Empty(observer.Unobserved);
        Assert.False(observer.Disconnected);
    }
}
