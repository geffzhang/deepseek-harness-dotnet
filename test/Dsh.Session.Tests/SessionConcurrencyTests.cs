namespace Dsh.Session.Tests;

/// <summary>`Session.Append` 的线程面：**同时到达的两条追加都要进日志**。</summary>
/// <remarks>
/// <para>
/// <b>这一条上游没有，而它必须存在（§225 现场发现）。</b> 上游的会话是单线程的：
/// 两条 <c>append</c> 之间只有微任务边界，序号永远是"读到的长度就是我要的那个"。
/// 本仓的 <c>run_code</c> 把耐久记录交给线程池（"先给值、再记账"），于是**两条
/// <c>tool/ptc-dispatch</c> 记录可以真的同时到达**。
/// </para>
/// <para>
/// <b>坏掉的样子不是抛给人看，而是少一条。</b> 两条同时读到 <c>_log.Count == 0</c>，
/// 都算成 <c>seq 0</c>；后到的那条被
/// <c>session event seq 0 is not contiguous; expected 1</c> 拒掉，而调用方那一层
/// （<c>PtcRunBridge.DrainAsync</c>）只记日志不传话 ⇒ 日志里静默少一条记录。
/// 这正是 §225 里 `Expected: 3, Actual: 2` 的真身（20 次里出现 1 次）。
/// </para>
/// <para>
/// <b>判据怎么保证"同时"。</b> 两个线程都在 <see cref="ManualResetEventSlim"/> 上集合，
/// 集齐了才一起放行；轮数取 50，因为这条竞争在无闸门的实现上第一轮就会中（量过）。
/// </para>
/// </remarks>
public sealed class SessionConcurrencyTests
{
    /// <summary>两条追加同时到达：都要进日志，序号是 0 和 1。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task TwoAppendsArrivingTogetherBothLandInTheLog()
    {
        for (var round = 0; round < 50; round++)
        {
            var session = Session.Create(new SessionId($"concurrent-append-{round}"));
            using var gate = new ManualResetEventSlim(false);
            var ready = 0;
            var errors = new List<Exception>();

            void Append(string type)
            {
                if (Interlocked.Increment(ref ready) == 2)
                {
                    gate.Set();
                }

                gate.Wait();

                try
                {
                    session.Append(Payload(type, round));
                }
                catch (Exception error)
                {
                    lock (errors)
                    {
                        errors.Add(error);
                    }
                }
            }

            await Task.WhenAll(
                Task.Run(() => Append("probe:left")),
                Task.Run(() => Append("probe:right")));

            Assert.True(errors.Count == 0,
                $"round {round}: 追加被拒了 {errors.Count} 条，第一条是 {errors.FirstOrDefault()?.Message}");

            var events = session.SnapshotEvents();
            Assert.Equal(2, events.Count);
            Assert.Equal([new SessionSeq(0), new SessionSeq(1)], events.Select(@event => @event.Seq).ToList());
            Assert.Equal(["probe:left", "probe:right"], events.Select(@event => @event.Type).Order().ToList());
        }
    }

    /// <summary>读快照的另一半：并发追加进行时，快照长度不许超过它自己那份事件的条数。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>它钉的是"读到的 Count 与拿到的数组必须同源"。</b> 上游的 <c>snapshotEvents()</c>
    /// 是一次同步切片，不可能出现"长度说 3、内容只有 2"；本仓的全量快照是个缓存
    /// （`_eventsSnapshot ??= _log.ToArray()`），而失效写在另一处，两者分开读就会撕裂。
    /// </remarks>
    [Fact]
    public async Task ASnapshotTakenDuringAnAppendNeverDisagreesWithItself()
    {
        var session = Session.Create(new SessionId("concurrent-snapshot"));
        using var done = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                var before = session.Seq.Value;
                var events = session.SnapshotEvents();
                if (events.Count < before)
                {
                    return events.Count;
                }

                await Task.Yield();
            }

            return -1;
        });

        for (var index = 0; index < 200; index++)
        {
            session.Append(Payload($"probe:{index}", index));
        }

        await done.CancelAsync();
        Assert.Equal(-1, await reader);
    }

    private static UnknownSessionEvent Payload(string type, int round) =>
        new(type, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["round"] = round,
        });
}
