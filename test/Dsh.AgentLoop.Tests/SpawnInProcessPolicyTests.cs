namespace Dsh.AgentLoop.Tests;

public sealed class SpawnInProcessPolicyTests
{
    [Fact]
    public void T485SpawnProviderDefaultsToSpawnName()
    {
        Assert.Equal("spawn", SpawnInProcessPolicy.DefaultProviderName);
        Assert.Equal("spawn", SpawnInProcessPolicy.ResolveProviderName(null));
        Assert.Equal("custom", SpawnInProcessPolicy.ResolveProviderName("custom"));
    }

    [Fact]
    public void T486SpawnAdvertisesEveryStartCapability()
    {
        var capabilities = SpawnInProcessPolicy.Capabilities;

        Assert.True(capabilities.SupportsAgentOptions);
        Assert.True(capabilities.SupportsAgentPreset);
        Assert.True(capabilities.SupportsOutputSchema);
        Assert.True(capabilities.SupportsDepthLimit);
    }

    [Fact]
    public void T487SpawnChildStartsWithNoParentContext()
    {
        Assert.False(SpawnInProcessPolicy.InheritsParentContext);
        Assert.False(SpawnInProcessPolicy.HasContinuationSeed);
    }

    [Fact]
    public void T488SpawnAndForkPoliciesAreComplementary()
    {
        Assert.NotEqual(ForkInProcessPolicy.DefaultProviderName, SpawnInProcessPolicy.DefaultProviderName);
        Assert.NotEqual(ForkInProcessPolicy.InheritsParentContext, SpawnInProcessPolicy.InheritsParentContext);
        Assert.NotEqual(
            ForkInProcessPolicy.Capabilities.SupportsAgentPreset,
            SpawnInProcessPolicy.Capabilities.SupportsAgentPreset);
    }
}
