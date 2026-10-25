namespace Dsh.Llm.Tests;

using Dsh.Ai;

/// <summary>调用配置解析与"已准备调用"的一次性约束。</summary>
public sealed class CallConfigResolutionTests
{
    private static LlmCallConfig Config(string provider = "p", string model = "m") =>
        new() { Provider = provider, Model = model };

    private static ScriptedAdapter AdapterWithReasoning(int? defaultMaxTokens = null)
    {
        return new ScriptedAdapter
        {
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                DefaultMaxTokens = defaultMaxTokens,
                Reasoning = new LlmModelReasoningInfo(
                    [
                        new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low"),
                        new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                    ],
                    new ReasoningEffortId("low")),
            },
        };
    }

    [Fact]
    public async Task ResolveCallConfig_ShouldMaterializeTheAdapterDefaultMaxTokens()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 4_096));

        var resolved = await fixture.Runtime.ResolveCallConfigAsync(Config());

        Assert.Equal(4_096, resolved.MaxTokens);
    }

    [Fact]
    public async Task ResolveCallConfig_WhenTheCallerGaveMaxTokens_ShouldKeepIt()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 4_096));

        var resolved = await fixture.Runtime.ResolveCallConfigAsync(Config() with { MaxTokens = 128 });

        Assert.Equal(128, resolved.MaxTokens);
    }

    [Fact]
    public async Task ResolveCallConfig_ShouldMaterializeTheDefaultReasoningEffort()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning());

        var resolved = await fixture.Runtime.ResolveCallConfigAsync(Config());

        Assert.Equal(new ReasoningEffortId("low"), resolved.ReasoningEffort);
    }

    [Fact]
    public async Task ResolveCallConfig_ShouldKeepAnExplicitSupportedEffort()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning());

        var resolved = await fixture.Runtime.ResolveCallConfigAsync(
            Config() with { ReasoningEffort = new ReasoningEffortId("high") });

        Assert.Equal(new ReasoningEffortId("high"), resolved.ReasoningEffort);
    }

    [Fact]
    public async Task ResolveCallConfig_WhenTheEffortIsUnsupported_ShouldRejectWithoutClamping()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning());

        var error = await Assert.ThrowsAsync<LlmError>(() => fixture.Runtime.ResolveCallConfigAsync(
            Config() with { ReasoningEffort = new ReasoningEffortId("max") }));

        Assert.Equal(LlmServiceErrorCodes.UnsupportedReasoningEffort, error.Code);
        Assert.Contains("\"max\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveCallConfig_WhenTheRouteDeclaresNoReasoning_ShouldRejectAnyRequestedEffort()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter());

        var error = await Assert.ThrowsAsync<LlmError>(() => fixture.Runtime.ResolveCallConfigAsync(
            Config() with { ReasoningEffort = new ReasoningEffortId("high") }));

        Assert.Equal(LlmServiceErrorCodes.UnsupportedReasoningEffort, error.Code);
    }

    [Fact]
    public async Task ResolveCallConfig_WhenTheRouteDeclaresNoReasoning_ShouldAcceptNoEffort()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter());

        var resolved = await fixture.Runtime.ResolveCallConfigAsync(Config());

        Assert.Null(resolved.ReasoningEffort);
    }

    [Fact]
    public async Task PrepareCall_ShouldReportBothDefaultsAsAdapterSupplied()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 1_024));

        var prepared = await fixture.Runtime.PrepareCallAsync(Config());

        Assert.True(prepared.AdapterDefaults.MaxTokens);
        Assert.True(prepared.AdapterDefaults.ReasoningEffort);
        Assert.Equal(1_024, prepared.Config.MaxTokens);
        Assert.Null(prepared.Context);
    }

    [Fact]
    public async Task PrepareCall_WhenTheCallerSuppliedEverything_ShouldReportNoDefaults()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 1_024));

        var prepared = await fixture.Runtime.PrepareCallAsync(Config() with
        {
            MaxTokens = 64,
            ReasoningEffort = new ReasoningEffortId("high"),
        });

        Assert.False(prepared.AdapterDefaults.MaxTokens);
        Assert.False(prepared.AdapterDefaults.ReasoningEffort);
    }

    [Fact]
    public async Task PrepareCall_ShouldCarryTheCapturedRetryPolicyAndMetadata()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            RetryPolicyHook = _ => new ResolvedAlwaysRetryPolicy
            {
                Backoff = new ResolvedRetryBackoff(100, 1_000, 0.1),
            },
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Context = new LlmModelContext(64_000),
                InputModalities = [ModelModality.Text],
                ToolUpdate = ToolUpdate.AdditionOnly,
                SystemPromptUpdate = SystemPromptUpdate.InHistory,
            },
        });

        var prepared = await fixture.Runtime.PrepareCallAsync(Config());

        Assert.Equal("always", prepared.RetryPolicy.Mode);
        Assert.Equal(64_000, prepared.Context!.ContextWindow);
        Assert.Equal(new[] { ModelModality.Text }, prepared.InputModalities!.ToArray());
        Assert.Equal(ToolUpdate.AdditionOnly, prepared.ToolUpdate);
        Assert.Equal(SystemPromptUpdate.InHistory, prepared.SystemPromptUpdate);
    }

    [Fact]
    public async Task PrepareCall_ShouldHandTheConfigureCallbackControlsAndModelMetadata()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 777));

        LlmCallControls? seenControls = null;
        LlmResolvedModelInfo? seenModel = null;
        var prepared = await fixture.Runtime.PrepareCallAsync(
            Config() with { Temperature = 0.5 },
            configure: (controls, model) =>
            {
                seenControls = controls;
                seenModel = model;

                // 回调里看到的是**未套默认值**的控制参数：这正是 adapterDefaults 有意义的前提。
                return controls with { MaxTokens = 99 };
            });

        Assert.Equal(0.5, seenControls!.Temperature);
        Assert.Null(seenControls.MaxTokens);
        Assert.Equal("m", seenModel!.Id);

        Assert.Equal(99, prepared.Config.MaxTokens);
        Assert.False(prepared.AdapterDefaults.MaxTokens);
    }

    [Fact]
    public async Task PrepareCall_WhenTheConfigureResultIsUnsupported_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning());

        var error = await Assert.ThrowsAsync<LlmError>(() => fixture.Runtime.PrepareCallAsync(
            Config(),
            configure: (controls, _) => controls with { ReasoningEffort = new ReasoningEffortId("nope") }));

        Assert.Equal(LlmServiceErrorCodes.UnsupportedReasoningEffort, error.Code);
    }

    [Fact]
    public async Task PrepareCall_WhenTheSignalIsAlreadyCancelled_ShouldRejectBeforeTalkingToTheAdapter()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter();
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.Runtime.PrepareCallAsync(Config(), cancellation.Token));

        Assert.Equal(0, adapter.PrepareCalls);
    }

    [Fact]
    public async Task PreparedStream_ShouldDispatchThroughTheCapturedGeneration()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter
        {
            PrepareHook = (provider, model) => Task.FromResult(new PreparedAdapterCall(
                ScriptedAdapter.MinimalModel(provider, model),
                _ => StreamSources.Yield(new FinishChunk(new StopFinish())))),
        };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        var prepared = await fixture.Runtime.PrepareCallAsync(Config());
        var chunks = await Streams.CollectAsync(prepared.Stream(new GenerateOptions
        {
            Provider = "p",
            Model = "m",
            Messages = [new RequestUserInput([new TextBlock("hi")])],
            MaxTokens = prepared.Config.MaxTokens,
            ReasoningEffort = prepared.Config.ReasoningEffort,
        }));

        Assert.IsType<FinishChunk>(chunks[^1]);

        // 走了 hook 给的那一代流，没有走 adapter.StreamAsync。
        Assert.Empty(adapter.Calls);
    }

    [Fact]
    public async Task PreparedStream_WhenDispatchedTwice_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 10));

        var prepared = await fixture.Runtime.PrepareCallAsync(Config());
        var options = new GenerateOptions
        {
            Provider = "p",
            Model = "m",
            Messages = [new RequestUserInput([new TextBlock("hi")])],
            MaxTokens = prepared.Config.MaxTokens,
            ReasoningEffort = prepared.Config.ReasoningEffort,
        };

        await Streams.CollectAsync(prepared.Stream(options));

        var error = Assert.Throws<LlmError>(() => prepared.Stream(options));
        Assert.Equal(LlmServiceErrorCodes.InvalidPreparedCall, error.Code);
        Assert.Contains("only be dispatched once", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreparedStream_WhenTheRequestConfigDrifted_ShouldReject()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 10));

        var prepared = await fixture.Runtime.PrepareCallAsync(Config());

        // 少了被物化的 maxTokens —— 也就是"拿准备时的配置去发一条别的请求"。
        var error = Assert.Throws<LlmError>(() => prepared.Stream(new GenerateOptions
        {
            Provider = "p",
            Model = "m",
            Messages = [new RequestUserInput([new TextBlock("hi")])],
            ReasoningEffort = prepared.Config.ReasoningEffort,
        }));

        Assert.Equal(LlmServiceErrorCodes.InvalidPreparedCall, error.Code);
        Assert.Contains("changed before adapter dispatch", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreparedCall_ShouldOnlyBeDispatchedOnceEvenAfterARejectedAttempt()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], AdapterWithReasoning(defaultMaxTokens: 10));

        var prepared = await fixture.Runtime.PrepareCallAsync(Config());

        // 第一次就被配置校验拒掉；它**没有**消耗掉那次 dispatch 机会。
        Assert.Throws<LlmError>(() => prepared.Stream(new GenerateOptions
        {
            Provider = "p",
            Model = "m",
            Messages = [new RequestUserInput([new TextBlock("hi")])],
        }));

        var chunks = await Streams.CollectAsync(prepared.Stream(new GenerateOptions
        {
            Provider = "p",
            Model = "m",
            Messages = [new RequestUserInput([new TextBlock("hi")])],
            MaxTokens = prepared.Config.MaxTokens,
            ReasoningEffort = prepared.Config.ReasoningEffort,
        }));

        Assert.Empty(chunks);
    }
}
