namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;

/// <summary>
/// ACP 标准配置选项的静态投影（上游
/// <c>packages/acp/acp/tests/model-control.spec.ts</c>；<c>Dsh.Acp</c> 第八格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §436 尾主推荐量 <c>model-control.ts</c>（237 行）。
/// 扫全仓确认 <c>SessionConfigOption</c>／<c>modelValue</c>／<c>AcpModelControl</c>
/// 零引用；本仓真类型 <c>Dsh.AgentLoop.ModelSelection</c>／<c>ModelSelectionRef</c>
/// 与 <c>Dsh.Ai</c> 的目录／调用配置类型全在场，按 §198 不另造 DTO。
/// 按 §434「按服务门切格」本片只收只读投影链
/// （<c>snapshot</c>／<c>options</c>／<c>state</c>／<c>resolveSelection</c>／
/// <c>modelValue</c>），覆盖 spec 第 1／2／3／5 条 <c>it</c> 的 options 档；
/// <c>set()</c> 变更面、<c>pinTurn</c>／<c>releaseTurn</c> 与 <c>install()</c>
/// 属后续片，<b>不提供方法、不假装成功</b>。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 本仓 <c>LlmRuntime</c> 是
/// <c>sealed</c>、上游 spec 用 <c>Partial&lt;LlmRuntime&gt;</c> 替身 ⇒ 本片收成
/// 委托记录，返回值仍是 <c>Dsh.Ai</c> 真类型；§1095 起委托把可选 <c>signal</c>
/// 透传到 <c>resolveCallConfig</c>／<c>resolveModelInfo</c>，且 <c>state()</c>
/// 并发启动各 provider 的 <c>listModels</c>（组顺序仍按目录顺序）。
/// <c>JSON.stringify([p,m])</c> 在本仓是 <c>JsonEncodedText.Encode</c> ＋
/// <c>UnsafeRelaxedJsonEscaping</c>（<c>JsonSerializer.Serialize</c> 在
/// <c>IsAotCompatible=true</c> 下会打红 IL2026／IL3050）。
/// </para>
/// <para>
/// <b>⚠️ 逐位相等判过 ≠ 独立 oracle 判过：</b> currentValue 用「入参路由与
/// <c>resolveCallConfig</c> 解析后的路由故意不同」的错位档钉死，
/// 目录暂不可用档另配可见目录正对照；每条拒绝档都配成功路径正对照。
/// </para>
/// </remarks>
public sealed class AcpModelControlTests
{
    private static ModelSelection Route(
        string provider = "mock",
        string model = "mock",
        string? effort = null) => new()
        {
            Provider = provider,
            Model = model,
            ReasoningEffort = effort is null ? null : new ReasoningEffortId(effort),
        };

    private static LlmResolvedModelInfo Info(
        string provider,
        string model,
        ReasoningEffortId? defaultEffort) => new()
        {
            Provider = provider,
            Id = model,
            Name = model,
            Reasoning = new LlmModelReasoningInfo(
                [
                    new LlmReasoningEffortInfo(
                        new ReasoningEffortId("low"), "Low", "Less thought."),
                    new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                ],
                defaultEffort),
        };

    private sealed class Rig
    {
        public IReadOnlyList<LlmProviderInfo> Providers =
            [new LlmProviderInfo("mock", "Mock")];

        public List<string> ModelQueries = [];
        public List<string> InfoQueries = [];
        public int CallCalls;
        public ModelSelection? LastCallInput;
        public List<CancellationToken> CallTokens = [];
        public List<CancellationToken> InfoTokens = [];

        public Func<string, ValueTask<IReadOnlyList<LlmModelInfo>>>? ModelsOverride;
        public Func<ModelSelection, ValueTask<LlmCallConfig>>? CallOverride;
        public Func<string, string, ValueTask<LlmResolvedModelInfo>>? InfoOverride;

        public ValueTask<IReadOnlyList<LlmModelInfo>> ListModels(string provider)
        {
            ModelQueries.Add(provider);
            return ModelsOverride is not null
                ? ModelsOverride(provider)
                : new ValueTask<IReadOnlyList<LlmModelInfo>>(
                    new[]
                    {
                        new LlmModelInfo
                        {
                            Provider = provider,
                            Id = "mock",
                            Name = "Mock",
                        },
                    });
        }

