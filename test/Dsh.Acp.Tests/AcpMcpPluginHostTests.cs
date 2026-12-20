namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Attachment.Local;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Session;
using Dsh.SystemPrompt;
using Dsh.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PromptService = Dsh.SystemPrompt.SystemPrompt;
using SystemPromptConfig = Dsh.SystemPrompt.SystemPromptConfig;

/// <summary>
/// §1084 判据：MCP 客户端插件真挂载——命名空间预约、真连接、初始工具同步、卸载释放与首连失败处置。
/// </summary>
/// <remarks>
/// 夹具用进程内 <c>McpServer</c>↔<c>McpClient</c> 真 JSON-RPC，注册落真 <c>ToolRuntime</c>；
/// 传输工厂是唯一接缝，用于换掉 stdio 子进程而不改连接/同步/策略语义。
/// </remarks>
public sealed class AcpMcpPluginHostTests
{
    [Fact]
    public async Task PluginConnectsSyncsAndRegistersToolsInAgentScope()
    {
        await using var server = new BridgeServer
        {
            Tools = [Tool("greet", "Say hello")],
            CallHandler = (parameters, _) => ValueTask.FromResult(TextResult($"hello {parameters!.Name}")),
        };
        var (ctx, runtime) = CreateRuntime();
        var agentCtx = ctx.Extend();

        await AcpMcpPluginHost.MountAsync(
            agentCtx,
            StdioConfig("srv"),
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(server.Transport) });

