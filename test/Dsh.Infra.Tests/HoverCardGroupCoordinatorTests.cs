namespace Dsh.Infra.Tests;

public class HoverCardGroupCoordinatorTests
{
    [Fact]
    public void T934EnterSetsRegionAndOnlyCardEntryWarms()
    {
        var group = new HoverCardGroupCoordinator();
        Assert.Equal(HoverCardPointerRegion.Outside, group.Pointer);
        Assert.False(group.IsWarm);

        group.Enter(overCard: false);
        Assert.Equal(HoverCardPointerRegion.List, group.Pointer);
        Assert.False(group.IsWarm);

        group.Enter(overCard: true);
        Assert.Equal(HoverCardPointerRegion.Card, group.Pointer);
        Assert.True(group.IsWarm);
    }

    [Fact]
    public void T935LeaveCoolsOnlyWhenNoCardOwnsTheGrace()
    {
        var group = new HoverCardGroupCoordinator();
        group.Enter(overCard: false);
        group.Leave();
        Assert.Equal(HoverCardPointerRegion.Outside, group.Pointer);
        Assert.False(group.IsWarm);

        group.Shown("a", () => { });
        group.Enter(overCard: true);
        Assert.True(group.IsWarm);
        group.Leave();
        Assert.Equal(HoverCardPointerRegion.Outside, group.Pointer);
        Assert.True(group.IsWarm);
    }

    [Fact]
    public void T936ShownWarmsFromListCoolsFromCardAndHandsOffOwnership()
    {
        var group = new HoverCardGroupCoordinator();
        var calls = 0;
        var activeDuringDismiss = string.Empty;

        group.Enter(overCard: false);
        Assert.Null(group.Shown("a", () =>
        {
            calls++;
            activeDuringDismiss = group.ActiveOwner!;
        }));
        Assert.True(group.IsWarm);
        Assert.Equal("a", group.ActiveOwner);
        Assert.Equal(0, calls);

        group.Enter(overCard: true);
        var replaced = group.Shown("b", () =>
        {
            calls++;
            activeDuringDismiss = group.ActiveOwner!;
        });
        Assert.Equal("a", replaced);
        Assert.Equal("b", activeDuringDismiss);
        Assert.Equal(1, calls);
        Assert.Equal(new[] { "a" }, group.DismissedOwners);
        Assert.Equal(HoverCardPointerRegion.Outside, group.Pointer);
        Assert.False(group.IsWarm);

        Assert.Null(group.Shown("b", () => calls++));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T937ReleaseRejectsStaleOwnerAndKeepsWarmthInsideList()
    {
        var group = new HoverCardGroupCoordinator();
        group.Shown("a", () => { });
        group.Release("stale");
        Assert.Equal("a", group.ActiveOwner);

        group.Enter(overCard: true);
        group.Release("a");
        Assert.Null(group.ActiveOwner);
        Assert.Equal(HoverCardPointerRegion.Outside, group.Pointer);
        Assert.False(group.IsWarm);

        group.Enter(overCard: false);
        group.Shown("b", () => { });
        Assert.True(group.IsWarm);
        group.Release("b");
        Assert.Equal(HoverCardPointerRegion.List, group.Pointer);
        Assert.True(group.IsWarm);
    }

    [Fact]
    public void T938ContainsCardNeedsAnActiveOwnerAndANonNullTarget()
    {
        var group = new HoverCardGroupCoordinator();
        var calls = 0;
        bool Contains(string target)
        {
            calls++;
            return target == "card/child";
        }

        Assert.False(group.ContainsCard(null, Contains));
        Assert.False(group.ContainsCard("card/child", Contains));
        Assert.Equal(0, calls);

        group.Shown("a", () => { });
        Assert.False(group.ContainsCard(null, Contains));
        Assert.Equal(0, calls);
        Assert.True(group.ContainsCard("card/child", Contains));
        Assert.False(group.ContainsCard("outside", Contains));
        Assert.Equal(2, calls);

        group.Release("a");
        Assert.False(group.ContainsCard("card/child", Contains));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void T939PointerEnvelopeUsesTheUpstreamBooleanShape()
    {
        Assert.True(HoverCardGroupCoordinator.EntersGroup(targetWithinList: true, overCard: false));
        Assert.True(HoverCardGroupCoordinator.EntersGroup(targetWithinList: false, overCard: true));
        Assert.False(HoverCardGroupCoordinator.EntersGroup(targetWithinList: false, overCard: false));

        Assert.True(HoverCardGroupCoordinator.LeavesGroup(fromGroup: true, intoGroup: false));
        Assert.False(HoverCardGroupCoordinator.LeavesGroup(fromGroup: true, intoGroup: true));
        Assert.False(HoverCardGroupCoordinator.LeavesGroup(fromGroup: false, intoGroup: false));
    }
}
