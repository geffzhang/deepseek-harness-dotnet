namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;

public sealed class SubagentProviderTests
{
    [Fact]
    public async Task DuplicateProviderNameFailsWithoutReplacingTheFirstProvider()
    {
        var ctx = new Context();
        var runtime = new SubagentRuntime(ctx);
        var first = new FakeSubagentProvider("remote");
        var second = new FakeSubagentProvider("remote");
        var registration = runtime.RegisterProvider(first);

        Assert.Throws<InvalidOperationException>(() => runtime.RegisterProvider(second));
        Assert.Same(first, runtime.FindProvider("remote"));
        await registration.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task DisposingRegistrationPreventsSubsequentProviderLookup()
    {
        var ctx = new Context();
        var runtime = new SubagentRuntime(ctx);
        var provider = new FakeSubagentProvider("remote");
        var registration = runtime.RegisterProvider(provider);

        Assert.Same(provider, runtime.FindProvider("remote"));
        Assert.Null(runtime.FindProvider("remote")!.AgentRouteDefaults);
        await registration.DisposeAsync();
        Assert.Null(runtime.FindProvider("remote"));
        Assert.Equal(0, provider.StartCount);
        await ctx.Fiber.DisposeAsync();
    }

    private sealed class FakeSubagentProvider(string name) : ISubagentProvider
    {
        public string Name { get; } = name;

        public SubagentCapabilities Capabilities { get; } = new();

        public bool InheritsParentContext => false;

        public int StartCount { get; private set; }

        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
        {
            StartCount++;
            throw new InvalidOperationException("provider start was not expected");
        }
    }
}
