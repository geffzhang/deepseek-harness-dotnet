namespace Dsh.Llm.Tests;

using Dsh.Ai;

/// <summary>精确模型元数据的校验：每一条拒绝都对应一种会上线出事的错法。</summary>
public sealed class ModelInfoTests
{
    private static async Task<LlmError> ResolveExpectingFailureAsync(
        ScriptedAdapter adapter,
        string provider = "p",
        string model = "m")
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter([provider], adapter);
        return await Assert.ThrowsAsync<LlmError>(
            () => fixture.Runtime.ResolveModelInfoAsync(provider, model));
    }

    [Fact]
    public async Task ResolveModelInfo_WhenAdapterKeepsTheDefaults_ShouldPassThrough()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter());

        var info = await fixture.Runtime.ResolveModelInfoAsync("p", "m");

        Assert.Equal("p", info.Provider);
        Assert.Equal("m", info.Id);
        Assert.Equal("m", info.Name);
        Assert.Null(info.Context);
        Assert.Null(info.InputModalities);
        Assert.Null(info.Reasoning);
    }

    [Fact]
    public async Task ResolveModelInfo_WhenProviderDoesNotMatch_ShouldReject()
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (_, model) => new LlmResolvedModelInfo { Provider = "other", Id = model, Name = "n" },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelInfo, error.Code);
        Assert.Contains("invalid exact model metadata", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveModelInfo_WhenModelIdDiffers_ShouldReject()
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, _) => new LlmResolvedModelInfo { Provider = provider, Id = "other", Name = "n" },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelInfo, error.Code);
    }

    [Fact]
    public async Task ResolveModelInfo_WhenNameIsEmpty_ShouldReject()
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo { Provider = provider, Id = model, Name = "" },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelInfo, error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ResolveModelInfo_WhenContextWindowIsNotPositive_ShouldReject(int window)
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Context = new LlmModelContext(window),
            },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelContext, error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task ResolveModelInfo_WhenDefaultMaxTokensIsNotPositive_ShouldReject(int maxTokens)
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                DefaultMaxTokens = maxTokens,
            },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelMaxTokens, error.Code);
    }

    [Fact]
    public async Task ResolveModelInfo_WhenReasoningHasNoEfforts_ShouldReject()
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo([]),
            },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelReasoning, error.Code);
        Assert.Contains("invalid reasoning metadata", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveModelInfo_WhenEffortIdsRepeat_ShouldReject()
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo(
                [
                    new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                    new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High again"),
                ]),
            },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelReasoning, error.Code);
        Assert.Contains("duplicate reasoning effort", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveModelInfo_WhenAnEffortIdIsEmpty_ShouldReject()
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo([new LlmReasoningEffortInfo(default, "Nameless id")]),
            },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelReasoning, error.Code);
    }

    [Fact]
    public async Task ResolveModelInfo_WhenTheDefaultEffortIsUnknown_ShouldReject()
    {
        var error = await ResolveExpectingFailureAsync(new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo(
                    [new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High")],
                    new ReasoningEffortId("max")),
            },
        });

        Assert.Equal(LlmServiceErrorCodes.InvalidModelReasoning, error.Code);
        Assert.Contains("unknown default reasoning effort", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveModelInfo_ShouldCopyWithSchemaDetachedFromTheAdapter()
    {
        using var fixture = new LlmFixture();
        var modalities = new List<ModelModality> { ModelModality.Text };
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = modalities,
            },
        });

        var info = await fixture.Runtime.ResolveModelInfoAsync("p", "m");
        modalities.Add(ModelModality.Image);

        // 适配器手里的列表归适配器；解析结果是脱离的一份。
        Assert.Equal(new[] { ModelModality.Text }, info.InputModalities!.ToArray());
    }

    [Fact]
    public async Task ResolveModelInfo_ShouldKeepAnExplicitEmptyModalityList()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = [],
            },
        });

        var info = await fixture.Runtime.ResolveModelInfoAsync("p", "m");

        // **空列表不是"未知"**：它是"明确什么都不接受"，下游 preflight 会据它拒绝带图请求。
        Assert.NotNull(info.InputModalities);
        Assert.Empty(info.InputModalities!);
    }

    [Fact]
    public async Task ListModels_WhenTheAdapterReturnsAnotherProvider_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            CatalogHook = _ =>
            [
                new LlmModelInfo { Provider = "other", Id = "m", Name = "M" },
            ],
        });

        var error = await Assert.ThrowsAsync<LlmError>(() => fixture.Runtime.ListModelsAsync("p"));
        Assert.Equal(LlmServiceErrorCodes.InvalidCatalog, error.Code);
    }

    [Fact]
    public async Task ListModels_WhenAIdRepeats_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            CatalogHook = provider =>
            [
                new LlmModelInfo { Provider = provider, Id = "m", Name = "M" },
                new LlmModelInfo { Provider = provider, Id = "m", Name = "M2" },
            ],
        });

        var error = await Assert.ThrowsAsync<LlmError>(() => fixture.Runtime.ListModelsAsync("p"));
        Assert.Equal(LlmServiceErrorCodes.InvalidCatalog, error.Code);
    }

    [Fact]
    public async Task ListModels_ShouldPassAValidCatalogThrough()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            CatalogHook = provider =>
            [
                new LlmModelInfo { Provider = provider, Id = "a", Name = "A", Description = "first" },
                new LlmModelInfo
                {
                    Provider = provider,
                    Id = "b",
                    Name = "B",
                    InputModalities = [ModelModality.Text, ModelModality.Image],
                },
            ],
        });

        var models = await fixture.Runtime.ListModelsAsync("p");

        Assert.Equal(new[] { "a", "b" }, models.Select(m => m.Id).ToArray());
        Assert.Equal("first", models[0].Description);
        Assert.Equal(2, models[1].InputModalities!.Count);
    }
}
