namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// §1074 判据：<see cref="AcpSession"/> 会话模块本体——组合期 setup 把模型的初始选择与
/// 声明的 MCP 服务都装进 agent 作用域（发布前），并持有代理句柄到释放为止。
/// </summary>
public sealed class AcpSessionTests
{
    private static async Task InstallMinimalChainAsync(Context ctx)
    {
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
    }

    /// <summary>
    /// 上游 <c>AcpSession.create</c> 的组合期 setup：MCP 客户端在 agent 发布<b>之前</b>
    /// 挂到 agentCtx（不是别的 ctx）；场景同时带路由时两格都完成。
    /// </summary>
    [Fact]
    public async Task CreateMountsDeclaredMcpServerIntoAgentScopeBeforePublish()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            Context? mountedCtx = null;
            AcpMcpClientConfig? mountedConfig = null;
            var wasPublishedDuringSetup = true;
            var servers = new AcpMcpServer[]
            {
                new AcpMcpStdioServer(
                    "Fancy server!",
                    Environment.ProcessPath!,
                    new[] { "server.js" },
                    [new AcpMcpEntry("TOKEN", "secret")]),
            };

            var session = await AcpSession.CreateAsync(
                ctx,
                agents,
                "session-mcp",
                cwd,
                new Dsh.AgentLoop.AgentOptions { Provider = "scope-provider", Model = "scope-model" },
                servers,
                (agentCtx, config) =>
                {
                    mountedCtx = agentCtx;
                    mountedConfig = config;
                    wasPublishedDuringSetup = agents.Get(new SessionId("session-mcp")) is not null;
                    return default;
                });

            Assert.Equal("session-mcp", session.SessionId);
            Assert.Same(session.Agent, agents.Get(new SessionId("session-mcp")));
            Assert.True(session.Owns(session.Agent));
            Assert.False(wasPublishedDuringSetup);
            Assert.Same(session.Agent.Ctx, mountedCtx);

            var stdio = Assert.IsType<AcpMcpStdioConfig>(mountedConfig);
            Assert.Equal("Fancy_server_fc5fd8aa", stdio.ServerName);
            Assert.Equal(Environment.ProcessPath, stdio.Command);
            Assert.Equal("server.js", Assert.Single(stdio.Args));
            Assert.Equal("secret", stdio.Env["TOKEN"]);
            Assert.Equal(cwd, stdio.Cwd);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 任一声明不合法时 setup 在发布前拒绝：异常原样上抛（含可翻译的声明错误），
    /// agent 一个都不发布——与上游"一个配置都不会被挂载"同因。
    /// </summary>
    [Fact]
    public async Task CreateRejectsInvalidMcpDeclarationWithoutPublishingAnAgent()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var servers = new AcpMcpServer[]
            {
                new AcpMcpStdioServer("fixture", "relative.js", Array.Empty<string>(), []),
            };

            var error = await Assert.ThrowsAsync<AcpMcpConfigException>(
                () => AcpSession.CreateAsync(ctx, agents, "session-bad-mcp", cwd, null, servers));