        public ValueTask<LlmCallConfig> ResolveCallConfig(
            ModelSelection selection, CancellationToken cancellationToken)
        {
            CallCalls++;
            LastCallInput = selection;
            CallTokens.Add(cancellationToken);
            return CallOverride is not null
                ? CallOverride(selection)
                : new ValueTask<LlmCallConfig>(new LlmCallConfig
                {
                    Provider = selection.Provider,
                    Model = selection.Model,
                    ReasoningEffort = new ReasoningEffortId("high"),
                });
        }

        public ValueTask<LlmResolvedModelInfo> ResolveModelInfo(
            string provider, string model, CancellationToken cancellationToken)
        {
            InfoQueries.Add(provider + "/" + model);
            InfoTokens.Add(cancellationToken);
            return InfoOverride is not null
                ? InfoOverride(provider, model)
                : new ValueTask<LlmResolvedModelInfo>(
                    Info(provider, model, new ReasoningEffortId("high")));
        }

        public AcpModelCatalog Catalog => new(
            () => Providers, ListModels, ResolveCallConfig, ResolveModelInfo);

        public AcpModelControl Control(ModelSelection? initial) => new(Catalog, initial);
    }

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:35-43</c>：无路由时 snapshot 为 undefined、
    /// options 为空，且目录一次都没被碰；把 <c>selection.current</c> 设上后真能投影。
    /// </summary>
    [Fact]
    public async Task AnAbsentRouteProjectsNoOptionsAndDoesNotTouchTheCatalog()
    {
        var rig = new Rig();
        var control = rig.Control(null);

        Assert.Null(control.Snapshot());
        Assert.Empty(await control.OptionsAsync().AsTask());
        Assert.Equal(0, rig.CallCalls);
        Assert.Empty(rig.ModelQueries);
        Assert.Empty(rig.InfoQueries);

        // 正对照：外部写 selection.current 后，投影链真被走通。
        control.Selection.Current = Route();
        var options = await control.OptionsAsync().AsTask();
        Assert.Collection(
            options,
            first => Assert.IsType<AcpModelConfigOption>(first),
            second => Assert.IsType<AcpReasoningConfigOption>(second));
        Assert.Equal(1, rig.CallCalls);
        Assert.Equal(Route(), rig.LastCallInput);
        Assert.Equal(Route(), control.Snapshot());
    }

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:46-65</c>：目录为空时当前路由仍被合成，
    /// group/name 用 provider/model id，currentValue 是逐字的 JSON 数组，
    /// reasoning 的 description 按「有没有」两档投影。
    /// </summary>
    [Fact]
    public async Task SynthesizesAnUnlistedRouteAndExposesReasoningDescriptions()
    {
        var rig = new Rig { Providers = [] };
        var control = rig.Control(Route("private", "unlisted", "high"));

        var options = await control.OptionsAsync().AsTask();
        Assert.Collection(
            options,
            first => Assert.IsType<AcpModelConfigOption>(first),
            second => Assert.IsType<AcpReasoningConfigOption>(second));

        var model = Assert.IsType<AcpModelConfigOption>(options[0]);
        Assert.Equal("model", model.Id);
        Assert.Equal("Model", model.Name);
        Assert.Equal("model", model.Category);
        Assert.Equal("select", model.Type);
        Assert.Equal("[\"private\",\"unlisted\"]", model.CurrentValue);
        var group = Assert.Single(model.Groups);
        Assert.Equal("private", group.Group);
        Assert.Equal("private", group.Name);
        var entry = Assert.Single(group.Options);
        Assert.Equal("[\"private\",\"unlisted\"]", entry.Value);
        Assert.Equal("unlisted", entry.Name);
        Assert.Null(entry.Description);
        Assert.Empty(rig.ModelQueries);

        var reasoning = Assert.IsType<AcpReasoningConfigOption>(options[1]);
        Assert.Equal("reasoning_effort", reasoning.Id);
        Assert.Equal("Reasoning effort", reasoning.Name);
        Assert.Equal("thought_level", reasoning.Category);
        Assert.Equal("select", reasoning.Type);
        Assert.Equal("high", reasoning.CurrentValue);
        Assert.Collection(
            reasoning.Values,
            low =>
            {
                Assert.Equal("low", low.Value);
                Assert.Equal("Low", low.Name);
                Assert.Equal("Less thought.", low.Description);
            },
            high =>
            {
                Assert.Equal("high", high.Value);
                Assert.Equal("High", high.Name);
                Assert.Null(high.Description);
            });

        // JSON.stringify 对引号输出 \"，不是默认编码器的 \u0022。
        var quoted = new Rig { Providers = [] };
        var quotedOptions = await quoted.Control(Route("a\"b", "c")).OptionsAsync().AsTask();
        Assert.Equal(
            "[\"a\\\"b\",\"c\"]",
            Assert.IsType<AcpModelConfigOption>(quotedOptions[0]).CurrentValue);
    }

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:75-86</c>：某 provider 目录抛错时该组仍保留
    /// 已选路由的合成条目，且 listModels 收到精确 provider id；配可见目录正对照。
    /// </summary>
    [Fact]
    public async Task KeepsTheSelectedRouteWhenItsProviderCatalogIsUnavailable()
    {
        var rig = new Rig
        {
            ModelsOverride = _ => throw new InvalidOperationException("catalog unavailable"),
        };
        var control = rig.Control(Route());

        var options = await control.OptionsAsync().AsTask();
        Assert.Equal("mock", Assert.Single(rig.ModelQueries));
        var model = Assert.IsType<AcpModelConfigOption>(options[0]);
        var group = Assert.Single(model.Groups);
        Assert.Equal("mock", group.Group);
        Assert.Equal("Mock", group.Name);
        var entry = Assert.Single(group.Options);
        Assert.Equal("[\"mock\",\"mock\"]", entry.Value);
        Assert.Equal("mock", entry.Name);

        // 正对照：同一夹具换成可见目录，组仍非空且解析链继续走通。
        rig.ModelsOverride = null;
        var visible = await control.OptionsAsync().AsTask();
        Assert.Equal("mock", Assert.IsType<AcpModelConfigOption>(visible[0]).Groups[0].Group);
        Assert.Equal(2, rig.CallCalls);
    }

