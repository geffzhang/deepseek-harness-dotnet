namespace Dsh.Ai.DeepSeek.Tests;

/// <summary>目录与精确模型能力的解析。</summary>
public sealed class ModelInfoTests
{
    [Fact]
    public void ModelInfo_DescribesCatalogEntry()
    {
        var info = DeepSeekModelInfo.ModelInfo(Fixtures.Connection(), "deepseek", Fixtures.Flash);

        Assert.Equal("deepseek", info.Provider);
        Assert.Equal(Fixtures.Flash, info.Id);
        Assert.Equal("DeepSeek-V4.1-Flash", info.Name);
        Assert.Equal([ModelModality.Text, ModelModality.Image], info.InputModalities!);
        Assert.Equal(SystemPromptUpdate.InHistory, info.SystemPromptUpdate);
        Assert.Equal(ToolUpdate.AdditionOnly, info.ToolUpdate);
    }

    [Fact]
    public void ModelInfo_TreatsUnknownModelAsTextOnly()
    {
        // 未声明的图片能力绝不能猜：猜错会让宿主把永远发不出的输入持久化下来。
        var info = DeepSeekModelInfo.ModelInfo(Fixtures.Connection(), "deepseek", "custom-model");

        Assert.Equal("custom-model", info.Name);
        Assert.Equal([ModelModality.Text], info.InputModalities!);
        Assert.Null(info.SystemPromptUpdate);
        Assert.Null(info.ToolUpdate);
    }

    [Fact]
    public void ModelInfo_FallsBackToDefaultContextWindow()
    {
        var info = DeepSeekModelInfo.ModelInfo(Fixtures.Connection(), "deepseek", "custom-model");

        Assert.Equal(64_000, info.Context!.ContextWindow);
    }

    [Fact]
    public void ModelInfo_UsesCatalogContextWindow()
    {
        var info = DeepSeekModelInfo.ModelInfo(Fixtures.Connection(), "deepseek", Fixtures.Pro);

        Assert.Equal(DeepSeekDefaults.ContextWindow, info.Context!.ContextWindow);
    }

    [Fact]
    public void ModelInfo_FallsBackToConnectionMaxTokens()
    {
        var info = DeepSeekModelInfo.ModelInfo(Fixtures.Connection(maxTokens: 1234), "deepseek", Fixtures.Flash);

        Assert.Equal(1234, info.DefaultMaxTokens);
    }

    [Fact]
    public void ModelInfo_PrefersCatalogMaxTokens()
    {
        var models = new List<DeepSeekCatalogModel>
        {
            new() { Id = Fixtures.Flash, MaxTokens = 77 },
        };

        var info = DeepSeekModelInfo.ModelInfo(
            Fixtures.Connection(maxTokens: 1234, models: models),
            "deepseek",
            Fixtures.Flash);

        Assert.Equal(77, info.DefaultMaxTokens);
    }

    [Fact]
    public void ModelInfo_ExposesFourEffortsByDefault()
    {
        var reasoning = DeepSeekModelInfo.ModelInfo(Fixtures.Connection(), "deepseek", Fixtures.Flash).Reasoning!;

        Assert.Equal(["off", "low", "high", "max"], reasoning.Efforts.Select(effort => effort.Id.Value));
        Assert.Equal("Off", reasoning.Efforts[0].Name);
        Assert.NotNull(reasoning.Efforts[0].Description);
        Assert.Equal("high", reasoning.DefaultEffort!.Value.Value);
    }

    [Fact]
    public void ModelInfo_ExposesOnlyOffWhenThinkingIsDisabled()
    {
        var connection = Fixtures.Connection(defaults: new RequestDefaults(Thinking: DeepSeekThinkingMode.Disabled));
        var reasoning = DeepSeekModelInfo.ModelInfo(connection, "deepseek", Fixtures.Flash).Reasoning!;

        Assert.Equal("off", Assert.Single(reasoning.Efforts).Id.Value);
        Assert.Equal("off", reasoning.DefaultEffort!.Value.Value);
    }

    [Theory]
    [InlineData("off", "off")]
    [InlineData("low", "low")]
    [InlineData("max", "max")]
    [InlineData("high", "high")]
    [InlineData("unknown", "high")]
    public void ModelInfo_DerivesDefaultEffort(string configured, string expected)
    {
        var connection = Fixtures.Connection(defaults: new RequestDefaults(
            ReasoningEffort: new ReasoningEffortId(configured)));

        var reasoning = DeepSeekModelInfo.ModelInfo(connection, "deepseek", Fixtures.Flash).Reasoning!;

        Assert.Equal(expected, reasoning.DefaultEffort!.Value.Value);
    }

    [Fact]
    public void CatalogModelInfo_FallsBackToIdForName()
    {
        var info = DeepSeekModelInfo.CatalogModelInfo("deepseek", new DeepSeekCatalogModel { Id = "x" });

        Assert.Equal("x", info.Name);
        Assert.Equal([ModelModality.Text], info.InputModalities!);
        Assert.Null(info.Description);
    }

    [Fact]
    public void DefaultCatalog_DeclaresTwoModels()
    {
        Assert.Equal(
            [Fixtures.Flash, Fixtures.Pro],
            DeepSeekModels.Default.Select(model => model.Id));
    }

    [Fact]
    public void Defaults_MatchUpstream()
    {
        // 三个常量是契约：判据④要的是"同一条配置产出同一份请求"，
        // 而这三个值会进到每一份请求体（max_tokens）或每一次流读取（空闲超时）。
        Assert.Equal(300_000, DeepSeekDefaults.StreamIdleTimeoutMs);
        Assert.Equal(1_000_000, DeepSeekDefaults.ContextWindow);
        Assert.Equal(256_000, DeepSeekDefaults.MaxTokens);
    }
}