        Assert.NotNull(runtime.Get("mcp__srv__greet", agentCtx));
        Assert.NotNull(runtime.Get("mcp__srv__greet"));
        var result = await ExecuteAsync(runtime, "mcp__srv__greet");
        Assert.Equal("hello greet", AssertSuccess(result));
    }

    [Fact]
    public async Task PluginPropagatesImageAdmissionToSyncedTools()
    {
        await using var server = new BridgeServer
        {
            Tools = [Tool("shot")],
            CallHandler = (_, _) => ValueTask.FromResult(new CallToolResult
            {
                Content =
                [
                    new ImageContentBlock { Data = Encoding.UTF8.GetBytes("AQ=="), MimeType = "image/png" },
                ],
            }),
        };
        var (ctx, runtime) = CreateRuntime();
        var agentCtx = ctx.Extend();
        var savedRef = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('c', 64)),
            ImageMediaType.Png,
            1,
            1,
            1,
            "c.png");
        List<IReadOnlyList<AcpSavedImage>> saves = [];

        await AcpMcpPluginHost.MountAsync(
            agentCtx,
            StdioConfig("srv"),
            new AcpMcpPluginOptions
            {
                TransportFactory = _ => new MemoryClientTransport(server.Transport),
                ImageAdmission = new AcpMcpImageAdmissionServices(
                    StoreMounted: true,
                    SaveImages: images =>
                    {
                        saves.Add(images);
                        return ValueTask.FromResult<IReadOnlyList<ImageAttachmentRef>>([savedRef]);
                    },
                    LlmMounted: true,
                    ResolveRoute: _ => new AcpAdmissionRoute("prov", "model-x"),
                    ResolveModelInfo: (_, _, _) => ValueTask.FromResult<LlmModelInfo?>(new LlmModelInfo
                    {
                        Provider = "prov",
                        Id = "model-x",
                        Name = "Model X",
                        InputModalities = [ModelModality.Text, ModelModality.Image],
                    })),
            });

        var result = await ExecuteAsync(runtime, "mcp__srv__shot");
        if (result is not ToolExecutionResult.Success success)
        {
            Assert.Fail("expected success from image tool");
            return;
        }

        var image = Assert.IsType<ImageBlock>(Assert.Single(success.Content));
        Assert.Equal(savedRef, image.Attachment);
        Assert.False(image.Offloaded);
        var saved = Assert.Single(saves);
        Assert.Equal("image/png", Assert.Single(saved).MediaType);
    }

    [Fact]
    public async Task PluginRejectsDuplicateServerNameWithinSameScopeAndKeepsFirst()
    {
        await using var firstServer = new BridgeServer { Tools = [Tool("one")] };
        await using var secondServer = new BridgeServer { Tools = [Tool("two")] };
        var (ctx, runtime) = CreateRuntime();
        var scope = ctx.Extend();
        var options = new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(firstServer.Transport) };
        var secondAttempts = 0;

        await AcpMcpPluginHost.MountAsync(scope, StdioConfig("srv"), options);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await AcpMcpPluginHost.MountAsync(
                scope,
                StdioConfig("srv"),
                new AcpMcpPluginOptions
                {
                    TransportFactory = _ =>
                    {
                        secondAttempts++;
                        return new MemoryClientTransport(secondServer.Transport);
                    },
                }));

        Assert.Contains(
            "mcp-client: serverName \"srv\" is already in use by another mcp-client instance — pick a unique serverName in cordis.yml",
            error.Message,
            StringComparison.Ordinal);
        Assert.NotNull(runtime.Get("mcp__srv__one", scope));
        Assert.Null(runtime.Get("mcp__srv__two", scope));
        Assert.Equal(0, secondAttempts); // 第二台服务端连传输都没建，预约在连接之前就拒了
    }

    [Fact]
    public async Task DifferentScopesCanPublishTheSameServerName()
    {
        await using var leftServer = new BridgeServer { Tools = [Tool("search")] };
        await using var rightServer = new BridgeServer { Tools = [Tool("search")] };
        // 同一根上下文下铸两个不同的作用域：命名空间按作用域隔离，不是按进程根隔离。
        var (ctx, runtime) = CreateRuntime();
        var left = Scope.Mint(ctx, new object());
        var right = Scope.Mint(ctx, new object());

        await AcpMcpPluginHost.MountAsync(
            left.Ctx,
            StdioConfig("srv") with { FailOnStartupError = true },
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(leftServer.Transport) });
        await AcpMcpPluginHost.MountAsync(
            right.Ctx,
            StdioConfig("srv") with { FailOnStartupError = true },
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(rightServer.Transport) });

        Assert.NotNull(runtime.Get("mcp__srv__search", left.Key));
        Assert.NotNull(runtime.Get("mcp__srv__search", right.Key));
    }

    [Fact]
    public async Task FiberDisposalUnregistersToolsAndDisposesTransport()
    {
        await using var server = new BridgeServer { Tools = [Tool("temp")] };
        var (ctx, runtime) = CreateRuntime();
        var agentCtx = ctx.Extend();
        var transport = new CountingClientTransport(server.Transport);

        await AcpMcpPluginHost.MountAsync(
            agentCtx,
            StdioConfig("srv"),
            new AcpMcpPluginOptions { TransportFactory = _ => transport });
        Assert.NotNull(runtime.Get("mcp__srv__temp", agentCtx));

        await agentCtx.Fiber.DisposeAsync();

        Assert.Null(runtime.Get("mcp__srv__temp", agentCtx));
        Assert.True(transport.DisposeCount > 0, "transport was not disposed on fiber unload");
    }

    [Fact]
    public async Task StrictStartupRejectsConnectFailureAndReleasesReservation()
    {
        var (ctx, runtime) = CreateRuntime();
        var agentCtx = ctx.Extend();
        var config = StdioConfig("srv") with { FailOnStartupError = true };
        var attempts = 0;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await AcpMcpPluginHost.MountAsync(
                agentCtx,
                config,
                new AcpMcpPluginOptions
                {
                    TransportFactory = _ =>
                    {
                        attempts++;
                        throw new InvalidOperationException("network down");
                    },
                }));

        Assert.Contains("initial connection or tool synchronization failed", error.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Equal(1, attempts);
        Assert.Null(runtime.Get("mcp__srv__whatever", agentCtx));

        // 预约已经回滚：同一作用域再挂同名服务不再撞 reservations。
        await using var server = new BridgeServer { Tools = [Tool("again")] };
        await AcpMcpPluginHost.MountAsync(
            agentCtx,
            config,
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(server.Transport) });
        Assert.NotNull(runtime.Get("mcp__srv__again", agentCtx));
    }

    [Fact]
    public async Task ContainedStartupFailureLogsAndLeavesNoPartialMount()
    {
        await using var server = new BridgeServer { Tools = [Tool("stable")] };
        var (ctx, runtime) = CreateRuntime();
        var scope = Scope.Mint(ctx, new object());
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await AcpMcpPluginHost.MountAsync(
            scope.Ctx,
            StdioConfig("srv"),
            new AcpMcpPluginOptions
            {
                TransportFactory = _ => throw new InvalidOperationException("network down"),
                // 监督器进入重连循环；用挂起的等待把重试留在待定以观察预约仍被持有。
                ReconnectDelay = (_, _) => delay.Task,
            });

        Assert.Contains(ctx.Logger.Errors, entry =>
            entry.Message.Contains("initial connection or tool synchronization failed", StringComparison.Ordinal));
        Assert.Null(runtime.Get("mcp__srv__stable", scope.Key));

        // §1085：非致命首连失败后监督器继续存活并持有预约，同作用域重复挂载被拒。
        var duplicateAttempts = 0;
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await AcpMcpPluginHost.MountAsync(
                scope.Ctx,
                StdioConfig("srv"),
                new AcpMcpPluginOptions
                {
                    TransportFactory = _ =>
                    {
                        duplicateAttempts++;
                        return new MemoryClientTransport(server.Transport);
                    },
                }));
        Assert.Contains("already in use", duplicate.Message, StringComparison.Ordinal);
        Assert.Equal(0, duplicateAttempts);

        // 卸载停掉监督器并释放预约：同作用域键可以重新挂上同名服务。
        await scope.DisposeAsync();
        var fresh = Scope.Mint(ctx, new object());
        await AcpMcpPluginHost.MountAsync(
            fresh.Ctx,
            StdioConfig("srv"),
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(server.Transport) });
        Assert.NotNull(runtime.Get("mcp__srv__stable", fresh.Key));
    }

    [Fact]
    public async Task InvalidReconnectIsRejectedBeforeTransportFactoryRuns()
    {
        var (ctx, runtime) = CreateRuntime();
        var attempts = 0;
        var config = StdioConfig("srv") with
        {
            Reconnect = new AcpMcpReconnectConfig { MaxAttempts = 0 },
        };

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await AcpMcpPluginHost.MountAsync(
                ctx.Extend(),
                config,
                new AcpMcpPluginOptions
                {
                    TransportFactory = _ =>
                    {
                        attempts++;
                        throw new InvalidOperationException("should not run");
                    },
                }));

        Assert.Equal(0, attempts);

        // 错配置在预约之前就被拒：同名服务没有被占位，改正后仍能挂上。
        await using var server = new BridgeServer { Tools = [Tool("valid")] };
        await AcpMcpPluginHost.MountAsync(
            ctx.Extend(),
            StdioConfig("srv"),
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(server.Transport) });
        Assert.NotNull(runtime.Get("mcp__srv__valid", ctx));
    }

    [Fact]
    public async Task StrictStartupTurnsToolSyncFailureIntoFatalMountFailure()
    {
        await using var server = new BridgeServer { ListFailure = "network down" };
        var (ctx, _) = CreateRuntime();
        var config = StdioConfig("srv") with { FailOnStartupError = true };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await AcpMcpPluginHost.MountAsync(
                ctx.Extend(),
                config,
                new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(server.Transport) }));

        Assert.Contains("initial connection or tool synchronization failed", error.Message, StringComparison.Ordinal);
        Assert.NotNull(error.InnerException);
    }

    [Fact]
    public async Task StrictStartupUsesThrowForRegistrationConflictsButLooseStartupContains()
    {
        var (strictCtx, strictRuntime) = CreateRuntime();
        _ = strictRuntime.Register(NativeTool("mcp__srv__search", "squatter"), strictCtx);
        await using var strictServer = new BridgeServer { Tools = [Tool("search")] };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await AcpMcpPluginHost.MountAsync(
                strictCtx.Extend(),
                StdioConfig("srv") with { FailOnStartupError = true },
                new AcpMcpPluginOptions
                {
                    TransportFactory = _ => new MemoryClientTransport(strictServer.Transport),
                }));
        Assert.Contains("initial connection or tool synchronization failed", error.Message, StringComparison.Ordinal);
        Assert.Equal("squatter", AssertSuccess(await ExecuteAsync(strictRuntime, "mcp__srv__search")));

        var (looseCtx, looseRuntime) = CreateRuntime();
        _ = looseRuntime.Register(NativeTool("mcp__srv__search", "squatter"), looseCtx);
        await using var looseServer = new BridgeServer { Tools = [Tool("search")] };
        await AcpMcpPluginHost.MountAsync(
            looseCtx.Extend(),
            StdioConfig("srv"),
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(looseServer.Transport) });

        Assert.Equal("squatter", AssertSuccess(await ExecuteAsync(looseRuntime, "mcp__srv__search")));
        Assert.Single(looseCtx.Logger.Errors, entry =>
            entry.Message.Contains("tool registration failed, no tools registered", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ComposeSetupCanMountTheRealPluginFromAcpServerDeclarations()
    {
        await using var server = new BridgeServer { Tools = [Tool("declared")] };
        var (ctx, runtime) = CreateRuntime();
        var agentCtx = ctx.Extend();
        var setup = AcpSession.ComposeSetup(
            null,
            [
                new AcpMcpStdioServer(
                    "declared",
                    Environment.ProcessPath!,
                    Array.Empty<string>(),
                    []),
            ],
            Path.GetTempPath(),
            AcpMcpPluginHost.Create(new AcpMcpPluginOptions
            {
                TransportFactory = _ => new MemoryClientTransport(server.Transport),
            }));

        Assert.NotNull(setup);
        _ = await setup!(agentCtx, null!);

        Assert.NotNull(runtime.Get("mcp__declared__declared", agentCtx));
        Assert.Equal(
            "declared ok",
            AssertSuccess(await ExecuteAsync(runtime, "mcp__declared__declared")));
    }

    [Fact]
    public void WireFactoryDefaultsToTheRealPluginAndPreservesExplicitEndpoints()
    {
        var (ctx, _) = CreateRuntime();
        var wired = AcpCliHost.WireFactory(new AcpProcessHostOptions(), ctx, null!);
        Assert.NotNull(wired.McpPlugin);

        AcpMcpPlugin explicitPlugin = (_, _) => default;
        var explicitOptions = AcpCliHost.WireFactory(
            new AcpProcessHostOptions(McpPlugin: explicitPlugin), ctx, null!);
        Assert.Same(explicitPlugin, explicitOptions.McpPlugin);
    }

    [Fact]
    public async Task PluginMountPublishesResourcesAndInstructionsAndWithdrawsThemOnUnload()
    {
        await using var server = new BridgeServer("server guidance {{literal}}", enableResources: true)
        {
            Tools = [Tool("greet")],
        };
        var (ctx, runtime, prompts) = CreateResourceRuntime();
        var agentCtx = ctx.Extend();

        await AcpMcpPluginHost.MountAsync(
            agentCtx,
            StdioConfig("srv"),
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(server.Transport) });

        Assert.NotNull(runtime.Get("list_mcp_resources"));
        Assert.NotNull(runtime.Get("list_mcp_resource_templates"));
        Assert.NotNull(runtime.Get("read_mcp_resource"));
        var prompt = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.Contains("server guidance {{literal}}", prompt, StringComparison.Ordinal);
        Assert.Contains("MCP resource servers", prompt, StringComparison.Ordinal);
        Assert.Contains("[\"srv\"]", prompt, StringComparison.Ordinal);

        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("res-1"),
            "read_mcp_resource",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["server"] = "srv",
                ["uri"] = "memo://readme",
            },
            new AbortController().Signal));
        var text = AssertSuccess(result);
        Assert.StartsWith("MCP server: srv\n", text, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"memo\"", text, StringComparison.Ordinal);

        await agentCtx.Fiber.DisposeAsync();

        Assert.Null(runtime.Get("list_mcp_resources"));
        Assert.Null(runtime.Get("list_mcp_resource_templates"));
        Assert.Null(runtime.Get("read_mcp_resource"));
        var after = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.DoesNotContain("server guidance", after, StringComparison.Ordinal);
        Assert.DoesNotContain("MCP resource servers", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupFailureRollsBackServerContextContributions()
    {
        await using var server = new BridgeServer("never published", enableResources: true)
        {
            ListFailure = "boom",
        };
        var (ctx, runtime, prompts) = CreateResourceRuntime();
        var agentCtx = ctx.Extend();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await AcpMcpPluginHost.MountAsync(
            agentCtx,
            StdioConfig("srv", failOnStartupError: true),
            new AcpMcpPluginOptions { TransportFactory = _ => new MemoryClientTransport(server.Transport) }));

        Assert.Null(runtime.Get("list_mcp_resources"));
        Assert.Null(runtime.Get("list_mcp_resource_templates"));
        Assert.Null(runtime.Get("read_mcp_resource"));
        var assembled = prompts.Assemble();
        Assert.DoesNotContain("mcp:srv", assembled.Sections.Select(section => section.Name));
        var prompt = PromptRender.RenderPrompt(assembled);
        Assert.DoesNotContain("never published", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("MCP resource servers", prompt, StringComparison.Ordinal);
    }

    // ── §1094：宿主服务派生的 MCP 图片准入与路由解析 ─────────────────────────

    private const string PixelPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAACXBIWXMAAAPoAAAD6AG1e1JrAAAADElEQVQImWNgZGIGAAAOAAeCcsnOAAAAAElFTkSuQmCC";

    [Fact]
    public async Task HostWiredPluginAdmitsImageThroughMountedStoreAndSessionRequestHeaderRoute()
    {
        await using var server = ImageServer();
        var temp = NewTempRoot();
        var ctx = new Context();
        try
        {
            var (runtime, store, adapter) = CreateHostRuntime(ctx, temp);
            var agent = new RouteAgent(
                new AgentOptions { Provider = "opt-prov", Model = "opt-model" },
                headerProvider: "prov",
                headerModel: "vision");

            await MountHostWiredPluginAsync(ctx, server, ctx.Extend());

            var result = await ExecuteAsync(runtime, "mcp__srv__shot", agent);
            var image = AssertImage(result);
            var stored = await store.ReadImageAsync(image.Attachment);
            Assert.Equal(Convert.FromBase64String(PixelPngBase64), stored.Data);
            Assert.Equal(("prov", "vision"), Assert.Single(adapter.Resolved));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    [Fact]
    public async Task HostWiredPluginFallsBackToAgentOptionsRouteWhenNoRequestHeaderIsLogged()
    {
        await using var server = ImageServer();
        var temp = NewTempRoot();
        var ctx = new Context();
        try
        {
            var (runtime, store, adapter) = CreateHostRuntime(ctx, temp);
            var agent = new RouteAgent(new AgentOptions { Provider = "prov", Model = "vision" });

            await MountHostWiredPluginAsync(ctx, server, ctx.Extend());

            var result = await ExecuteAsync(runtime, "mcp__srv__shot", agent);
            var image = AssertImage(result);
            Assert.Equal(Convert.FromBase64String(PixelPngBase64), (await store.ReadImageAsync(image.Attachment)).Data);
            Assert.Equal(("prov", "vision"), Assert.Single(adapter.Resolved));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    [Fact]
    public async Task HostWiredPluginTreatsPlaceholderAttachmentStoreAsNotMounted()
    {
        await using var server = ImageServer();
        var ctx = new Context();
        try
        {
            _ = new PromptService(ctx, new SystemPromptConfig());
            var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig());
            var llm = new LlmRuntime(ctx);
            _ = llm.RegisterAdapter(["prov"], new RoutedAdapter(imageModel: true));
            var agent = new RouteAgent(new AgentOptions(), headerProvider: "prov", headerModel: "vision");

            await MountHostWiredPluginAsync(ctx, server, ctx.Extend());

            var result = await ExecuteAsync(runtime, "mcp__srv__shot", agent);
            Assert.Equal(
                "[image unavailable: image/png; no attachment store is mounted; raw image data remains available to programmatic callers]",
                AssertSuccess(result));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task HostWiredPluginDiagnosesImageWhenLlmServiceIsAbsent()
    {
        await using var server = ImageServer();
        var temp = NewTempRoot();
        var ctx = new Context();
        try
        {
            _ = new PromptService(ctx, new SystemPromptConfig());
            var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig());
            _ = LocalAttachmentStore.Install(ctx, new AttachmentLocalConfig { DshHome = temp });
            var agent = new RouteAgent(new AgentOptions(), headerProvider: "prov", headerModel: "vision");

            await MountHostWiredPluginAsync(ctx, server, ctx.Extend());

            var result = await ExecuteAsync(runtime, "mcp__srv__shot", agent);
            Assert.Equal(
                "[image unavailable: image/png; the current model route could not be resolved; raw image data remains available to programmatic callers]",
                AssertSuccess(result));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    [Fact]
    public async Task HostWiredPluginReportsModelWithoutImageInputAndDoesNotPersist()
    {
        await using var server = ImageServer();
        var temp = NewTempRoot();
        var ctx = new Context();
        try
        {
            var (runtime, store, _) = CreateHostRuntime(ctx, temp, imageModel: false);
            var agent = new RouteAgent(new AgentOptions(), headerProvider: "prov", headerModel: "vision");

            await MountHostWiredPluginAsync(ctx, server, ctx.Extend());

            var result = await ExecuteAsync(runtime, "mcp__srv__shot", agent);
            Assert.Equal(
                "[image unavailable: image/png; model \"vision\" does not declare image input; raw image data remains available to programmatic callers]",
                AssertSuccess(result));
            Assert.False(Directory.Exists(Path.Join(temp, "attachments", "v1", "objects")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    [Fact]
    public async Task ExplicitImageAdmissionWinsOverHostDerivedServices()
    {
        await using var server = ImageServer();
        var temp = NewTempRoot();
        var ctx = new Context();
        try
        {
            var (runtime, _, _) = CreateHostRuntime(ctx, temp);
            var savedRef = new ImageAttachmentRef(
                new AttachmentId("sha256:" + new string('c', 64)),
                ImageMediaType.Png,
                1,
                1,
                1,
                "c.png");
            var saves = 0;
            var options = new AcpMcpPluginOptions
            {
                TransportFactory = _ => new MemoryClientTransport(server.Transport),
                ImageAdmission = new AcpMcpImageAdmissionServices(
                    StoreMounted: true,
                    SaveImages: images =>
                    {
                        saves++;
                        return ValueTask.FromResult<IReadOnlyList<ImageAttachmentRef>>([savedRef]);
                    },
                    LlmMounted: true,
                    ResolveRoute: _ => new AcpAdmissionRoute("prov", "vision"),
                    ResolveModelInfo: (_, _, _) => ValueTask.FromResult<LlmModelInfo?>(new LlmModelInfo
                    {
                        Provider = "prov",
                        Id = "vision",
                        Name = "vision",
                        InputModalities = [ModelModality.Text, ModelModality.Image],
                    })),
            };
            var agent = new RouteAgent(new AgentOptions());

            await MountHostWiredPluginAsync(ctx, server, ctx.Extend(), options);

            var result = await ExecuteAsync(runtime, "mcp__srv__shot", agent);
            var image = AssertImage(result);
            Assert.Equal(savedRef, image.Attachment);
            Assert.Equal(1, saves);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    [Fact]
    public async Task HostWiredPluginDiagnosesNonAgentExecutionRoute()
    {
        await using var server = ImageServer();
        var temp = NewTempRoot();
        var ctx = new Context();
        try
        {
            var (runtime, _, _) = CreateHostRuntime(ctx, temp);

            await MountHostWiredPluginAsync(ctx, server, ctx.Extend());

            var result = await ExecuteAsync(runtime, "mcp__srv__shot", new object());
            Assert.Equal(
                "[image unavailable: image/png; the current model route could not be resolved; raw image data remains available to programmatic callers]",
                AssertSuccess(result));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            ForceDelete(temp);
        }
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────

    private static (Context Ctx, ToolRuntime Runtime, PromptService Prompts) CreateResourceRuntime()
    {
        var ctx = new Context();
        var prompts = new PromptService(ctx, new SystemPromptConfig());
        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig());
        _ = new AcpMcpResourceRuntime(ctx);
        return (ctx, runtime, prompts);
    }

    private static AcpMcpStdioConfig StdioConfig(string serverName, bool failOnStartupError = false) =>
        new(
            serverName,
            Environment.ProcessPath!,
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            Path.GetTempPath(),
            failOnStartupError);

    private static (Context Ctx, ToolRuntime Runtime) CreateRuntime()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        return (ctx, new ToolRuntime(ctx, new ToolRuntimeConfig()));
    }

    private static Tool Tool(string name, string? description = null) => new()
    {
        Name = name,
        Description = description,
        InputSchema = JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone(),
    };

    private static ToolDefinition NativeTool(string name, string text) =>
        new(
            new ToolSchema(
                name,
                "Native",
                new Dictionary<string, object?> { ["type"] = "object" }),
            new ToolOutputDefinition(
                Dsh.Tools.JsonSchemaGuard.AssertSupportedJsonSchema(
                    new Dictionary<string, object?> { ["type"] = "string" }),
                (_, value) => [new Dsh.Ai.TextBlock((string)value!)]),
            (_, _) => Task.FromResult<object?>(text));

    private static CallToolResult TextResult(string text) =>
        new() { Content = [new TextContentBlock { Text = text }] };

    private static Task<ToolExecutionResult> ExecuteAsync(ToolRuntime runtime, string name) =>
        ExecuteAsync(runtime, name, null);

    private static Task<ToolExecutionResult> ExecuteAsync(ToolRuntime runtime, string name, object? agent) =>
        runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-1"),
            name,
            new Dictionary<string, object?>(StringComparer.Ordinal),
            new AbortController().Signal,
            Agent: agent));

    private static string AssertSuccess(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Success success
            && success.Content.Count == 1
            && success.Content[0] is Dsh.Ai.TextBlock text)
        {
            return text.Text;
        }

        Assert.Fail($"expected one text block, got {result}");
        return string.Empty;
    }

    private static ImageBlock AssertImage(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Success success)
        {
            return Assert.IsType<ImageBlock>(Assert.Single(success.Content));
        }

        if (result is ToolExecutionResult.Failure failure)
        {
            Assert.Fail($"expected image success, tool failed: {failure.Error.Message}");
        }

        Assert.Fail($"expected success with one image block, got {result}");
        return null!;
    }

    private static BridgeServer ImageServer() => new()
    {
        Tools = [Tool("shot")],
        CallHandler = (_, _) => ValueTask.FromResult(new CallToolResult
        {
            Content =
            [
                new ImageContentBlock
                {
                    // SDK 2.5.0 的 Data 是 base64 文本的 UTF-8 字节（不是原始图片字节）。
                    Data = Encoding.UTF8.GetBytes(PixelPngBase64),
                    MimeType = "image/png",
                },
            ],
        }),
    };

    private static string NewTempRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-acp-mcp-image-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void ForceDelete(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
        }

        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static (ToolRuntime Runtime, LocalAttachmentStore Store, RoutedAdapter Adapter) CreateHostRuntime(
        Context ctx,
        string tempRoot,
        bool imageModel = true)
    {
        _ = new PromptService(ctx, new SystemPromptConfig());
        var runtime = new ToolRuntime(ctx, new ToolRuntimeConfig());
        var store = Assert.IsType<LocalAttachmentStore>(
            LocalAttachmentStore.Install(ctx, new AttachmentLocalConfig { DshHome = tempRoot }));
        var llm = new LlmRuntime(ctx);
        var adapter = new RoutedAdapter(imageModel);
        _ = llm.RegisterAdapter(["prov"], adapter);
        return (runtime, store, adapter);
    }

    private static async Task MountHostWiredPluginAsync(
        Context ctx,
        BridgeServer server,
        Context agentCtx,
        AcpMcpPluginOptions? options = null)
    {
        var wired = AcpCliHost.WireFactory(
            new AcpProcessHostOptions(
                McpPluginOptions: options ?? new AcpMcpPluginOptions
                {
                    TransportFactory = _ => new MemoryClientTransport(server.Transport),
                }),
            ctx,
            null!);
        await wired.McpPlugin!(agentCtx, StdioConfig("srv"));
    }

    private sealed class RoutedAdapter(bool imageModel) : LlmAdapter
    {
        public List<(string Provider, string Model)> Resolved { get; } = [];

        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
            Task.FromResult<IReadOnlyList<LlmModelInfo>>(
            [
                new LlmModelInfo
                {
                    Provider = provider,
                    Id = "vision",
                    Name = "vision",
                    InputModalities = Modalities(),
                },
            ]);

        public override Task<LlmResolvedModelInfo> ResolveModelAsync(
            string provider,
            string model,
            CancellationToken signal = default)
        {
            Resolved.Add((provider, model));
            return Task.FromResult(new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = Modalities(),
            });
        }

        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield break;
        }

        private IReadOnlyList<ModelModality> Modalities() =>
            imageModel ? [ModelModality.Text, ModelModality.Image] : [ModelModality.Text];
    }

    private sealed class RouteAgent : IAgent
    {
        public RouteAgent(AgentOptions options, string? headerProvider = null, string? headerModel = null)
        {
            Id = new SessionId("route-agent");
            Options = options;
            Session = Session.Create(Id);
            if (headerProvider is not null || headerModel is not null)
            {
                Session.Append(new RequestHeaderEvent(
                    new EpochHeader
                    {
                        Config = new LlmCallConfig
                        {
                            Provider = headerProvider ?? string.Empty,
                            Model = headerModel ?? string.Empty,
                        },
                    },
                    RequestHeaderReason.Initial));
            }

            Ctx = new Context();
        }

        public SessionId Id { get; }

        public AgentOptions Options { get; }

        public Session Session { get; }

        public IInbox Inbox => throw new NotSupportedException("this agent double holds no pending input");

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; }

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("this agent double never cancels");

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("this agent double runs no maintenance task");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("this agent double sends no message");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("this agent double schedules no followup");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("this agent double steers no turn");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("this agent double injects no context");
    }

    private sealed class BridgeServer : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _running;
        private readonly object _gate = new();

        public BridgeServer(string? instructions = null, bool enableResources = false)
        {
            Transport = MemoryTransport.CreatePair(out var serverTransport);
            var handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(List()),
                CallToolHandler = (context, _) => Call(context.Params),
            };
            if (enableResources)
            {
                handlers.ListResourcesHandler = (_, _) => ValueTask.FromResult(new ListResourcesResult
                {
                    Resources =
                    [
                        new Resource
                        {
                            Name = "readme",
                            Uri = "memo://readme",
                            MimeType = "text/plain",
                        },
                    ],
                });
                handlers.ReadResourceHandler = (context, _) => ValueTask.FromResult(new ReadResourceResult
                {
                    Contents =
                    [
                        new TextResourceContents
                        {
                            Uri = context.Params!.Uri,
                            MimeType = "text/plain",
                            Text = "memo",
                        },
                    ],
                });
            }

            _running = McpServer.Create(serverTransport, new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "fixture", Version = "1.0.0" },
                ServerInstructions = instructions,
                Capabilities = new ServerCapabilities
                {
                    Tools = new ToolsCapability(),
                    Resources = enableResources ? new ResourcesCapability() : null,
                },
                Handlers = handlers,
            }).RunAsync(_cts.Token);
        }

        public ITransport Transport { get; }

        public IReadOnlyList<Tool> Tools { get; init; } = [];

        public string? ListFailure { get; init; }

        public Func<CallToolRequestParams, CancellationToken, ValueTask<CallToolResult>>? CallHandler { get; init; }

        public List<string> Calls { get; } = [];

        private ListToolsResult List()
        {
            if (ListFailure is not null)
            {
                throw new InvalidOperationException(ListFailure);
            }

            return new ListToolsResult { Tools = [.. Tools] };
        }

        private async ValueTask<CallToolResult> Call(CallToolRequestParams parameters)
        {
            lock (_gate)
            {
                Calls.Add(parameters.Name);
            }

            return CallHandler is not null
                ? await CallHandler(parameters, default).ConfigureAwait(false)
                : TextResult($"{parameters.Name} ok");
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            try
            {
                await _running.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 服务端随取消退场。
            }
        }
    }

    private sealed class MemoryClientTransport(ITransport transport) : IClientTransport
    {
        public string Name => "memory";

        public Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(transport);
    }

    private sealed class CountingClientTransport(ITransport inner) : IClientTransport
    {
        public string Name => "counting";

        public int DisposeCount { get; private set; }

        public Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ITransport>(new CountingTransport(inner, this));

        private sealed class CountingTransport(ITransport inner, CountingClientTransport owner) : ITransport
        {
            public string SessionId => inner.SessionId!;

            public ChannelReader<JsonRpcMessage> MessageReader => inner.MessageReader!;

            public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default) =>
                inner.SendMessageAsync(message, cancellationToken);

            public ValueTask DisposeAsync()
            {
                owner.DisposeCount++;
                return inner.DisposeAsync();
            }
        }
    }

    private sealed class MemoryTransport : ITransport
    {
        private readonly Channel<JsonRpcMessage> _incoming = Channel.CreateUnbounded<JsonRpcMessage>();
        private MemoryTransport? _peer;

        public string SessionId => "memory";

        public ChannelReader<JsonRpcMessage> MessageReader => _incoming.Reader;

        public static ITransport CreatePair(out ITransport server)
        {
            var client = new MemoryTransport();
            var serverTransport = new MemoryTransport();
            client._peer = serverTransport;
            serverTransport._peer = client;
            server = serverTransport;
            return client;
        }

        public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
        {
            message.JsonRpc = "2.0";
            return _peer!._incoming.Writer.WriteAsync(message, cancellationToken).AsTask();
        }

        public ValueTask DisposeAsync()
        {
            _incoming.Writer.TryComplete();
            return default;
        }
    }
}
