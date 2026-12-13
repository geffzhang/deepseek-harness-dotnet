namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;

/// <summary>
/// §1053：acp-app 补丁层两个已落地配置值的解析与渲染。
/// </summary>
public sealed class AcpProfileConfigTests
{
    private static ModelSelection Route() => new()
    {
        Provider = "mock",
        Model = "deepseek-v4-flash",
    };

    [Fact]
    public void UpstreamDefaultsMatchTheAcpAppPatchRows()
    {
        Assert.Equal(100, AcpProfileConfig.UpstreamAcpApp.SessionListPageSize);
        Assert.Equal(
            "You are a coding agent powered by the {{model}} model.",
            AcpProfileConfig.UpstreamAcpApp.PersonaPrefix);

        var configured = AcpProfileConfig.Create();
        Assert.Equal(AcpProfileConfig.UpstreamAcpApp, configured);
    }

    [Fact]
    public void CreateResolvesPageSizeAndKeepsTheExplicitTemplate()
    {
        var configured = AcpProfileConfig.Create(1, "Model={{model}}");

        Assert.Equal(1, configured.SessionListPageSize);
        Assert.Equal("Model={{model}}", configured.PersonaPrefix);
        Assert.Throws<ArgumentOutOfRangeException>(() => AcpProfileConfig.Create(0));
    }

    [Fact]
    public void PersonaRendererSubstitutesOnlyTheModelPlaceholder()
    {
        var configured = AcpProfileConfig.Create(personaPrefix: "use {{model}} now");

        Assert.Equal("use deepseek-v4-flash now", configured.RenderPersona(Route()));
        Assert.Null(configured.RenderPersona(null));
    }

    [Fact]
    public void AnEmptyPersonaTemplateEmitsNoBlock()
    {
        var configured = AcpProfileConfig.Create(personaPrefix: string.Empty);

        Assert.Null(configured.RenderPersona(Route()));
    }
}
