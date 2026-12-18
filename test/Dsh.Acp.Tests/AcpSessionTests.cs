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
        selection => new ValueTask<LlmCallConfig>(new LlmCallConfig
        {
            Provider = selection.Provider,
            Model = selection.Model,
            ReasoningEffort = selection.ReasoningEffort,
        }),
        (provider, model) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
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
            selection => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = selection.ReasoningEffort,
            }),
            (provider, model) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Reasoning = new LlmModelReasoningInfo(
                    [new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low")], null),
            }));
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
}
