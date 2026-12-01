namespace Dsh.Acp.Tests;

using System.Collections.Concurrent;

/// <summary>
/// 单会话 prompt 准入槽（上游 <c>turns.spec.ts:317/369</c>、
/// <c>multi-session.spec.ts:65</c> 的 <c>already in flight</c> 直接判据）。
/// </summary>
public sealed class AcpPromptSlotTests
{
    [Fact]
    public void T160ASecondPromptGetsInvalidParamsUntilTheFirstLeaseIsReleased()
    {
        var slot = new AcpPromptSlot();
        var lease = slot.Enter();

        var rejection = Assert.Throws<AcpRequestException>(() => slot.Enter());
        Assert.Equal(-32602, rejection.Code);
        Assert.True(rejection.IsInvalidParams);
        Assert.Equal("a prompt is already in flight for this session", rejection.Message);

        lease.Dispose();
        Assert.False(slot.IsOccupied);
        using var again = slot.Enter();
        Assert.True(slot.IsOccupied);
    }

    [Fact]
    public async Task T161ConcurrentEntrantsHaveExactlyOneWinner()
    {
        var slot = new AcpPromptSlot();
        var winners = new ConcurrentBag<AcpPromptSlot.Lease>();
        using var gate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            gate.Wait();
            try
            {
                winners.Add(slot.Enter());
                return true;
            }
            catch (AcpRequestException)
            {
                return false;
            }
        })).ToArray();

        gate.Set();
        var results = await Task.WhenAll(tasks);

        Assert.Single(results, static result => result);
        Assert.Single(winners);
        Assert.Equal(7, results.Count(static result => !result));
        foreach (var winner in winners)
        {
            winner.Dispose();
        }
    }

    [Fact]
    public void T162SlotsArePerSessionNotProcessWide()
    {
        var first = new AcpPromptSlot();
        var second = new AcpPromptSlot();
        using var firstLease = first.Enter();

        using var secondLease = second.Enter();

        Assert.True(first.IsOccupied);
        Assert.True(second.IsOccupied);
    }

    [Fact]
    public void T163ADoubleReleaseCannotFreeAnotherEntrantsLease()
    {
        var slot = new AcpPromptSlot();
        var first = slot.Enter();
        first.Dispose();
        var second = slot.Enter();

        first.Dispose();

        Assert.True(slot.IsOccupied);
        Assert.Throws<AcpRequestException>(() => slot.Enter());
        second.Dispose();
        Assert.False(slot.IsOccupied);
    }
}
