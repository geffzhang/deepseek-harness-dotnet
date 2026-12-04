namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;
using Dsh.Session;

public sealed class SubagentLifecycleTests
{
    [Fact]
    public async Task T2582DetachedAncestryIsPrunedAfterTheLastDescendantDetaches()
    {
        var ctx = new Context();
        var registry = new AgentRegistry(ctx);
        var parent = new TestAgent("parent");
        var detachParent = registry.Enter(parent, owner: null);
        var child = new TestAgent("child");
        var detachChild = registry.Enter(child, parent);

        detachParent();
        Assert.Equal(2, registry.SubagentLifecycle.TrackedLineageCount);
        detachChild();
        Assert.Equal(0, registry.SubagentLifecycle.TrackedLineageCount);

        await ctx.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task ExternalResidentIsVisibleUntilItsLeaseIsReleased()
    {
        var ctx = new Context();
        var registry = new AgentRegistry(ctx);
        var parent = new TestAgent("parent");
        var detachParent = registry.Enter(parent, owner: null);
        var lifecycle = registry.SubagentLifecycle;
        var resident = registry.PublishExternal(new SessionId("remote-child"), parent);

        try
        {
            Assert.Contains(
                lifecycle.CaptureDescendants(parent).ExternalDescendants,
                item => item.Id == new SessionId("remote-child"));
            Assert.Throws<InvalidOperationException>(
                () => registry.PublishExternal(new SessionId("remote-child"), parent));
            resident.Dispose();
            Assert.Empty(lifecycle.CaptureDescendants(parent).ExternalDescendants);
        }
        finally
        {
            detachParent();
            await ctx.Fiber.DisposeAsync();
        }
    }
}