    /// <summary>
    /// 一比一 <c>model-control.spec.ts:97-124</c> 的 provider 默认档，并钉
    /// <c>resolveSelection</c> 只保留 Agent 自有的三字段：解析后的路由与入参故意不同，
    /// 额外调用配置字段不得漏进 currentValue；snapshot 与内部状态脱钩。
    /// </summary>
    [Fact]
    public async Task ExposesProviderDefaultAndDropsNonSelectionCallConfigFields()
    {
        var rig = new Rig
        {
            InfoOverride = (p, m) => new ValueTask<LlmResolvedModelInfo>(Info(p, m, null)),
            CallOverride = _ => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = "resolved",
                Model = "exact",
                ReasoningEffort = null,
                Temperature = 0.5,
                MaxTokens = 99,
                Stop = ["x"],
            }),
        };
        var control = rig.Control(Route());

        var options = await control.OptionsAsync().AsTask();
        var model = Assert.IsType<AcpModelConfigOption>(options[0]);
        // 用解析后的路由，不是入参 mock/mock；且不含温度/上限/停止序列。
        Assert.Equal("[\"resolved\",\"exact\"]", model.CurrentValue);
        Assert.Equal("resolved/exact", Assert.Single(rig.InfoQueries));

        var reasoning = Assert.IsType<AcpReasoningConfigOption>(options[1]);
        Assert.Equal("", reasoning.CurrentValue);
        Assert.Collection(
            reasoning.Values,
            providerDefault =>
            {
                Assert.Equal("", providerDefault.Value);
                Assert.Equal("Provider default", providerDefault.Name);
            },
            low => Assert.Equal("low", low.Value),
            high => Assert.Equal("high", high.Value));

        // 正对照：defaultEffort 在场时没有 Provider default 档。
        var withDefault = await new Rig().Control(Route()).OptionsAsync().AsTask();
        Assert.DoesNotContain(
            Assert.IsType<AcpReasoningConfigOption>(withDefault[1]).Values,
            value => value.Value.Length == 0);

        // snapshot 是脱钩副本，外部改动 selection 不影响已取出的快照。
        var snapshot = control.Snapshot();
        Assert.NotNull(snapshot);
        Assert.NotSame(control.Selection.Current, snapshot);
        Assert.Equal(control.Selection.Current, snapshot);
    }

    /// <summary>
    /// 上游 <c>state()</c> 的 <c>hasResolvedState</c> 兜底：首次解析失败不吞错；
    /// 曾成功过之后目录再失败则退回已选路由、不发 reasoning 选项。
    /// </summary>
    [Fact]
    public async Task AFirstResolutionFailureThrowsButALaterOneFallsBackToTheRoute()
    {
        var rig = new Rig
        {
            CallOverride = _ => throw new InvalidOperationException("catalog down"),
        };
        var control = rig.Control(Route());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => control.OptionsAsync().AsTask());

        // 正对照：同一夹具换成可解析目录，reasoning 选项真的出现。
        rig.CallOverride = null;
        var healthy = await control.OptionsAsync().AsTask();
        Assert.IsType<AcpReasoningConfigOption>(healthy[1]);

        // 之后再次失败：不抛、model 选项仍在、reasoning 选项缺席，且用已选路由。
        var infoQueriesBefore = rig.InfoQueries.Count;
        rig.CallOverride = _ => throw new InvalidOperationException("catalog down again");
        var degraded = await control.OptionsAsync().AsTask();
        var model = Assert.Single(degraded);
        Assert.IsType<AcpModelConfigOption>(model);
        Assert.Equal("[\"mock\",\"mock\"]", model.CurrentValue);
        Assert.Equal(infoQueriesBefore, rig.InfoQueries.Count);
    }

    [Fact]
    public async Task T365ARemovedPrimaryKeepsARecoverableModelGroup()
    {
        var rig = new Rig();
        var control = rig.Control(Route());
        await control.OptionsAsync().AsTask();

        rig.Providers = [new LlmProviderInfo("other", "Other")];
        rig.ModelsOverride = provider => new ValueTask<IReadOnlyList<LlmModelInfo>>([
            new LlmModelInfo { Provider = provider, Id = "plain", Name = "Other Plain" },
        ]);
        rig.CallOverride = _ => throw new InvalidOperationException("primary adapter disappeared");
        var options = await control.OptionsAsync().AsTask();

        var model = Assert.Single(options.OfType<AcpModelConfigOption>());
        Assert.Equal(["other", "mock"], model.Groups.Select(group => group.Group));
        Assert.Equal("[\"mock\",\"mock\"]", model.CurrentValue);
    }

    [Fact]
    public async Task T366ARemovedPrimaryKeepsTheSelectedValue()
    {
        var rig = new Rig();
        var control = rig.Control(Route(model: "chosen"));
        await control.OptionsAsync().AsTask();

        rig.Providers = [];
        rig.CallOverride = _ => throw new InvalidOperationException("primary adapter disappeared");
        var options = await control.OptionsAsync().AsTask();

        var model = Assert.Single(options.OfType<AcpModelConfigOption>());
        Assert.Equal("[\"mock\",\"chosen\"]", model.CurrentValue);
        Assert.Equal("chosen", Assert.Single(Assert.Single(model.Groups).Options).Name);
    }

    [Fact]
    public async Task T367ARemovedPrimaryDropsTheReasoningOption()
    {
        var rig = new Rig();
        var control = rig.Control(Route());
        await control.OptionsAsync().AsTask();
        var infoQueriesBefore = rig.InfoQueries.Count;

        rig.Providers = [];
        rig.CallOverride = _ => throw new InvalidOperationException("primary adapter disappeared");
        var options = await control.OptionsAsync().AsTask();

        Assert.DoesNotContain(options, option => option is AcpReasoningConfigOption);
        Assert.Equal(infoQueriesBefore, rig.InfoQueries.Count);
    }

    [Fact]
    public async Task T368OptionsRecoverAfterThePrimaryReturns()
    {
        var rig = new Rig();
        var control = rig.Control(Route());
        await control.OptionsAsync().AsTask();

        rig.Providers = [];
        rig.CallOverride = _ => throw new InvalidOperationException("primary adapter disappeared");
        await control.OptionsAsync().AsTask();

        rig.Providers = [new LlmProviderInfo("mock", "Mock")];
        rig.CallOverride = null;
        var options = await control.OptionsAsync().AsTask();

        var model = Assert.Single(options.OfType<AcpModelConfigOption>());
        Assert.Equal(["mock"], model.Groups.Select(group => group.Group));
        Assert.IsType<AcpReasoningConfigOption>(Assert.Single(
            options, option => option is not AcpModelConfigOption));
    }

    [Fact]
    public async Task T369SelectingLowIsVisibleToTheNextTurn()
    {
        var rig = new Rig
        {
            CallOverride = selection => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = selection.ReasoningEffort,
            }),
        };
        var control = rig.Control(Route(effort: "high"));

        var options = await control.SetAsync("reasoning_effort", "low");

        Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);
        Assert.Equal("low", control.Selection.Current!.ReasoningEffort!.Value.Value);
        Assert.Equal("low", Assert.IsType<AcpReasoningConfigOption>(
            Assert.Single(options, option => option is AcpReasoningConfigOption)).CurrentValue);
    }

    [Fact]
    public async Task T370ProviderDefaultClearsTheSelectedEffort()
    {
        var rig = new Rig
        {
            InfoOverride = (provider, model) => new ValueTask<LlmResolvedModelInfo>(
                Info(provider, model, null)),
            CallOverride = selection => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = selection.ReasoningEffort,
            }),
        };
        var control = rig.Control(Route(effort: "high"));

        var options = await control.SetAsync("reasoning_effort", "");

        Assert.Null(control.Snapshot()!.ReasoningEffort);
        var reasoning = Assert.IsType<AcpReasoningConfigOption>(
            Assert.Single(options, option => option is AcpReasoningConfigOption));
        Assert.Equal("", reasoning.CurrentValue);
        Assert.Contains(reasoning.Values, value => value.Value.Length == 0);
    }

    [Fact]
    public async Task T371TheResolvedEffortWinsOverTheCatalogDefault()
    {
        var rig = new Rig
        {
            CallOverride = selection => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = new ReasoningEffortId("low"),
            }),
        };
        var control = rig.Control(Route(effort: "high"));

        await control.SetAsync("reasoning_effort", "high");

        Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T372AnUnknownEffortRejectsWithoutMovingTheNextTurn()
    {
        var rig = new Rig();
        var control = rig.Control(Route(effort: "high"));
        var before = control.Snapshot();

        await Assert.ThrowsAsync<AcpModelConfigException>(
            () => control.SetAsync("reasoning_effort", "nope").AsTask());

        Assert.Equal(before, control.Snapshot());
    }

    [Fact]
    public async Task T382APinnedTurnKeepsACopyOfTheSelection()
    {
        var control = new Rig().Control(Route(effort: "high"));
        var pinned = Route(effort: "low");
        control.PinTurn(1, pinned);

        pinned = pinned with { ReasoningEffort = new ReasoningEffortId("high") };

        Assert.Equal("low", control.Selection.Current!.ReasoningEffort!.Value.Value);
        await control.OptionsAsync().AsTask();
        Assert.Equal("low", control.Selection.Current!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public void T383ReleaseTurnOnlyReleasesTheExactTurn()
    {
        var control = new Rig().Control(Route(effort: "high"));
        control.PinTurn(7, Route(effort: "low"));

        control.ReleaseTurn(8);
        Assert.Equal("low", control.Selection.Current!.ReasoningEffort!.Value.Value);
        control.ReleaseTurn(7);
        Assert.Equal("high", control.Selection.Current!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T384TheUnpinnedSelectionFollowsLaterChanges()
    {
        var control = new Rig
        {
            CallOverride = selection => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = selection.ReasoningEffort,
            }),
        }.Control(Route(effort: "high"));

        await control.SetAsync("reasoning_effort", "low");

        Assert.Equal("low", control.Selection.Current!.ReasoningEffort!.Value.Value);
    }

    /// <summary>
    /// §1095：<c>options(signal)</c> 把请求取消分别透传给 <c>resolveCallConfig</c> 与
    /// <c>resolveModelInfo</c>（上游 <c>state(signal)</c> 两处用同一 token）。
    /// </summary>
    [Fact]
    public async Task OptionsForwardsTheRequestTokenToCatalogQueries()
    {
        var rig = new Rig();
        var control = rig.Control(Route());
        using var cts = new CancellationTokenSource();

        _ = await control.OptionsAsync(cts.Token).AsTask();

        Assert.NotEmpty(rig.CallTokens);
        Assert.All(rig.CallTokens, token => Assert.Equal(cts.Token, token));
        Assert.NotEmpty(rig.InfoTokens);
        Assert.All(rig.InfoTokens, token => Assert.Equal(cts.Token, token));
    }

    /// <summary>
    /// §1095：<c>set(configId, value, signal)</c> 把请求取消透传给全部目录查询——
    /// model 分支（先 state 再校验选择再收尾 state）与 reasoning 分支（先查 info 再解析选择）。
    /// </summary>
    [Fact]
    public async Task SetForwardsTheRequestTokenToCatalogQueries()
    {
        var rig = new Rig();
        var control = rig.Control(Route());
        using var cts = new CancellationTokenSource();

        _ = await control.SetAsync("reasoning_effort", "low", cts.Token).AsTask();
        Assert.NotEmpty(rig.CallTokens);
        Assert.All(rig.CallTokens, token => Assert.Equal(cts.Token, token));
        Assert.NotEmpty(rig.InfoTokens);
        Assert.All(rig.InfoTokens, token => Assert.Equal(cts.Token, token));

        rig.CallTokens.Clear();
        rig.InfoTokens.Clear();
        _ = await control.SetAsync("model", "[\"mock\",\"mock\"]", cts.Token).AsTask();
        Assert.NotEmpty(rig.CallTokens);
        Assert.All(rig.CallTokens, token => Assert.Equal(cts.Token, token));
        Assert.NotEmpty(rig.InfoTokens);
        Assert.All(rig.InfoTokens, token => Assert.Equal(cts.Token, token));
    }

    /// <summary>
    /// §1095：<c>state()</c> 像上游 <c>Promise.all(listProviders().map(...))</c> 一样
    /// 先并发启动每个 provider 的 <c>listModels</c> 再收齐（串行实现会卡在第一个查询），
    /// 收齐后的分组顺序仍按 <c>listProviders</c> 目录顺序。
    /// </summary>
    [Fact]
    public async Task OptionsStartsProviderCatalogListingsConcurrentlyAndKeepsProviderOrder()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        var rig = new Rig
        {
            Providers =
            [
                new LlmProviderInfo("alpha", "Alpha"),
                new LlmProviderInfo("beta", "Beta"),
            ],
            ModelsOverride = provider =>
            {
                if (Interlocked.Increment(ref arrived) == 2)
                {
                    started.TrySetResult();
                }

                return AwaitModelsAsync(provider);
            },
        };

        async ValueTask<IReadOnlyList<LlmModelInfo>> AwaitModelsAsync(string provider)
        {
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return [new LlmModelInfo { Provider = provider, Id = "m", Name = "M-" + provider }];
        }

        var control = rig.Control(Route("alpha", "m"));
        var pending = control.OptionsAsync().AsTask();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            release.TrySetResult();
            var options = await pending;

            var model = Assert.Single(options.OfType<AcpModelConfigOption>());
            Assert.Equal(["alpha", "beta"], model.Groups.Select(group => group.Group).ToArray());
            Assert.Equal("M-alpha", Assert.Single(model.Groups[0].Options).Name);
            Assert.Equal("M-beta", Assert.Single(model.Groups[1].Options).Name);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    /// <summary>
    /// §1095：<see cref="AcpModelCatalog.FromLlmRuntime"/> 把目录委托收到的 token
    /// 转发给宿主 <c>LlmRuntime</c> 的精确模型解析／调用配置解析（经适配器 signal 可观察）。
    /// </summary>
    [Fact]
    public async Task FromLlmRuntimeForwardsTheRequestTokenToRuntimeQueries()
    {
        var ctx = new Context();
        var adapter = new RecordingAdapter();
        try
        {
            var llm = new LlmRuntime(ctx);
            _ = llm.RegisterAdapter(["mock"], adapter);
            var control = new AcpModelControl(AcpModelCatalog.FromLlmRuntime(llm), Route());
            using var cts = new CancellationTokenSource();

            _ = await control.OptionsAsync(cts.Token).AsTask();

            Assert.NotEmpty(adapter.Signals);
            Assert.All(adapter.Signals, signal => Assert.Equal(cts.Token, signal));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    private sealed class RecordingAdapter : LlmAdapter
    {
        public List<CancellationToken> Signals { get; } = [];

        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
            Task.FromResult<IReadOnlyList<LlmModelInfo>>(
            [
                new LlmModelInfo { Provider = provider, Id = "mock", Name = "Mock" },
            ]);

        public override Task<LlmResolvedModelInfo> ResolveModelAsync(
            string provider, string model, CancellationToken signal = default)
        {
            Signals.Add(signal);
            return Task.FromResult(new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo(
                    [new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High")], null),
            });
        }

        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("catalog-only adapter");
    }
}
