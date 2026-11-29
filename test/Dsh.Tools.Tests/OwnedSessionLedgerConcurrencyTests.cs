namespace Dsh.Tools.Tests;

using Dsh.Tools;

/// <summary>
/// 全量跑批偶发抓到的真并发缺陷：`OwnedSessionLedger` 的三张 HashSet 无锁增删，
/// 拆树续体并发落进来会破坏集合状态（不是算错一个数，是直接抛）。
/// </summary>
public sealed class OwnedSessionLedgerConcurrencyTests
{
    [Fact]
    public async Task ConcurrentReserveCommitReleaseNeverCorruptsTheLedger()
    {
        var ledger = new OwnedSessionLedger();
        using var start = new Barrier(16);

        var workers = Enumerable.Range(0, 16).Select(index => Task.Run(() =>
        {
            var id = $"terminal-{index}";
            start.SignalAndWait();
            for (var round = 0; round < 100; round++)
            {
                ledger.Reserve(id, 1000);
                _ = ledger.Route(id);
                ledger.Commit(id);
                _ = ledger.Committed;
                ledger.Release(id);
            }
        }));

        await Task.WhenAll(workers);

        Assert.Empty(ledger.Committed);
        Assert.Empty(ledger.Pending);
        Assert.Empty(ledger.Allocations);
        Assert.Equal(0, ledger.Occupied);
    }
}