            Assert.Contains("command must be an absolute path", error.Message, StringComparison.Ordinal);
            Assert.Null(agents.Get(new SessionId("session-bad-mcp")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 组合期 setup 的缺席规则：无路由且无声明时没有可装的格（返回 null，工厂不跑 setup）；
    /// 任一边在场就产出非空回调。
    /// </summary>
    [Fact]
    public void ComposeSetupIsAbsentOnlyWhenBothRouteAndServersAreAbsent()
    {
        var cwd = Path.GetTempPath();
        var server = new AcpMcpStdioServer(
            "fixture", Environment.ProcessPath!, Array.Empty<string>(), []);

        Assert.Null(AcpSession.ComposeSetup(null, [], cwd));
        Assert.Null(AcpSession.ComposeSetup(new Dsh.AgentLoop.AgentOptions(), [], cwd));
        Assert.NotNull(AcpSession.ComposeSetup(
            new Dsh.AgentLoop.AgentOptions(), [server], cwd));
        Assert.NotNull(AcpSession.ComposeSetup(
            new Dsh.AgentLoop.AgentOptions { Provider = "p", Model = "m" }, [], cwd));
        Assert.NotNull(AcpSession.ComposeSetup(
            null, [], cwd, null, new ModelSelectionRef()));
    }

    /// <summary>
    /// §1075：桥把会话控制器的 <see cref="ModelSelectionRef"/> 交给工厂时，setup install 的
    /// 就是这一份 ref（不是按 agentOptions 另造的副本）：初始装配用 ref 当前值（压过
    /// agentOptions），改 ref.Current 后同一 agent 下一次装配/请求立即跟着换。
    /// </summary>
    [Fact]
    public async Task SharedSelectionRefIsInstalledAndDrivesTheNextRequest()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var shared = new ModelSelectionRef
            {
                Current = new ModelSelection { Provider = "shared-provider", Model = "shared-model" },
            };
            var session = await AcpSession.CreateAsync(
                ctx,
                agents,
                "session-shared",
                cwd,
                new AgentOptions { Provider = "options-provider", Model = "options-model" },
                [],
                null,
                shared);

            var seed = new LlmCallConfig { Provider = "seed", Model = "seed" };
            var first = await RoutedRequestAsync(session.Agent, seed);
            Assert.Equal("shared-provider", first.Provider);
            Assert.Equal("shared-model", first.Model);

            shared.Current = new ModelSelection { Provider = "next-provider", Model = "next-model" };
            var second = await RoutedRequestAsync(session.Agent, seed);
            Assert.Equal("next-provider", second.Provider);
            Assert.Equal("next-model", second.Model);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>跑一次装配再走请求瀑布，取回 agent 作用域实际使用的调用配置。</summary>
    private static async Task<LlmCallConfig> RoutedRequestAsync(IAgent agent, LlmCallConfig seed)
    {
        var prompt = agent.Ctx.Get<SystemPrompt>(SystemPrompt.ServiceName)
            ?? throw new InvalidOperationException("test ctx lost systemPrompt service");
        _ = prompt.Assemble(new AssembleContext { Scope = agent, Agent = agent });
        return await AgentEvents.For(agent.Ctx, agent).RequestAsync(
            1, 0, CancellationToken.None, () => Task.FromResult(seed));
    }

    /// <summary>
    /// 上游 <c>owns(agent)</c> 与 <c>disposeAgent()</c> 两格：会话模块只认自己那个代理实例，
    /// 释放后代理从注册表消失；另一个会话的代理不受影响、也不被误认。
    /// </summary>
    [Fact]
    public async Task DisposeReleasesTheOwnedAgentAndOwnsOnlyThatInstance()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var first = await AcpSession.CreateAsync(ctx, agents, "session-a", cwd, null, []);
            var second = await AcpSession.CreateAsync(ctx, agents, "session-b", cwd, null, []);

            Assert.True(first.Owns(first.Agent));
            Assert.False(first.Owns(second.Agent));

            await first.DisposeAsync();

            Assert.Null(agents.Get(new SessionId("session-a")));
            Assert.NotNull(agents.Get(new SessionId("session-b")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static AcpModelCatalog SingleRouteCatalog() => new(
        () => [new LlmProviderInfo("mock", "Mock")],
        _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
            [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }]),
        (selection, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
        {
            Provider = selection.Provider,
            Model = selection.Model,
            ReasoningEffort = selection.ReasoningEffort,
        }),
        (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
        {
            Provider = provider,
            Id = model,
            Name = model,
            Reasoning = new LlmModelReasoningInfo(
                [new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low")], null),
        }));

    /// <summary>目录查询挂起直到 <paramref name="release"/> 的控制器目录（用来把拓扑发现卡在半途）。</summary>
    private static AcpModelCatalog HangingRouteCatalog(
        TaskCompletionSource discovered, TaskCompletionSource release)
    {
        async Task<IReadOnlyList<LlmModelInfo>> HangingModelsAsync()
        {
            discovered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }];
        }

        return new AcpModelCatalog(
            () => [new LlmProviderInfo("mock", "Mock")],
            _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(HangingModelsAsync()),
            (selection, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = selection.ReasoningEffort,
            }),
            (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo(
                    [new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low")], null),
            }));
    }

    /// <summary>带 token 记录的目录控制器，用来观察配置面把请求取消透传到哪。</summary>
    private static AcpModelControl TokenCatalogControl(
        List<CancellationToken> callTokens, List<CancellationToken> infoTokens) =>
        new(
            new AcpModelCatalog(
                () => [new LlmProviderInfo("mock", "Mock")],
                _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
                    [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }]),
                (selection, cancellationToken) =>
                {
                    callTokens.Add(cancellationToken);
                    return new ValueTask<LlmCallConfig>(new LlmCallConfig
                    {
                        Provider = selection.Provider,
                        Model = selection.Model,
                        ReasoningEffort = selection.ReasoningEffort,
                    });
                },
                (provider, model, cancellationToken) =>
                {
                    infoTokens.Add(cancellationToken);
                    return new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
                    {
                        Provider = provider,
                        Id = model,
                        Name = model,
                        Reasoning = new LlmModelReasoningInfo(
                            [
                                new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low"),
                                new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                            ], null),
                    });
                }),
            new ModelSelection { Provider = "mock", Model = "mock" });

    private static void AssertAllTokensEqual(CancellationToken expected, List<CancellationToken> actual)
    {
        Assert.NotEmpty(actual);
        Assert.All(actual, token => Assert.Equal(expected, token));
    }

    /// <summary>
    /// §1095：<c>AcpSession.ConfigOptionsAsync(signal)</c>／<c>SetConfigAsync(..., signal)</c>
    /// 把请求取消原样交给绑定控制器的目录查询（上游 <c>configOptions(signal)</c>／
    /// <c>setConfig(..., signal)</c> 的透传）。
    /// </summary>
    [Fact]
    public async Task ConfigSurfacesForwardTheRequestTokenToTheBoundControl()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var callTokens = new List<CancellationToken>();
            var infoTokens = new List<CancellationToken>();
            var control = TokenCatalogControl(callTokens, infoTokens);
            var session = await AcpSession.CreateAsync(
                ctx, agents, "session-config-token", cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);
            session.BindModelControl(control, new AcpOutputTail((_, _) => { }));
            using var cts = new CancellationTokenSource();

            _ = await session.ConfigOptionsAsync(cts.Token);
            AssertAllTokensEqual(cts.Token, callTokens);
            AssertAllTokensEqual(cts.Token, infoTokens);

            callTokens.Clear();
            infoTokens.Clear();
            _ = await session.SetConfigAsync("reasoning_effort", "low", cts.Token);
            AssertAllTokensEqual(cts.Token, callTokens);
            AssertAllTokensEqual(cts.Token, infoTokens);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1095：<c>session/new</c> 请求的取消原样交给已登记会话的
    /// <c>ConfigOptionsAsync(signal)</c>（上游 <c>newSession(params, signal)</c> →
    /// <c>record.configOptions(signal)</c>）。
    /// </summary>
    [Fact]
    public async Task NewForwardsTheRequestTokenToSessionConfigOptions()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var callTokens = new List<CancellationToken>();
            var infoTokens = new List<CancellationToken>();
            var control = TokenCatalogControl(callTokens, infoTokens);
            var table = new AcpHandlerTable();
            var registry = new AcpSessionRegistry();
            AcpBridgeHandlers.Register(
                table,
                registry,
                modelControlFactory: _ => control,
                agentCreator: async (sessionId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                    await AcpSession.CreateAsync(
                        ctx, agents, sessionId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));
            using var cts = new CancellationTokenSource();

            var result = await table.DispatchAsync("session/new", new JsonObject
            {
                ["cwd"] = cwd,
                ["mcpServers"] = new JsonArray(),
            }, cts.Token);

            Assert.NotNull(result);
            AssertAllTokensEqual(cts.Token, callTokens);
            AssertAllTokensEqual(cts.Token, infoTokens);

            // 同一桥登记的会话才走 owned.SetConfigAsync；请求取消同样必须原样到达控制器。
            callTokens.Clear();
            infoTokens.Clear();
            _ = await table.DispatchAsync("session/set_config_option", new JsonObject
            {
                ["sessionId"] = "sess_000001",
                ["configId"] = "reasoning_effort",
                ["value"] = "low",
            }, cts.Token);
            AssertAllTokensEqual(cts.Token, callTokens);
            AssertAllTokensEqual(cts.Token, infoTokens);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1095：<c>session/resume</c> 请求的取消原样交给恢复会话的
    /// <c>ConfigOptionsAsync(signal)</c>（上游 <c>resumeSession(params, signal)</c> →
    /// <c>record.configOptions(signal)</c>）。
    /// </summary>
    [Fact]
    public async Task ResumeForwardsTheRequestTokenToSessionConfigOptions()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var sessionId = registry.Create(cwd);
            Assert.True(registry.Close(sessionId));
            var callTokens = new List<CancellationToken>();
            var infoTokens = new List<CancellationToken>();
            var control = TokenCatalogControl(callTokens, infoTokens);
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                modelControlFactory: _ => control,
                agentResumer: async (resumedId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                    await AcpSession.CreateAsync(
                        ctx, agents, resumedId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));
            using var cts = new CancellationTokenSource();

            var result = await table.DispatchAsync("session/resume", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["cwd"] = cwd,
                ["mcpServers"] = new JsonArray(),
            }, cts.Token);

            Assert.NotNull(result);
            AssertAllTokensEqual(cts.Token, callTokens);
            AssertAllTokensEqual(cts.Token, infoTokens);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1080：会话模块承载上游 <c>configOptions</c>／<c>setConfig</c>／<c>ownsSession</c>——
    /// 未绑定控制器时配置面 fail-loud（不是假成功）；绑定后选项投影与变更读写的都是同一份
    /// 绑定控制器；<c>ownsSession</c> 只认本会话代理的会话引用；<c>MarkClosing</c> 后配置读写
    /// 按 <c>session is closing</c> 拒绝且变更不落到控制器、拓扑通知不再发布。
    /// </summary>
    [Fact]
    public async Task ConfigSurfaceServesBoundControlAndRejectsWhileClosing()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var control = new AcpModelControl(
                SingleRouteCatalog(),
                new ModelSelection { Provider = "mock", Model = "mock" });
            var session = await AcpSession.CreateAsync(
                ctx, agents, "session-config", cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);
            var other = await AcpSession.CreateAsync(
                ctx, agents, "session-other-config", cwd, null, []);

            // 未绑定控制器：配置面必须 fail-loud，而不是空数组/假成功。
            var unbound = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.ConfigOptionsAsync().AsTask());
            Assert.Equal(AcpProtocolError.InternalErrorCode, unbound.Code);
            Assert.Equal("session model control is not bound", unbound.Message);

            Assert.True(session.OwnsSession(session.Agent.Session));
            Assert.False(session.OwnsSession(other.Agent.Session));
            Assert.Throws<ArgumentNullException>(() => session.OwnsSession(null!));

            var updates = new List<(string SessionId, JsonObject Update)>();
            var tail = new AcpOutputTail((id, update) => updates.Add((id, update)));
            Assert.Null(session.ModelControl);
            session.BindModelControl(control, tail);
            Assert.Same(control, session.ModelControl);
            Assert.Throws<InvalidOperationException>(() => session.BindModelControl(control));
            Assert.Equal(TaskStatus.RanToCompletion, session.DrainUpdatesAsync().Status);

            var listed = await session.ConfigOptionsAsync();
            var modelOption = Assert.IsType<AcpModelConfigOption>(
                Assert.Single(listed, option => option.Id == "model"));
            Assert.Equal("[\"mock\",\"mock\"]", modelOption.CurrentValue);

            var changed = await session.SetConfigAsync("reasoning_effort", "low");
            var reasoning = Assert.Single(changed.OfType<AcpReasoningConfigOption>());
            Assert.Equal("low", reasoning.CurrentValue);
            Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);

            session.MarkClosing();
            var configRejected = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.ConfigOptionsAsync().AsTask());
            Assert.True(configRejected.IsInvalidParams);
            Assert.Equal("session is closing: session-config", configRejected.Message);

            var setRejected = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.SetConfigAsync("reasoning_effort", "high").AsTask());
            Assert.True(setRejected.IsInvalidParams);
            Assert.Equal("session is closing: session-config", setRejected.Message);
            Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);

            session.TopologyChanged();
            await session.DrainUpdatesAsync();
            Assert.Empty(updates);

            // 拓扑发现在途时进入 closing：发现完成后的复检必须丢弃这次发布（不是只在入口挡）。
            var discovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseDiscovery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lateControl = new AcpModelControl(
                HangingRouteCatalog(discovered, releaseDiscovery),
                new ModelSelection { Provider = "mock", Model = "mock" });
            var lateFrames = new List<(string SessionId, JsonObject Update)>();
            var lateTail = new AcpOutputTail((id, update) => lateFrames.Add((id, update)));
            var late = await AcpSession.CreateAsync(
                ctx, agents, "session-config-late-close", cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);
            late.BindModelControl(lateControl, lateTail);
            late.TopologyChanged();
            await discovered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            late.MarkClosing();
            releaseDiscovery.TrySetResult();
            await Task.Delay(50);
            Assert.Empty(lateFrames);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1080：<c>topologyChanged</c> 重新发现完整配置选项后，把 <c>config_option_update</c>
    /// 排到输出尾上（排在此前在途的助手投递之后，不阻塞调用方；后续 drain 等它完成）。
    /// 断言"在途投递释放前不出现帧、释放后它才是尾帧"，绕过输出尾直接发通知会提前出现。
    /// </summary>
    [Fact]
    public async Task TopologyChangedQueuesConfigUpdateBehindPendingOutput()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var control = new AcpModelControl(
                SingleRouteCatalog(),
                new ModelSelection { Provider = "mock", Model = "mock" });
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var delivery = new AcpDeliveryServices(true, async _ =>
            {
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
                return new AcpStoredImage(
                    new ImageAttachmentRef(
                        new AttachmentId("sha256:" + new string('0', 64)),
                        ImageMediaType.Png, 0, 0, 0),
                    []);
            });
            var frames = new List<(string SessionId, JsonObject Update)>();
            var tail = new AcpOutputTail((id, update) => frames.Add((id, update)), delivery);
            var session = await AcpSession.CreateAsync(
                ctx, agents, "session-topology", cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);
            session.BindModelControl(control, tail);

            var imageRef = new ImageAttachmentRef(
                new AttachmentId("sha256:" + new string('0', 64)),
                ImageMediaType.Png, 0, 0, 0);
            var pending = tail.DeliverAsync(
                session.SessionId,
                new AssistantMessageEvent(
                    1, 1,
                    new AssistantMessage(
                        new MessageId("m-topology"),
                        [new ImageBlock(imageRef)],
                        new ModelMessageSource("mock", "mock")),
                    [], null)
                {
                    SurfaceOp = SurfaceOp.Append,
                });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            session.TopologyChanged();
            await Task.Delay(50);
            Assert.DoesNotContain(frames, frame =>
                frame.Update["sessionUpdate"]?.GetValue<string>() == "config_option_update");
            var drain = session.DrainUpdatesAsync();
            Assert.False(drain.IsCompleted);

            release.TrySetResult();
            await drain.WaitAsync(TimeSpan.FromSeconds(2));
            await pending.WaitAsync(TimeSpan.FromSeconds(2));

            var last = frames[^1];
            Assert.Equal(session.SessionId, last.SessionId);
            Assert.Equal("config_option_update", last.Update["sessionUpdate"]!.GetValue<string>());
            var option = last.Update["configOptions"]!.AsArray()
                .Single(candidate => candidate!["id"]!.GetValue<string>() == "model")!;
            Assert.Equal("[\"mock\",\"mock\"]", option["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static JsonObject PromptParams(string sessionId, string text) => new()
    {
        ["sessionId"] = sessionId,
        ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
    };

    private static JsonObject ImagePromptParams(string sessionId) => new()
    {
        ["sessionId"] = sessionId,
        ["prompt"] = new JsonArray(new JsonObject
        {
            ["type"] = "image",
            ["data"] = "AQ==",
            ["mimeType"] = "image/png",
        }),
    };

    private static async Task<(AcpSession Session, AcpSessionRegistry Registry, List<string> Order, List<string> Released)>
        CreateClosableSessionAsync(
            Context ctx,
            AgentRegistry agents,
            Func<CreateAgentOptions, AgentHandle>? handleFactory = null)
    {
        var cwd = Path.GetTempPath();
        var registry = new AcpSessionRegistry();
        var sessionId = registry.Create(cwd);
        var order = new List<string>();
        var released = new List<string>();
        _ = agents.SetFactory(new InlineAgentFactory(handleFactory ?? (options =>
            new AgentHandle(new MinimalAgent(options.SessionId), () =>
            {
                order.Add("dispose");
                return Task.CompletedTask;
            }))));
        var session = await AcpSession.CreateAsync(ctx, agents, sessionId, cwd, null, []);
        return (session, registry, order, released);
    }

    private static AcpSessionLifecycle NewLifecycle(
        AcpPromptExecutor? promptExecutor = null,
        Action<string, JsonObject>? sink = null,
        Action<string>? cancelAutonomous = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, bool>? agentIdle = null,
        AcpCloseCoordinator? closings = null,
        Func<string, bool>? isRegistered = null,
        Action<string>? saveSelection = null,
        Action<string>? releaseOwned = null,
        Func<string, Task>? agentWhenIdle = null,
        Func<string, Task>? closeSubagentDrainer = null,
        bool imagePromptEnabled = false,
        AcpAdmissionServices? admissionServices = null,
        AcpClaimedTurnRegistry? claimedTurns = null,
        Func<string, IAgent?>? agentOf = null,
        AcpPendingSelectionRegistry? pendingSelections = null) => new()
    {
        ImagePromptEnabled = imagePromptEnabled,
        AdmissionServices = admissionServices,
        Cancellations = new AcpPromptCancellation(),
        PromptErrors = new AcpPromptErrorRegistry(),
        CancelCompletions = new AcpCancelCompletionRegistry(),
        ClaimedTurns = claimedTurns ?? new AcpClaimedTurnRegistry(),
        PendingSelections = pendingSelections ?? new AcpPendingSelectionRegistry(),
        OutputFailures = new AcpOutputFailureRegistry(),
        PromptExecutor = promptExecutor,
        SessionUpdateSink = sink,
        CancelAutonomousWork = cancelAutonomous,
        CloseFlusher = closeFlusher,
        AgentIdle = agentIdle,
        AgentOf = agentOf,
        AgentWhenIdle = agentWhenIdle,
        CloseSubagentDrainer = closeSubagentDrainer,
        Closings = closings,
        IsRegistered = isRegistered,
        SaveSelection = saveSelection,
        ReleaseOwned = releaseOwned,
    };

    /// <summary>
    /// §1081：会话模块承载上游 <c>prompt</c> 方法面——生命周期接缝未绑定时 fail loud；
    /// 绑定后一次 prompt 走完整编排（准入解析、执行器、消息/用量帧、回合钉住 finally 释放），
    /// 同会话第二条在途 prompt 按 <c>already in flight</c> 拒绝、取消后结算为 <c>cancelled</c>，
    /// closing 置位后按 <c>session is closing</c> 拒绝且不触达执行器。
    /// </summary>
    [Fact]
    public async Task PromptLifecycleSurfaceRunsAdmissionRejectsInFlightAndClosing()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var control = new AcpModelControl(
                SingleRouteCatalog(), new ModelSelection { Provider = "mock", Model = "mock" });
            var frames = new List<(string SessionId, JsonObject Update)>();
            var tail = new AcpOutputTail((id, update) => frames.Add((id, update)));
            var calls = 0;
            JsonArray? seenPrompt = null;
            var session = await AcpSession.CreateAsync(
                ctx, agents, "session-lifecycle", cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);

            // 未绑生命周期接缝：prompt 面 fail loud（不是假装成功）。
            Assert.False(session.IsLifecycleBound);
            var unbound = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(PromptParams("session-lifecycle", "hi"), CancellationToken.None));
            Assert.Equal(AcpProtocolError.InternalErrorCode, unbound.Code);
            Assert.Equal("session lifecycle is not bound", unbound.Message);

            session.BindLifecycle(NewLifecycle(
                promptExecutor: (_, prompt, _) =>
                {
                    Interlocked.Increment(ref calls);
                    seenPrompt = prompt;
                    return Task.FromResult(new AcpPromptResult("end_turn", "hello", 3, 100));
                },
                sink: (id, update) => frames.Add((id, update))));
            session.BindModelControl(control, tail);
            Assert.True(session.IsLifecycleBound);
            Assert.Throws<InvalidOperationException>(() => session.BindLifecycle(NewLifecycle()));

            var stopReason = await session.PromptAsync(
                PromptParams("session-lifecycle", "hi"), CancellationToken.None);
            Assert.Equal("end_turn", stopReason);
            Assert.Equal(1, calls);
            var block = Assert.Single(seenPrompt!, candidate =>
                candidate!["type"]!.GetValue<string>() == "text")!;
            Assert.Equal("hi", block["text"]!.GetValue<string>());
            Assert.Contains(frames, frame =>
                frame.Update["sessionUpdate"]?.GetValue<string>() == "agent_message_chunk");
            Assert.Contains(frames, frame =>
                frame.Update["sessionUpdate"]?.GetValue<string>() == "usage_update");
            Assert.Equal("mock", control.Selection.Current?.Provider);

            // 结构不合法的 prompt 在准入门被拒，单飞槽释放后仍可再跑。
            var malformed = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(
                    new JsonObject { ["sessionId"] = "session-lifecycle" }, CancellationToken.None));
            Assert.True(malformed.IsInvalidParams);
            Assert.Equal("session/prompt requires a prompt array", malformed.Message);

            // 同会话第二条在途 prompt：single-flight 拒绝。
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var busy = await AcpSession.CreateAsync(
                ctx, agents, "session-lifecycle-busy", cwd, null, []);
            busy.BindLifecycle(NewLifecycle(promptExecutor: async (_, _, token) =>
            {
                started.TrySetResult();
                try
                {
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new AcpPromptResult("cancelled");
                }
                return new AcpPromptResult("end_turn");
            }));
            var first = busy.PromptAsync(
                PromptParams("session-lifecycle-busy", "one"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var inFlight = await Assert.ThrowsAsync<AcpRequestException>(
                () => busy.PromptAsync(
                    PromptParams("session-lifecycle-busy", "two"), CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.True(inFlight.IsInvalidParams);
            Assert.Equal("a prompt is already in flight for this session", inFlight.Message);

            busy.Cancel();
            Assert.Equal("cancelled", await first.WaitAsync(TimeSpan.FromSeconds(5)));
            release.TrySetResult();

            // closing 置位后 prompt 被拒且不触达执行器。
            busy.MarkClosing();
            var closing = await Assert.ThrowsAsync<AcpRequestException>(
                () => busy.PromptAsync(
                    PromptParams("session-lifecycle-busy", "late"), CancellationToken.None));
            Assert.True(closing.IsInvalidParams);
            Assert.Equal("session is closing: session-lifecycle-busy", closing.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1081：会话模块承载上游 <c>cancel</c> 方法面——在途 prompt 时取消令牌并与执行器
    /// 结算 cancelled，且不委派自主工作取消；无在途 prompt 时把取消交回宿主的自主工作口。
    /// </summary>
    [Fact]
    public async Task CancelSurfaceStopsActivePromptAndDelegatesAutonomousWhenIdle()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var cancelled = new List<string>();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var session = await AcpSession.CreateAsync(
                ctx, agents, "session-cancel-surface", cwd, null, []);
            session.BindLifecycle(NewLifecycle(
                promptExecutor: async (_, _, token) =>
                {
                    started.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return new AcpPromptResult("cancelled");
                    }
                    return new AcpPromptResult("end_turn");
                },
                cancelAutonomous: cancelled.Add));

            var prompt = session.PromptAsync(
                PromptParams("session-cancel-surface", "hang"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.Cancel();
            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Empty(cancelled);

            // 无在途 prompt：取消交回宿主自主工作取消（上游 agent.cancel）。
            session.Cancel();
            Assert.Equal(new[] { "session-cancel-surface" }, cancelled);

            // 有代理观察能力但无 settle 排空接缝时，取消仍要等代理真回 idle 才结算。
            var gatedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gated = await AcpSession.CreateAsync(
                ctx, agents, "session-cancel-gated", cwd, null, []);
            gated.BindLifecycle(NewLifecycle(
                promptExecutor: async (_, _, token) =>
                {
                    gatedStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return new AcpPromptResult("cancelled");
                    }
                    return new AcpPromptResult("end_turn");
                },
                agentIdle: _ => false));
            var gatedPrompt = gated.PromptAsync(
                PromptParams("session-cancel-gated", "hang"), CancellationToken.None);
            await gatedStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            gated.Cancel();
            await Task.Delay(100);
            Assert.False(gatedPrompt.IsCompleted);
            gated.OnAgentStatus(AgentStatus.Running);
            await Task.Delay(100);
            Assert.False(gatedPrompt.IsCompleted);
            gated.OnAgentStatus(AgentStatus.Idle);
            Assert.Equal("cancelled", await gatedPrompt.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1081：会话模块承载上游 <c>close</c> 编排——一进入就同步置 closing（prompt 被拒）、
    /// 取消在途 prompt 并等其结算 cancelled、保存选择快照、经协调器 flush 一次后释放代理句柄
    /// 并把会话模块移出桥表；并发/重复 close 复用同一次 teardown，注册表同步收口并释放取消槽。
    /// </summary>
    [Fact]
    public async Task CloseSurfaceCancelsPromptFlushesDisposesAndSharesOneTeardown()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var sessionId = registry.Create(cwd);
            var closings = new AcpCloseCoordinator(registry);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFlush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var flushes = 0;
            var saved = new List<string>();
            var released = new List<string>();
            var session = await AcpSession.CreateAsync(
                ctx, agents, sessionId, cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);
            session.BindLifecycle(NewLifecycle(
                promptExecutor: async (_, _, token) =>
                {
                    started.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return new AcpPromptResult("cancelled");
                    }
                    return new AcpPromptResult("end_turn");
                },
                closeFlusher: async _ =>
                {
                    Interlocked.Increment(ref flushes);
                    flushStarted.TrySetResult();
                    await releaseFlush.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                },
                closings: closings,
                isRegistered: registry.Contains,
                saveSelection: saved.Add,
                releaseOwned: released.Add));

            var prompt = session.PromptAsync(PromptParams(sessionId, "hang"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var closeTask = session.CloseAsync("session close");
            var rejected = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(PromptParams(sessionId, "late"), CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.True(rejected.IsInvalidParams);
            Assert.Equal($"session is closing: {sessionId}", rejected.Message);
            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { sessionId }, saved);
            await flushStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            var second = session.CloseAsync("session close");
            Assert.Same(closeTask, second);
            await Task.Delay(50);
            Assert.Equal(1, flushes);
            Assert.False(closeTask.IsCompleted);

            releaseFlush.TrySetResult();
            await closeTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, flushes);
            Assert.Equal(new[] { sessionId }, released);
            Assert.Null(agents.Get(new SessionId(sessionId)));
            Assert.False(registry.Contains(sessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1081：close 的 flush 失败不能吞掉——协调器按 <c>session close failed: …</c> 报告，
    /// 代理句柄仍被释放且桥表记录已移出（与上游"flush 失败也照样 disposeAgent"同因）。
    /// </summary>
    [Fact]
    public async Task CloseSurfaceReportsFlushFailureButStillDisposesAgent()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var sessionId = registry.Create(cwd);
            var released = new List<string>();
            var session = await AcpSession.CreateAsync(
                ctx, agents, sessionId, cwd, null, []);
            session.BindLifecycle(NewLifecycle(
                closeFlusher: _ => Task.FromException(new IOException("boom")),
                closings: new AcpCloseCoordinator(registry),
                isRegistered: registry.Contains,
                releaseOwned: released.Add));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.CloseAsync("session close"));
            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("session close failed: ACP session persistence flush failed: boom", error.Message);
            Assert.Equal(new[] { sessionId }, released);
            Assert.Null(agents.Get(new SessionId(sessionId)));
            Assert.False(registry.Contains(sessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1081：会话模块承载上游四个事件回调——<c>onSessionEvent</c> 只认本会话会话引用，
    /// 把助手消息排到输出尾并按 <c>turn/end</c> 记终局与释放回合钉住；<c>onInboxClaimed</c>
    /// 绑回合；<c>onAgentError</c> 只认已入队的在途 prompt；<c>onAgentStatus</c> 只在已发出
    /// 取消且已入队时推进取消完成门；未绑接缝的会话调用这些回调 fail loud。
    /// </summary>
    [Fact]
    public async Task EventCallbacksRouteProjectionClaimsErrorsAndStatusThroughBoundLifecycle()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var control = new AcpModelControl(
                SingleRouteCatalog(), new ModelSelection { Provider = "mock", Model = "mock" });
            var promptErrors = new AcpPromptErrorRegistry();
            var cancelCompletions = new AcpCancelCompletionRegistry();
            var claimedTurns = new AcpClaimedTurnRegistry();
            var outputFailures = new AcpOutputFailureRegistry();
            var frames = new List<(string SessionId, JsonObject Update)>();
            var tail = new AcpOutputTail((id, update) => frames.Add((id, update)));
            var session = await AcpSession.CreateAsync(
                ctx, agents, "session-events", cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);
            var other = await AcpSession.CreateAsync(
                ctx, agents, "session-events-other", cwd, null, []);
            session.BindModelControl(control, tail);
            session.BindLifecycle(new AcpSessionLifecycle
            {
                Cancellations = new AcpPromptCancellation(),
                PromptErrors = promptErrors,
                CancelCompletions = cancelCompletions,
                ClaimedTurns = claimedTurns,
                PendingSelections = new AcpPendingSelectionRegistry(),
                OutputFailures = outputFailures,
            });

            var unbound = Assert.Throws<AcpRequestException>(() => other.OnAgentError(new Exception("x")));
            Assert.Equal(AcpProtocolError.InternalErrorCode, unbound.Code);
            Assert.Equal("session lifecycle is not bound", unbound.Message);
            Assert.Throws<AcpRequestException>(() => other.OnInboxClaimed(1));
            Assert.Throws<AcpRequestException>(() => other.OnAgentStatus(AgentStatus.Idle));
            Assert.Throws<AcpRequestException>(() =>
                other.OnSessionEvent(other.Agent.Session, new TurnEndEvent(1, new CompletedTurnEnd())));

            // claim→turn 归属。
            claimedTurns.Begin("session-events");
            session.OnInboxClaimed(7);
            Assert.True(claimedTurns.IsClaimed("session-events"));
            Assert.Equal(7, claimedTurns.Turn("session-events"));

            // 别会话的会话引用被挡：既不投影、也不记终局。
            session.OnSessionEvent(other.Agent.Session, new AssistantMessageEvent(
                1, 7,
                new AssistantMessage(
                    new MessageId("m-foreign"), [new TextBlock("foreign")], new ModelMessageSource("mock", "mock")),
                [], null)
            {
                SurfaceOp = SurfaceOp.Append,
            });
            session.OnSessionEvent(other.Agent.Session, new TurnEndEvent(7, new CompletedTurnEnd()));
            await session.DrainUpdatesAsync();
            Assert.Empty(frames);
            Assert.Null(claimedTurns.EndReason("session-events"));

            // 本会话助手消息排到输出尾（按序投影成 agent_message_chunk）。
            session.OnSessionEvent(session.Agent.Session, new AssistantMessageEvent(
                1, 7,
                new AssistantMessage(
                    new MessageId("m-events"), [new TextBlock("hello")], new ModelMessageSource("mock", "mock")),
                [], null)
            {
                SurfaceOp = SurfaceOp.Append,
            });
            await session.DrainUpdatesAsync();
            var chunk = Assert.Single(frames);
            Assert.Equal("session-events", chunk.SessionId);
            Assert.Equal("agent_message_chunk", chunk.Update["sessionUpdate"]!.GetValue<string>());
            Assert.Equal("hello", chunk.Update["content"]!["text"]!.GetValue<string>());

            // turn/end：同回合终局归属 + 释放该回合的模型选择钉住。
            control.PinTurn(7, new ModelSelection { Provider = "pinned", Model = "pinned" });
            Assert.Equal("pinned", control.Selection.Current?.Provider);
            session.OnSessionEvent(session.Agent.Session, new TurnEndEvent(7, new CompletedTurnEnd()));
            Assert.IsType<CompletedTurnEnd>(claimedTurns.EndReason("session-events"));
            Assert.Equal("mock", control.Selection.Current?.Provider);

            // agent 错误：未入队不认领，已入队才认领。
            promptErrors.Begin("session-events");
            session.OnAgentError(new InvalidOperationException("early"));
            Assert.Null(promptErrors.Take("session-events"));
            promptErrors.Begin("session-events");
            promptErrors.MarkQueued("session-events");
            session.OnAgentError(new InvalidOperationException("queued boom"));
            Assert.Equal("queued boom", promptErrors.Take("session-events"));

            // 代理状态：已入队且已发出取消后，idle 才推进取消完成门。
            cancelCompletions.Begin("session-events");
            cancelCompletions.MarkQueued("session-events");
            cancelCompletions.Cancel("session-events", agentWasIdle: false);
            Assert.False(cancelCompletions.IsCompleted("session-events"));
            session.OnAgentStatus(AgentStatus.Running);
            Assert.False(cancelCompletions.IsCompleted("session-events"));
            session.OnAgentStatus(AgentStatus.Idle);
            Assert.True(cancelCompletions.IsCompleted("session-events"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1102：上游 <c>onSessionEvent</c> 的 <c>turn/start</c> 在投影之前换掉已认领回合并清掉
    /// 旧终局——重试回合的 end 能结算本条 prompt，旧回合的迟到 end 不能；结算摘表后
    /// 的 start 也不能给下一条 prompt 预占回合。
    /// </summary>
    [Fact]
    public async Task RetryTurnStartAdoptsTheClaimAndDropsTheOldEndReason()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var claimedTurns = new AcpClaimedTurnRegistry();
            var (session, _, _, _) = await CreateClosableSessionAsync(ctx, agents);
            var sessionId = session.SessionId;
            session.BindLifecycle(NewLifecycle(claimedTurns: claimedTurns));

            claimedTurns.Begin(sessionId);
            session.OnInboxClaimed(7);
            session.OnSessionEvent(session.Agent.Session, new TurnEndEvent(7, new MaxTokensTurnEnd()));
            Assert.IsType<MaxTokensTurnEnd>(claimedTurns.EndReason(sessionId));

            session.OnSessionEvent(session.Agent.Session, new TurnStartEvent(9));
            Assert.Equal(9, claimedTurns.Turn(sessionId));
            Assert.Null(claimedTurns.EndReason(sessionId));

            session.OnSessionEvent(session.Agent.Session, new TurnEndEvent(7, new CompletedTurnEnd()));
            Assert.Null(claimedTurns.EndReason(sessionId));
            var recovered = new CompletedTurnEnd();
            session.OnSessionEvent(session.Agent.Session, new TurnEndEvent(9, recovered));
            Assert.Same(recovered, claimedTurns.EndReason(sessionId));
            Assert.Same(recovered, claimedTurns.Take(sessionId));

            session.OnSessionEvent(session.Agent.Session, new TurnStartEvent(10));
            Assert.Null(claimedTurns.Turn(sessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1102：claim 之前的 <c>turn/start</c> 与别会话引用的 start 都不能改本会话的回合归属
    /// （上游 <c>inflight?.turn</c> 门 + 本仓 <c>ownsSession</c> 引用相等门）。
    /// </summary>
    [Fact]
    public async Task TurnStartBeforeClaimOrFromForeignSessionIsIgnored()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var claimedTurns = new AcpClaimedTurnRegistry();
            var (session, _, _, _) = await CreateClosableSessionAsync(ctx, agents);
            var sessionId = session.SessionId;
            var other = Session.Create(new SessionId("session-turn-start-other"));
            session.BindLifecycle(NewLifecycle(claimedTurns: claimedTurns));

            claimedTurns.Begin(sessionId);
            session.OnSessionEvent(session.Agent.Session, new TurnStartEvent(4));
            Assert.Null(claimedTurns.Turn(sessionId));

            session.OnInboxClaimed(7);
            session.OnSessionEvent(other, new TurnStartEvent(9));
            Assert.Equal(7, claimedTurns.Turn(sessionId));
            Assert.Null(claimedTurns.EndReason(sessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1103：上游 <c>prompt</c> 在准入前先查 <c>ctx.agents.get(agent.id) === agent</c>；
    /// 已回收的代理连准入都不该进，更不能触达执行器。
    /// </summary>
    [Fact]
    public async Task PromptBeforeAdmissionRejectsRetiredAgent()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var saved = 0;
            var resolved = 0;
            var calls = 0;
            var services = new AcpAdmissionServices(
                true,
                (images, _) =>
                {
                    saved += images.Count;
                    var refs = new List<ImageAttachmentRef>(images.Count);
                    for (var i = 0; i < images.Count; i++)
                    {
                        refs.Add(new ImageAttachmentRef(
                            new AttachmentId("sha256:before-" + i),
                            ImageMediaType.Png, images[i].Data.LongLength, 1, 1));
                    }
                    return new ValueTask<IReadOnlyList<ImageAttachmentRef>>(refs);
                },
                true,
                (provider, model, _) =>
                {
                    resolved++;
                    return new ValueTask<LlmModelInfo?>(new LlmModelInfo
                    {
                        Provider = provider,
                        Id = model,
                        Name = model,
                        InputModalities = [ModelModality.Text, ModelModality.Image],
                    });
                });
            var (session, _, _, _) = await CreateClosableSessionAsync(ctx, agents);
            session.BindModelControl(
                new AcpModelControl(
                    SingleRouteCatalog(),
                    new ModelSelection { Provider = "mock", Model = "mock" }));
            session.BindLifecycle(NewLifecycle(
                promptExecutor: (_, _, _) =>
                {
                    calls++;
                    return Task.FromResult(new AcpPromptResult("end_turn"));
                },
                agentOf: _ => null,
                imagePromptEnabled: true,
                admissionServices: services));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(ImagePromptParams(session.SessionId), CancellationToken.None));
            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("prompt was not queued: the agent was disposed outside the bridge", error.Message);
            Assert.Equal(0, saved);
            Assert.Equal(0, resolved);
            Assert.Equal(0, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1103：上游 <c>turns.spec.ts:448-471</c>——图片内容已准入保存、但代理在存储期间被回收时，
    /// 入队前的第二道门必须拒掉这条 prompt，附件已保存而执行器零调用。
    /// </summary>
    [Fact]
    public async Task PromptAfterAdmissionRejectsAgentRetiredDuringStorage()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var saved = 0;
            var calls = 0;
            IAgent? registered = null;
            var services = new AcpAdmissionServices(
                true,
                (images, _) =>
                {
                    saved += images.Count;
                    var refs = new List<ImageAttachmentRef>(images.Count);
                    for (var i = 0; i < images.Count; i++)
                    {
                        refs.Add(new ImageAttachmentRef(
                            new AttachmentId("sha256:" + i),
                            ImageMediaType.Png, images[i].Data.LongLength, 1, 1));
                    }
                    return new ValueTask<IReadOnlyList<ImageAttachmentRef>>(refs);
                },
                true,
                async (provider, model, _) =>
                {
                    started.TrySetResult();
                    await release.Task.ConfigureAwait(false);
                    return new LlmModelInfo
                    {
                        Provider = provider,
                        Id = model,
                        Name = model,
                        InputModalities = [ModelModality.Text, ModelModality.Image],
                    };
                });
            var (session, _, _, _) = await CreateClosableSessionAsync(ctx, agents);
            registered = session.Agent;
            session.BindModelControl(
                new AcpModelControl(
                    SingleRouteCatalog(),
                    new ModelSelection { Provider = "mock", Model = "mock" }));
            session.BindLifecycle(NewLifecycle(
                promptExecutor: (_, _, _) =>
                {
                    calls++;
                    return Task.FromResult(new AcpPromptResult("end_turn"));
                },
                agentOf: _ => registered,
                imagePromptEnabled: true,
                admissionServices: services));

            var prompt = session.PromptAsync(ImagePromptParams(session.SessionId), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            registered = null;
            release.TrySetResult();

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => prompt.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("prompt was not queued: the agent was disposed outside the bridge", error.Message);
            Assert.Equal(1, saved);
            Assert.Equal(0, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1103：上游比的是代理引用，不是 id——同 id 的另一个代理也不能接住本会话的 prompt。
    /// </summary>
    [Fact]
    public async Task PromptRejectsSameIdDifferentAgentInstance()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var (session, _, _, _) = await CreateClosableSessionAsync(ctx, agents);
            var impostor = new MinimalAgent(session.Agent.Id);
            Assert.Equal(session.Agent.Id, impostor.Id);
            var calls = 0;
            session.BindLifecycle(NewLifecycle(
                promptExecutor: (_, _, _) =>
                {
                    calls++;
                    return Task.FromResult(new AcpPromptResult("end_turn"));
                },
                agentOf: _ => impostor));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(PromptParams(session.SessionId, "go"), CancellationToken.None));
            Assert.Equal("prompt was not queued: the agent was disposed outside the bridge", error.Message);
            Assert.Equal(0, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1089：会话模块的 <see cref="AcpSession.OnSessionEvent"/> 把 <see cref="ToolCallEvent"/>
    /// 排到绑定的输出尾投影成 <c>tool_call</c>；别会话的会话引用被所有权门挡掉。
    /// </summary>
    [Fact]
    public async Task SessionEventToolCallRoutesThroughBoundOutputTail()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var control = new AcpModelControl(
                SingleRouteCatalog(), new ModelSelection { Provider = "mock", Model = "mock" });
            var frames = new List<(string SessionId, JsonObject Update)>();
            var tail = new AcpOutputTail((id, update) => frames.Add((id, update)));
            var session = await AcpSession.CreateAsync(
                ctx, agents, "session-tool-call", cwd,
                new AgentOptions { Provider = "mock", Model = "mock" }, []);
            var other = await AcpSession.CreateAsync(
                ctx, agents, "session-tool-call-other", cwd, null, []);
            session.BindModelControl(control, tail);
            session.BindLifecycle(NewLifecycle());

            session.OnSessionEvent(
                other.Agent.Session,
                new ToolCallEvent(1, 1, new ToolCallId("call-foreign"), "hidden", "{}"));
            await session.DrainUpdatesAsync();
            Assert.Empty(frames);

            session.OnSessionEvent(
                session.Agent.Session,
                new ToolCallEvent(1, 1, new ToolCallId("call-1"), "search", "{\"query\":\"dsh\"}"));
            await session.DrainUpdatesAsync();

            var frame = Assert.Single(frames);
            Assert.Equal("session-tool-call", frame.SessionId);
            Assert.Equal("tool_call", frame.Update["sessionUpdate"]!.GetValue<string>());
            Assert.Equal("call-1", frame.Update["toolCallId"]!.GetValue<string>());
            Assert.Equal("search", frame.Update["title"]!.GetValue<string>());
            Assert.Equal("other", frame.Update["kind"]!.GetValue<string>());
            Assert.Equal("in_progress", frame.Update["status"]!.GetValue<string>());
            Assert.Equal("dsh", frame.Update["rawInput"]!["query"]!.GetValue<string>());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1096：<c>AcpSession.CreateAsync(..., signal)</c> 把请求取消桥成
    /// <c>CreateAgentOptions.Signal</c>：已取消的请求在创建前就中止创建、不发布代理
    /// （上游 <c>AcpSession.create</c> → <c>ctx.agents.create({ signal })</c>）。
    /// </summary>
    [Fact]
    public async Task CreateForwardsPreCancelledRequestTokenToAgentCreationSignal()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => AcpSession.CreateAsync(
                    ctx, agents, "session-cancel-create", cwd,
                    new AgentOptions { Provider = "p", Model = "m" }, [],
                    cancellationToken: cts.Token));

            Assert.Equal(cts.Token, error.CancellationToken);
            Assert.Null(agents.Get(new SessionId("session-cancel-create")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1096：请求在创建途中取消（组合期 setup 还没落定）时，<c>CreateAgentOptions.Signal</c>
    /// 让真工厂中止这次创建并抛取消，代理不发布（上游 <c>raceAbort</c> 在 setup 上的同一后果）。
    /// </summary>
    [Fact]
    public async Task CreateAbortsInFlightSetupWhenRequestTokenCancels()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        var setupReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task WaitForReleaseAsync()
        {
            await release.Task.ConfigureAwait(false);
            setupFinished.TrySetResult();
        }

        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var servers = new AcpMcpServer[]
            {
                new AcpMcpStdioServer("signal-fixture", Environment.ProcessPath!, Array.Empty<string>(), []),
            };
            using var cts = new CancellationTokenSource();
            var creation = AcpSession.CreateAsync(
                ctx, agents, "session-inflight-cancel", cwd,
                new AgentOptions { Provider = "p", Model = "m" }, servers,
                mcpPlugin: (_, _) =>
                {
                    setupReached.TrySetResult();
                    return new ValueTask(WaitForReleaseAsync());
                },
                cancellationToken: cts.Token);

            await setupReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => creation.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(cts.Token, error.CancellationToken);
            Assert.Null(agents.Get(new SessionId("session-inflight-cancel")));
            release.TrySetResult();
            await setupFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            release.TrySetResult();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1096：<c>session/new</c> 请求的取消原样交给 agent 创建工厂（上游
    /// <c>newSession(params, signal)</c> → <c>AcpSession.create({ signal })</c>）。
    /// </summary>
    [Fact]
    public async Task NewForwardsTheRequestTokenToAgentCreator()
    {
        var table = new AcpHandlerTable();
        var registry = new AcpSessionRegistry();
        var creatorTokens = new List<CancellationToken>();
        AcpBridgeHandlers.Register(
            table, registry,
            agentCreator: (sessionId, cwd, agentOptions, mcpServers, selection, cancellationToken) =>
            {
                creatorTokens.Add(cancellationToken);
                return Task.FromResult<AcpSession?>(null);
            });
        using var cts = new CancellationTokenSource();

        var result = await table.DispatchAsync("session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(),
        }, cts.Token);

        Assert.NotNull(result);
        Assert.Equal(new[] { cts.Token }, creatorTokens);
    }

    /// <summary>
    /// §1096：<c>session/resume</c> 请求的取消原样交给 agent 恢复工厂（上游
    /// <c>resumeSession(params, signal)</c> → <c>AcpSession.resume({ signal })</c>）。
    /// </summary>
    [Fact]
    public async Task ResumeForwardsTheRequestTokenToAgentResumer()
    {
        var cwd = Path.GetTempPath();
        var registry = new AcpSessionRegistry();
        var sessionId = registry.Create(cwd);
        Assert.True(registry.Close(sessionId));
        var resumerTokens = new List<CancellationToken>();
        var table = new AcpHandlerTable();
        AcpBridgeHandlers.Register(
            table, registry,
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            agentResumer: (resumedId, resumeCwd, agentOptions, mcpServers, selection, cancellationToken) =>
            {
                resumerTokens.Add(cancellationToken);
                return Task.FromResult<AcpSession?>(null);
            });
        using var cts = new CancellationTokenSource();

        var result = await table.DispatchAsync("session/resume", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["cwd"] = cwd,
            ["mcpServers"] = new JsonArray(),
        }, cts.Token);

        Assert.NotNull(result);
        Assert.Equal(new[] { cts.Token }, resumerTokens);
    }

    /// <summary>
    /// §1101：上游 <c>AcpSession.close</c> 的四段 teardown 逐段收集失败、不短路——
    /// 活动排空（cancelPrompt/whenIdle/输出尾）、子代理排空、持久化 flush、释放句柄；
    /// 全部失败时按阶段顺序聚合成一条 <c>ACP session teardown failed: …</c>，每段带自己的
    /// 前缀（句柄释放保留原始错误、不加前缀），句柄仍被释放、桥表记录仍被移出。
    /// </summary>
    [Fact]
    public async Task CloseAggregatesAllFourTeardownStageFailuresInOrder()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var disposeError = new IOException("dispose boom");
            var disposed = 0;
            var order = new List<string>();
            var released = new List<string>();
            _ = agents.SetFactory(new InlineAgentFactory(options => new AgentHandle(
                new MinimalAgent(options.SessionId),
                () =>
                {
                    order.Add("dispose");
                    disposed++;
                    return Task.FromException(disposeError);
                })));
            var cwd = Path.GetTempPath();
            var registry = new AcpSessionRegistry();
            var sessionId = registry.Create(cwd);
            var session = await AcpSession.CreateAsync(ctx, agents, sessionId, cwd, null, []);
            session.BindLifecycle(NewLifecycle(
                cancelAutonomous: _ => order.Add("autonomous"),
                agentWhenIdle: _ =>
                {
                    order.Add("activity");
                    return Task.FromException(new InvalidOperationException("idle boom"));
                },
                closeSubagentDrainer: _ =>
                {
                    order.Add("subagent");
                    return Task.FromException(new InvalidOperationException("sub boom"));
                },
                closeFlusher: _ =>
                {
                    order.Add("flush");
                    return Task.FromException(new InvalidOperationException("flush boom"));
                },
                isRegistered: registry.Contains,
                releaseOwned: id =>
                {
                    order.Add("release");
                    released.Add(id);
                }));

            var error = await Assert.ThrowsAsync<AggregateException>(
                () => session.CloseAsync("session close"));

            Assert.Equal(4, error.InnerExceptions.Count);
            var activity = Assert.IsType<InvalidOperationException>(error.InnerExceptions[0]);
            Assert.Equal(AcpTeardownFailures.ActivityDrainFailurePrefix, activity.Message);
            Assert.Equal("idle boom", activity.InnerException!.Message);
            var subagent = Assert.IsType<InvalidOperationException>(error.InnerExceptions[1]);
            Assert.Equal(AcpTeardownFailures.SubagentDrainFailurePrefix, subagent.Message);
            Assert.Equal("sub boom", subagent.InnerException!.Message);
            var flush = Assert.IsType<InvalidOperationException>(error.InnerExceptions[2]);
            Assert.Equal(AcpTeardownFailures.PersistenceFlushFailurePrefix, flush.Message);
            Assert.Equal("flush boom", flush.InnerException!.Message);
            Assert.Same(disposeError, error.InnerExceptions[3]);
            Assert.StartsWith(
                "ACP session teardown failed: "
                + "ACP session activity drain failed: idle boom; "
                + "subagent teardown failed: sub boom; "
                + "ACP session persistence flush failed: flush boom; "
                + "dispose boom",
                error.Message);
            Assert.Equal(
                ["autonomous", "activity", "subagent", "flush", "dispose", "release"],
                order);
            Assert.Equal([session.SessionId], released);
            Assert.Equal(1, disposed);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1101：只有一段失败时不聚合——上游 <c>throw failures[0]</c> 原样抛出，
    /// 本仓保留该阶段的 <see cref="InvalidOperationException"/>（消息为前缀、cause 在 inner）。
    /// </summary>
    [Fact]
    public async Task CloseSingleTeardownFailureIsRethrownVerbatim()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var (session, _, order, released) = await CreateClosableSessionAsync(ctx, agents);
            session.BindLifecycle(NewLifecycle(
                closeFlusher: _ => Task.FromException(new IOException("flush boom")),
                releaseOwned: id =>
                {
                    order.Add("release");
                    released.Add(id);
                }));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.CloseAsync("session close"));

            Assert.Equal(AcpTeardownFailures.PersistenceFlushFailurePrefix, error.Message);
            var cause = Assert.IsType<IOException>(error.InnerException);
            Assert.Equal("flush boom", cause.Message);
            Assert.Equal(["dispose", "release"], order);
            Assert.Equal([session.SessionId], released);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1101：没有在途 prompt 时 <c>close</c> 除取消信号外还触发自主工作取消
    /// （上游 <c>inflight === undefined || !inflight.messageQueued → agent.cancel({ kind: 'user' })</c>）。
    /// </summary>
    [Fact]
    public async Task CloseWithoutPromptTriggersAutonomousWorkCancellation()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var (session, _, order, released) = await CreateClosableSessionAsync(ctx, agents);
            session.BindLifecycle(NewLifecycle(
                cancelAutonomous: _ => order.Add("autonomous"),
                releaseOwned: id =>
                {
                    order.Add("release");
                    released.Add(id);
                }));

            await session.CloseAsync("session close");

            Assert.Equal(["autonomous", "dispose", "release"], order);
            Assert.Equal([session.SessionId], released);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1101：在途 prompt 的消息已经过准入入队时，关闭只取消信号、不再调用自主工作取消
    /// （上游 <c>inflight.messageQueued</c> 为真时该分支被跳过）。
    /// </summary>
    [Fact]
    public async Task CloseWithQueuedInFlightPromptSkipsAutonomousWorkCancellation()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var (session, _, order, _) = await CreateClosableSessionAsync(ctx, agents);
            var autonomous = new List<string>();
            session.BindLifecycle(NewLifecycle(
                promptExecutor: async (_, _, token) =>
                {
                    started.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return new AcpPromptResult("cancelled");
                    }
                    return new AcpPromptResult("end_turn");
                },
                cancelAutonomous: autonomous.Add));

            var prompt = session.PromptAsync(PromptParams(session.SessionId, "hang"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await session.CloseAsync("session close");

            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Empty(autonomous);
            Assert.Equal(["dispose"], order);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1101：在途 prompt 尚停在准入、消息还没入队时，关闭仍要触发自主工作取消
    /// （上游 <c>inflight !== undefined</c> 但 <c>!inflight.messageQueued</c> 仍走
    /// <c>agent.cancel({ kind: 'user' })</c>）；取消信号让准入中的等待按取消退场。
    /// </summary>
    [Fact]
    public async Task CloseWithPromptBeforeMessageQueuedTriggersAutonomousWorkCancellation()
    {
        var ctx = new Context();
        try
        {
            var agents = new AgentRegistry(ctx);
            var admissionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var services = new AcpAdmissionServices(
                true,
                (_, _) => throw new NotSupportedException("this fixture never reaches image persistence"),
                true,
                async (_, _, token) =>
                {
                    admissionStarted.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                    return (LlmModelInfo?)null;
                });
            var (session, _, order, _) = await CreateClosableSessionAsync(ctx, agents);
            session.BindModelControl(
                new AcpModelControl(
                    SingleRouteCatalog(),
                    new ModelSelection { Provider = "mock", Model = "mock" }));
            var autonomous = new List<string>();
            session.BindLifecycle(NewLifecycle(
                promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")),
                cancelAutonomous: autonomous.Add,
                imagePromptEnabled: true,
                admissionServices: services));

            var prompt = session.PromptAsync(ImagePromptParams(session.SessionId), CancellationToken.None);
            await admissionStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await session.CloseAsync("session close");

            await Assert.ThrowsAsync<AcpRequestException>(
                () => prompt.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal([session.SessionId], autonomous);
            Assert.Equal(["dispose"], order);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1101：<c>session/close</c> handler 把已绑接缝会话的四段 teardown 聚合失败原样交回
    /// （协调器只加一次 <c>session close failed: </c>，handler 不重复包），且桥表记录在
    /// <c>finally</c> 收口、阶段顺序与原始 dispose 错误保留。
    /// </summary>
    [Fact]
    public async Task CloseHandlerWrapsTeardownAggregateOnceAndReleasesSession()
    {
        var ownerCtx = new Context();
        try
        {
            var agents = new AgentRegistry(ownerCtx);
            var disposeError = new IOException("dispose boom");
            var order = new List<string>();
            var closing = false;
            var flushes = 0;
            string? createdId = null;
            _ = agents.SetFactory(new InlineAgentFactory(options => new AgentHandle(
                new MinimalAgent(options.SessionId),
                () =>
                {
                    order.Add("dispose");
                    return Task.FromException(disposeError);
                })));
            var table = new AcpHandlerTable();
            var registry = new AcpSessionRegistry();
            AcpBridgeHandlers.Register(
                table,
                registry,
                closeFlusher: _ =>
                {
                    if (!closing) return Task.CompletedTask;
                    flushes++;
                    order.Add("flush");
                    return Task.FromException(new InvalidOperationException("flush boom"));
                },
                agentCreator: async (sessionId, cwd, options, servers, selection, cancellationToken) =>
                {
                    createdId = sessionId;
                    return await AcpSession.CreateAsync(
                        ownerCtx, agents, sessionId, cwd, options, servers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false);
                },
                agentWhenIdle: _ =>
                {
                    order.Add("activity");
                    return Task.FromException(new InvalidOperationException("idle boom"));
                },
                closeSubagentDrainer: _ =>
                {
                    order.Add("subagent");
                    return Task.FromException(new InvalidOperationException("sub boom"));
                });

            _ = await table.DispatchAsync("session/new", new JsonObject
            {
                ["cwd"] = Path.GetTempPath(),
                ["mcpServers"] = new JsonArray(),
            }, CancellationToken.None);
            Assert.NotNull(createdId);
            closing = true;

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/close", new JsonObject
                {
                    ["sessionId"] = createdId,
                }, CancellationToken.None));

            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.StartsWith(
                "session close failed: ACP session teardown failed: "
                + "ACP session activity drain failed: idle boom; "
                + "subagent teardown failed: sub boom; "
                + "ACP session persistence flush failed: flush boom; "
                + "dispose boom",
                error.Message);
            Assert.Equal(1, error.Message.Split("session close failed:").Length - 1);
            Assert.Equal(["activity", "subagent", "flush", "dispose"], order);
            Assert.Equal(1, flushes);
            Assert.False(registry.Contains(createdId!));
        }
        finally
        {
            await ownerCtx.Fiber.DisposeAsync();
        }
    }
}
