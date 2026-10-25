namespace Dsh.Llm.Tests;

using Dsh.Ai;

/// <summary>可配置 provider 目录与模型发现。</summary>
public sealed class DirectoryAndDiscoveryTests
{
    private static LlmConfigurableProvider Entry(
        string provider = "p",
        string displayName = "P",
        string settingsNs = "llm-p",
        IReadOnlyList<string>? settingsPath = null,
        IReadOnlyList<string>? baseUrlEnv = null) => new()
        {
            Provider = provider,
            DisplayName = displayName,
            SettingsNs = settingsNs,
            SettingsPath = settingsPath ?? ["providers", provider],
            BaseUrlEnv = baseUrlEnv,
        };

    [Fact]
    public void RegisterConfigurableProviders_ShouldListDetachedEntriesInDeclarationOrder()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterConfigurableProviders([Entry("b"), Entry("a")]);

        Assert.Equal(new[] { "b", "a" }, fixture.Runtime.ListConfigurableProviders().Select(e => e.Provider).ToArray());
    }

    [Theory]
    [InlineData("", "P", "ns")]
    [InlineData("p", "", "ns")]
    [InlineData("p", "P", "")]
    public void RegisterConfigurableProviders_WhenAFieldIsEmpty_ShouldReject(string provider, string name, string ns)
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterConfigurableProviders(
            [Entry(provider, name, ns)]));

        Assert.Equal(LlmServiceErrorCodes.InvalidDirectory, error.Code);
        Assert.Empty(fixture.Runtime.ListConfigurableProviders());
    }

    [Fact]
    public void RegisterConfigurableProviders_WhenASettingsPathSegmentIsEmpty_ShouldNameTheProvider()
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterConfigurableProviders(
            [Entry("deepseek", settingsPath: ["providers", "", "x"])]));

        Assert.Equal(LlmServiceErrorCodes.InvalidDirectory, error.Code);
        Assert.Contains("deepseek", error.Message, StringComparison.Ordinal);
        Assert.Contains("empty settingsPath segment", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterConfigurableProviders_WhenTheSetIsEmpty_ShouldReject()
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterConfigurableProviders([]));

        Assert.Equal(LlmServiceErrorCodes.InvalidDirectory, error.Code);
    }

    [Fact]
    public void RegisterConfigurableProviders_WhenAnotherRegistrationDeclaresIt_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterConfigurableProviders([Entry("taken")]);

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterConfigurableProviders([Entry("taken")]));

        Assert.Equal(LlmServiceErrorCodes.DuplicateDirectory, error.Code);
    }

    [Fact]
    public void RegisterConfigurableProviders_WhenTheSameEntryAppearsTwice_ShouldReject()
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterConfigurableProviders(
            [Entry("dup"), Entry("dup")]));

        Assert.Equal(LlmServiceErrorCodes.DuplicateDirectory, error.Code);
    }

    [Fact]
    public void RegisterConfigurableProviders_WhenOneEntryIsBad_ShouldDeclareNone()
    {
        using var fixture = new LlmFixture();

        Assert.Throws<LlmError>(() => fixture.Runtime.RegisterConfigurableProviders(
            [Entry("good"), Entry("bad", displayName: string.Empty)]));

        // 全或无：第二个坏了，第一个也不该进目录。
        Assert.Empty(fixture.Runtime.ListConfigurableProviders());
    }

    [Fact]
    public void ListConfigurableProviders_ShouldNotAliasTheDeclaredArrays()
    {
        using var fixture = new LlmFixture();
        var baseUrlEnv = new List<string> { "A" };
        var settingsPath = new List<string> { "providers", "p" };
        fixture.Runtime.RegisterConfigurableProviders([Entry(settingsPath: settingsPath, baseUrlEnv: baseUrlEnv)]);

        settingsPath.Add("mutated");
        baseUrlEnv.Add("B");

        var listed = fixture.Runtime.ListConfigurableProviders()[0];
        Assert.Equal(new[] { "providers", "p" }, listed.SettingsPath.ToArray());
        Assert.Equal(new[] { "A" }, listed.BaseUrlEnv!.ToArray());
    }

    [Fact]
    public void DirectoryReplace_ShouldSwapEntriesAndAllowAnEmptySet()
    {
        using var fixture = new LlmFixture();
        var handle = fixture.Runtime.RegisterConfigurableProviders([Entry("old")]);

        handle.Replace([Entry("new")]);
        Assert.Equal(new[] { "new" }, fixture.Runtime.ListConfigurableProviders().Select(e => e.Provider).ToArray());

        handle.Replace([]);
        Assert.Empty(fixture.Runtime.ListConfigurableProviders());

        handle.Dispose();
        Assert.Throws<LlmError>(() => handle.Replace([Entry("late")]));
    }

    [Fact]
    public void DirectoryDispose_ShouldWithdrawEveryEntry()
    {
        using var fixture = new LlmFixture();
        var handle = fixture.Runtime.RegisterConfigurableProviders([Entry("a"), Entry("b")]);

        handle.Dispose();

        Assert.Empty(fixture.Runtime.ListConfigurableProviders());
    }

    [Fact]
    public void RegisterModelDiscovery_WhenTheNamespaceIsEmpty_ShouldReject()
    {
        using var fixture = new LlmFixture();

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterModelDiscovery(
            string.Empty,
            (_, _) => Task.FromResult<IReadOnlyList<LlmDiscoveredModel>>([])));

        Assert.Equal(LlmServiceErrorCodes.InvalidDiscovery, error.Code);
    }

    [Fact]
    public void RegisterModelDiscovery_WhenTheNamespaceIsTaken_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterModelDiscovery("ns", (_, _) => Task.FromResult<IReadOnlyList<LlmDiscoveredModel>>([]));

        var error = Assert.Throws<LlmError>(() => fixture.Runtime.RegisterModelDiscovery(
            "ns",
            (_, _) => Task.FromResult<IReadOnlyList<LlmDiscoveredModel>>([])));

        Assert.Equal(LlmServiceErrorCodes.DuplicateDiscovery, error.Code);
    }

    [Fact]
    public async Task DiscoverModelsAsync_WhenNothingIsRegistered_ShouldReject()
    {
        using var fixture = new LlmFixture();

        var error = await Assert.ThrowsAsync<LlmError>(
            () => fixture.Runtime.DiscoverModelsAsync("ns", new LlmModelDiscoveryRequest { BaseUrl = "http://x" }));

        Assert.Equal(LlmServiceErrorCodes.NoDiscovery, error.Code);
    }

    [Fact]
    public async Task DiscoverModelsAsync_WithoutProviderOrBaseUrl_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterModelDiscovery("ns", (_, _) => Task.FromResult<IReadOnlyList<LlmDiscoveredModel>>([]));

        var error = await Assert.ThrowsAsync<LlmError>(
            () => fixture.Runtime.DiscoverModelsAsync("ns", new LlmModelDiscoveryRequest()));

        Assert.Equal(LlmServiceErrorCodes.InvalidDiscovery, error.Code);
        Assert.Contains("provider route or a baseURL", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiscoverModelsAsync_ShouldDedupeByIdAndDropEmptyIds()
    {
        using var fixture = new LlmFixture();
        LlmModelDiscoveryRequest? seenRequest = null;
        fixture.Runtime.RegisterModelDiscovery("ns", (request, _) =>
        {
            seenRequest = request;
            return Task.FromResult<IReadOnlyList<LlmDiscoveredModel>>(
            [
                new LlmDiscoveredModel { Id = "a", Name = "A" },
                new LlmDiscoveredModel { Id = "" },
                new LlmDiscoveredModel { Id = "a", Name = "again" },
                new LlmDiscoveredModel
                {
                    Id = "b",
                    ContextWindow = 128_000,
                    MaxTokens = 8_192,
                    InputModalities = [ModelModality.Text],
                },
            ]);
        });

        var request = new LlmModelDiscoveryRequest { BaseUrl = "http://x", ApiKey = "k" };
        var models = await fixture.Runtime.DiscoverModelsAsync("ns", request);

        Assert.Same(request, seenRequest);
        Assert.Equal(new[] { "a", "b" }, models.Select(m => m.Id).ToArray());
        Assert.Equal("A", models[0].Name);

        // 元数据被复制，且缺省字段保持缺省（不是被填成 0）。
        Assert.Equal(128_000, models[1].ContextWindow);
        Assert.Null(models[0].ContextWindow);
        Assert.Equal(new[] { ModelModality.Text }, models[1].InputModalities!.ToArray());
    }

    [Fact]
    public async Task RegisterModelDiscovery_DisposeShouldWithdrawTheOffer()
    {
        using var fixture = new LlmFixture();
        var handle = fixture.Runtime.RegisterModelDiscovery(
            "ns",
            (_, _) => Task.FromResult<IReadOnlyList<LlmDiscoveredModel>>([]));

        handle.Dispose();

        var error = await Assert.ThrowsAsync<LlmError>(
            () => fixture.Runtime.DiscoverModelsAsync("ns", new LlmModelDiscoveryRequest { BaseUrl = "http://x" }));
        Assert.Equal(LlmServiceErrorCodes.NoDiscovery, error.Code);
    }
}
