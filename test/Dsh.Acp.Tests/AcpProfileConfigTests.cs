namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;

/// <summary>
/// §1053/§1054：acp-app 补丁层已落地配置值的解析、渲染与路由携带。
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
        Assert.Equal("deepseek-official", AcpProfileConfig.UpstreamAcpApp.Provider);
        Assert.Equal("deepseek-v4-flash", AcpProfileConfig.UpstreamAcpApp.Model);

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
    public void CreateKeepsTheExplicitProviderAndModelRoute()
    {
        var configured = AcpProfileConfig.Create(provider: "custom-provider", model: "custom-model");

        Assert.Equal("custom-provider", configured.Provider);
        Assert.Equal("custom-model", configured.Model);
        Assert.Equal("deepseek-official", AcpProfileConfig.Create().Provider);
        Assert.Equal("deepseek-v4-flash", AcpProfileConfig.Create().Model);
    }

    [Fact]
    public void AMissingRouteIsRepresentableForTheCapabilityGate()
    {
        var configured = new AcpProfileConfig(100, "use {{model}} now", null, null);

        Assert.Null(configured.Provider);
        Assert.Null(configured.Model);
        Assert.Equal("use deepseek-v4-flash now", configured.RenderPersona(Route()));
    }

    [Fact]
    public void InitialSelectionMirrorsTheUpstreamFallbackRule()
    {
        var configured = AcpProfileConfig.Create();

        Assert.Equal("deepseek-official", configured.InitialSelection!.Provider);
        Assert.Equal("deepseek-v4-flash", configured.InitialSelection.Model);
        Assert.Null(configured.InitialSelection.ReasoningEffort);

        var overridden = AcpProfileConfig.Create(provider: "custom", model: "custom-model");
        Assert.Equal("custom", overridden.InitialSelection!.Provider);
        Assert.Equal("custom-model", overridden.InitialSelection.Model);

        var noRoute = new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, null, null);
        Assert.Null(noRoute.InitialSelection);
        Assert.Null(new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, "p", null).InitialSelection);
        Assert.Null(new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, null, "m").InitialSelection);

        // 上游 Schema.string 接受空串；initialSelection 只判 undefined，不判空。
        var emptyRoute = new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, "", "");
        Assert.NotNull(emptyRoute.InitialSelection);
    }

    [Fact]
    public void AgentOptionsKeepsOnlyTheConfiguredKeysAndFeedsTheInitialRoute()
    {
        var configured = AcpProfileConfig.Create();

        Assert.Equal(AcpProfileConfig.UpstreamProvider, configured.AgentOptions.Provider);
        Assert.Equal(AcpProfileConfig.UpstreamModel, configured.AgentOptions.Model);
        Assert.Equal(configured.InitialSelection!.Provider, configured.AgentOptions.Provider);
        Assert.Equal(configured.InitialSelection.Model, configured.AgentOptions.Model);

        var providerOnly = new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, "p", null);
        Assert.Equal("p", providerOnly.AgentOptions.Provider);
        Assert.Null(providerOnly.AgentOptions.Model);
        Assert.Null(providerOnly.InitialSelection);

        var emptyRoute = new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, "", "");
        Assert.Equal(string.Empty, emptyRoute.AgentOptions.Provider);
        Assert.Equal(string.Empty, emptyRoute.AgentOptions.Model);
        Assert.NotNull(emptyRoute.InitialSelection);
    }

    [Fact]
    public void AnEmptyPersonaTemplateEmitsNoBlock()
    {
        var configured = AcpProfileConfig.Create(personaPrefix: string.Empty);

        Assert.Null(configured.RenderPersona(Route()));
    }
}
