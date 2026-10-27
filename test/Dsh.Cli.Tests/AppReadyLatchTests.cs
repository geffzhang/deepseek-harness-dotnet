namespace Dsh.Cli.Tests;

/// <summary>
/// <see cref="AppReadyLatch"/> 的行为测试（上游 <c>apps/cli/src/profile-boot.ts</c> 的
/// <c>createAppReady()</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有这一个函数的 spec</b>（<c>profile-boot.ts</c> 整条只在 <c>bin.ts</c> 里被真进程走到），
/// 这里按**可观测的分支**补：提交之前注册、提交之后注册、重复提交、摘除、以及"在提交里再注册"
/// 与"在提交里摘掉同批的另一个"这两个只有快照才有意义的时刻。
/// </para>
/// <para>
/// <b>为什么最后两条值得写。</b> 它们判的是"提交时取的是快照"：换成一个活视图，
/// 前一条会跑两遍（<c>OnReady</c> 里那次立即执行 ＋ 活视图把它也遍历到），
/// 后一条会少跑一个（被摘掉的那个在遍历到之前就没了）。C# 里活视图还会直接抛
/// <see cref="InvalidOperationException"/>——所以这两条同时也是"别把 <c>[.. _listeners]</c> 去掉"的哨兵。
/// </para>
/// </remarks>
public sealed class AppReadyLatchTests
{
    /// <summary>提交之前注册的监听器在提交时各跑一次；再提交一次不会重跑。</summary>
    [Fact]
    public void RunsListenersRegisteredBeforeCommitExactlyOnce()
    {
        var latch = new AppReadyLatch();
        var runs = new List<string>();
        latch.OnReady(() => runs.Add("first"));
        latch.OnReady(() => runs.Add("second"));

        Assert.Empty(runs);
        latch.Commit();
        Assert.Equal(["first", "second"], runs);

        latch.Commit();
        Assert.Equal(["first", "second"], runs);
    }

    /// <summary>提交之后注册的监听器立刻跑，拿到的句柄摘不摘都无所谓（也不许抛）。</summary>
    [Fact]
    public void RunsALateListenerImmediatelyWithAnInertHandle()
    {
        var latch = new AppReadyLatch();
        var runs = 0;
        latch.Commit();

        using var handle = latch.OnReady(() => runs++);
        Assert.Equal(1, runs);

        handle.Dispose();
        latch.Commit();
        Assert.Equal(1, runs);
    }

    /// <summary>提交之前摘掉的监听器永不执行。</summary>
    [Fact]
    public void DoesNotRunADisposedListener()
    {
        var latch = new AppReadyLatch();
        var runs = 0;
        var handle = latch.OnReady(() => runs++);
        latch.OnReady(() => runs += 10);

        handle.Dispose();

        latch.Commit();
        Assert.Equal(10, runs);
    }

    /// <summary>在提交里再注册一个：那一个**只跑一次**（靠"已提交"立刻执行，不靠遍历）。</summary>
    [Fact]
    public void RunsAListenerRegisteredDuringCommitExactlyOnce()
    {
        var latch = new AppReadyLatch();
        var inner = 0;
        latch.OnReady(() => latch.OnReady(() => inner++));

        latch.Commit();

        Assert.Equal(1, inner);
    }

    /// <summary>在提交里摘掉同批的另一个：摘不掉——快照已经取走了。</summary>
    [Fact]
    public void StillRunsEveryListenerInTheBatchWhenOneIsDisposedDuringCommit()
    {
        var latch = new AppReadyLatch();
        var runs = 0;
        IDisposable? victim = null;
        latch.OnReady(() => victim!.Dispose());
        victim = latch.OnReady(() => runs++);

        latch.Commit();

        Assert.Equal(1, runs);
    }

    /// <summary>空表提交是合法的（一个插件都没注册监听器）。</summary>
    [Fact]
    public void CommitsWithNoListeners()
    {
        var latch = new AppReadyLatch();

        latch.Commit();

        Assert.True(latch.IsCommitted);
    }
}
