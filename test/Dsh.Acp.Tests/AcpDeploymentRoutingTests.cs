namespace Dsh.Acp.Tests;

using Dsh.Cosmokit;

/// <summary>
/// 部署配置的两个投影（上游 <c>index.ts:448-463</c>）：缺席的键不能写进对象，
/// 初始路由必须 provider 与 model 同时在场。
/// </summary>
public sealed class AcpDeploymentRoutingTests
{
    [Fact]
    public void T156ProviderOnlyIsWrittenWithoutInventingAModel()
    {
        var options = AcpDeploymentRouting.AgentOptions("p", null);

        Assert.Equal("p", options.Provider.Value);
        Assert.False(options.Model.HasValue);
        Assert.Null(AcpDeploymentRouting.InitialSelection("p", null));
    }

    [Fact]
    public void T157ModelOnlyIsWrittenWithoutInventingAProvider()
    {
        var options = AcpDeploymentRouting.AgentOptions(null, "m");

        Assert.False(options.Provider.HasValue);
        Assert.Equal("m", options.Model.Value);
        Assert.Null(AcpDeploymentRouting.InitialSelection(null, "m"));
    }

    [Fact]
    public void T158BothFieldsProduceTheInitialSelection()
    {
        var options = AcpDeploymentRouting.AgentOptions("p", "m");
        var selection = AcpDeploymentRouting.InitialSelection("p", "m");

        Assert.Equal("p", options.Provider.Value);
        Assert.Equal("m", options.Model.Value);
        Assert.NotNull(selection);
        Assert.Equal("p", selection.Provider);
        Assert.Equal("m", selection.Model);
        Assert.Null(selection.ReasoningEffort);
    }

    [Fact]
    public void T159NeitherFieldLeavesEverythingAbsent()
    {
        var options = AcpDeploymentRouting.AgentOptions(null, null);

        Assert.False(options.Provider.HasValue);
        Assert.False(options.Model.HasValue);
        Assert.Equal(Optional<string>.Unset, options.Provider);
        Assert.Equal(Optional<string>.Unset, options.Model);
        Assert.Null(AcpDeploymentRouting.InitialSelection(null, null));
    }
}
