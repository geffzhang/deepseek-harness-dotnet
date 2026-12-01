namespace Dsh.Acp.Tests;

/// <summary>
/// <c>initialize</c> 应答投影（上游 <c>bridge.spec.ts:42-77</c>）。
/// </summary>
/// <remarks>
/// 这里只钉纯投影，不冒充 handler：没有连接、没有 <c>authenticate</c> 传输、
/// 不读 <c>InitializeRequest</c>。上游的“整份 toEqual”在本仓拆成逐格断言，
/// 因为 <see cref="IReadOnlyList{T}"/> 在 record 相等里按引用比较。
/// </remarks>
public sealed class AcpInitializeTests
{
    [Fact]
    public void T148TheAdvertisementHasNoPrivateMetadata()
    {
        var response = AcpInitialize.Project(1, imagePromptEnabled: false);

        Assert.Equal(1, response.ProtocolVersion);
        Assert.Equal("deepseek-harness-acp", response.AgentInfo.Name);
        Assert.Equal("0.0.1", response.AgentInfo.Version);

        var mcp = response.AgentCapabilities.McpCapabilities;
        Assert.True(mcp.Http);

        var prompt = response.AgentCapabilities.PromptCapabilities;
        Assert.False(prompt.Image);
        Assert.False(prompt.Audio);
        Assert.False(prompt.EmbeddedContext);

        var session = response.AgentCapabilities.SessionCapabilities;
        Assert.NotNull(session.Close);
        Assert.NotNull(session.List);
        Assert.NotNull(session.Resume);

        Assert.Empty(response.AuthMethods);

        var surfaces = new[]
        {
            typeof(AcpInitializeResponse),
            typeof(AcpInitializeAgentInfo),
            typeof(AcpAgentCapabilities),
            typeof(AcpMcpCapabilities),
            typeof(AcpPromptCapabilities),
            typeof(AcpSessionCapabilities),
        };
        foreach (var surface in surfaces)
        {
            Assert.DoesNotContain("_meta", surface.GetProperties().Select(property => property.Name));
        }
    }

    [Fact]
    public void T149ImagePromptAdvertisingFollowsOnlyTheCalculatedCapability()
    {
        var capable = AcpInitialize.Project(1, imagePromptEnabled: true);
        var incapable = AcpInitialize.Project(1, imagePromptEnabled: false);

        Assert.True(capable.AgentCapabilities.PromptCapabilities.Image);
        Assert.False(incapable.AgentCapabilities.PromptCapabilities.Image);
        Assert.Equal(
            incapable.AgentCapabilities with
            {
                PromptCapabilities = incapable.AgentCapabilities.PromptCapabilities with { Image = true },
            },
            capable.AgentCapabilities);
    }

    [Fact]
    public void T150TheServerVersionNeverFollowsTheRequestedVersion()
    {
        var unsupported = AcpInitialize.Project(0, imagePromptEnabled: false);
        var supported = AcpInitialize.Project(1, imagePromptEnabled: false);

        Assert.Equal(1, unsupported.ProtocolVersion);
        Assert.Equal(supported.ProtocolVersion, unsupported.ProtocolVersion);
    }
}
