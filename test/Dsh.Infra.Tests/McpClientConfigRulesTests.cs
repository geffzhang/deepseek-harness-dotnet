namespace Dsh.Infra.Tests;

public sealed class McpClientConfigRulesTests
{
    [Fact]
    public void T621ServerNameRejectsMissingBlankAndTooLong()
    {
        Assert.False(McpClientConfigRules.IsValidServerName(null));
        Assert.False(McpClientConfigRules.IsValidServerName("bad name!"));
        Assert.False(McpClientConfigRules.IsValidServerName(new string('x', 33)));
        Assert.True(McpClientConfigRules.IsValidServerName("github-prod_1"));
    }

    [Fact]
    public void T622EndpointFieldsFollowTransport()
    {
        McpClientConfigRules.ValidateEndpoint("stdio", "echo", null);
        Assert.Throws<ArgumentException>(() => McpClientConfigRules.ValidateEndpoint("stdio", null, null));
        McpClientConfigRules.ValidateEndpoint("streamable-http", null, "https://example.test/mcp");
        Assert.Throws<ArgumentException>(() => McpClientConfigRules.ValidateEndpoint("streamable-http", null, null));
    }

    [Fact]
    public void T623ReconnectDefaultsMergePartialOverrides()
    {
        var defaults = McpClientConfigRules.ResolveReconnect(null);
        Assert.Equal(new McpReconnectPolicy(true, 500, 30_000, 10), defaults);

        var partial = McpClientConfigRules.ResolveReconnect(new McpReconnectInput { InitialDelayMs = 100 });
        Assert.Equal(new McpReconnectPolicy(true, 100, 30_000, 10), partial);
    }

    [Fact]
    public void T624ReconnectRangesAreEnforced()
    {
        Assert.Throws<ArgumentException>(() => McpClientConfigRules.ResolveReconnect(
            new McpReconnectInput { MaxAttempts = 0 }));
        Assert.Throws<ArgumentException>(() => McpClientConfigRules.ResolveReconnect(
            new McpReconnectInput { InitialDelayMs = 0 }));
        Assert.Throws<ArgumentException>(() => McpClientConfigRules.ResolveReconnect(
            new McpReconnectInput { MaxDelayMs = (long)int.MaxValue + 1 }));
    }
}
