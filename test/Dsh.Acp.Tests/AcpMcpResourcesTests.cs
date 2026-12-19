namespace Dsh.Acp.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Scope;
using Dsh.SystemPrompt;
using Dsh.Tools;
using ModelContextProtocol.Protocol;
using System.Text.Json.Nodes;
using PromptService = Dsh.SystemPrompt.SystemPrompt;
using SystemPromptConfig = Dsh.SystemPrompt.SystemPromptConfig;

/// <summary>
/// §1086 判据：MCP 资源运行时（<c>mcpResources</c>）、三个共享资源工具、二进制投影与
/// 服务端上下文注入（<c>registerServerContext</c> 的等价物）。
/// </summary>
/// <remarks>
/// 夹具用真 <see cref="Context"/>、<see cref="PromptService"/>、<see cref="ToolRuntime"/> 与
/// <see cref="AcpMcpResourceRuntime"/>；资源提供者是记录请求的桩，不触达网络——协议传输由
/// 监督器／插件宿主判据覆盖。
/// </remarks>
public sealed class AcpMcpResourcesTests
{
    private static readonly string[] ResourceToolNames =
    [
        "list_mcp_resources",
        "list_mcp_resource_templates",
        "read_mcp_resource",
    ];

    private static readonly string[] SortedResourceToolNames =
    [
        "list_mcp_resource_templates",
        "list_mcp_resources",
        "read_mcp_resource",
    ];

    [Fact]
    public async Task OmitsEveryResourceContributionWithoutServers()
    {
        var (_, tools, prompts, _) = Setup();

        Assert.Empty(VisibleResourceTools(tools));
        var assembly = prompts.Assemble();
        Assert.DoesNotContain("mcp", PromptRender.RenderPrompt(assembly), StringComparison.Ordinal);
        Assert.DoesNotContain(assembly.Tools, tool => ResourceToolNames.Contains(tool.Name));

        foreach (var name in ResourceToolNames)
        {
            Assert.Null(tools.Get(name));
            var result = await CallAsync(tools, name, Args(("server", "missing"), ("uri", "docs://text")));
            var failure = FailureOf(result);
            Assert.Equal("UNKNOWN_TOOL", failure.Error.Info?.Code);
        }
    }

    [Fact]
    public async Task KeepsSharedToolsUntilLastProviderUnloadsAndAcceptsReplacement()
    {
        var (ctx, tools, prompts, runtime) = Setup();
        var first = new RecordingProvider();
        var second = new RecordingProvider();

        var firstFiber = await MountProvider(ctx, runtime, "first", first);
        var secondFiber = await MountProvider(ctx, runtime, "second", second);
        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools));

        await firstFiber.DisposeAsync();
        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools));
        var live = await CallAsync(tools, "list_mcp_resources", Args(("server", "second")));
        _ = SuccessOf(live);
        Assert.Single(second.Calls);

        await secondFiber.DisposeAsync();
        Assert.Empty(VisibleResourceTools(tools));
        Assert.DoesNotContain("MCP resource servers", PromptRender.RenderPrompt(prompts.Assemble()), StringComparison.Ordinal);

        // 同一运行时里注册—撤销—再注册可重复，且撤销幂等。
        var remove = runtime.Register("second", second);
        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools));
        remove();
        Assert.Empty(VisibleResourceTools(tools));
        remove();
        Assert.Empty(VisibleResourceTools(tools));
        var replace = runtime.Register("second", second);
        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools));
        replace();
        Assert.Empty(VisibleResourceTools(tools));
    }

    [Fact]
    public async Task RuntimePluginProvidesSectionAndWithdrawsToolsAndPromptOnUnload()
    {
        var ctx = new Context();
        var prompts = new PromptService(ctx, new SystemPromptConfig());
        var tools = new ToolRuntime(ctx, new ToolRuntimeConfig());
        var fiber = ctx.Plugin(AcpMcpResourceRuntime.Plugin);
        await fiber.AwaitAsync();
        var runtime = ctx.Get<AcpMcpResourceRuntime>(AcpMcpResourceRuntime.ServiceName)
            ?? throw new InvalidOperationException("mcpResources service missing");
        var provider = new RecordingProvider();
        runtime.Register("docs", provider);

        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools));
        Assert.Contains("MCP resource servers", PromptRender.RenderPrompt(prompts.Assemble()), StringComparison.Ordinal);

        await fiber.DisposeAsync();
        foreach (var name in ResourceToolNames)
        {
            Assert.Null(tools.Get(name));
        }

        Assert.DoesNotContain("MCP resource servers", PromptRender.RenderPrompt(prompts.Assemble()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExposesScopedServerOnlyToOwnerAndDescendantsAndFallsBackToInheritedProviders()
    {
        var (ctx, tools, prompts, runtime) = Setup();
        var owner = new object();
        var child = new object();
        var sibling = new object();
        _ = ScopeGraph.Bind(child, owner);
        var scoped = Scope.Mint(ctx, owner);
        var local = new RecordingProvider();
        var global = new RecordingProvider();

        var removeLocal = runtime.Register("docs", local, scoped.Ctx);
        foreach (var agent in new[] { owner, child })
        {
            Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools, agent));
            var ok = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")), agent);
            _ = SuccessOf(ok);
        }

        foreach (var agent in new object?[] { null, sibling })
        {
            Assert.Empty(VisibleResourceTools(tools, agent));
            var assembled = prompts.Assemble(new AssembleContext { Scope = agent });
            Assert.DoesNotContain("MCP resource servers", PromptRender.RenderPrompt(assembled), StringComparison.Ordinal);
            var missing = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")), agent);
            var failure = FailureOf(missing);
            Assert.Equal("UNKNOWN_TOOL", failure.Error.Info?.Code);
        }

        var removeGlobal = runtime.Register("docs", global);
        removeLocal();
        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools, child));
        _ = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")), child);
        Assert.Equal(2, local.Calls.Count);
        Assert.Single(global.Calls);

        removeGlobal();
        Assert.Empty(VisibleResourceTools(tools, owner));
        Assert.Empty(VisibleResourceTools(tools, child));

        _ = runtime.Register("docs", local, scoped.Ctx);
        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools, owner));
        await scoped.DisposeAsync();
        Assert.Empty(VisibleResourceTools(tools, owner));
    }

    [Fact]
    public async Task PublishesExplicitLiteralServerNamesAndListsOnlyCallerVisibleNames()
    {
        var (ctx, tools, prompts, runtime) = Setup();
        Assert.DoesNotContain("MCP resource servers", PromptRender.RenderPrompt(prompts.Assemble()), StringComparison.Ordinal);

        var provider = new RecordingProvider();
        var removeLiteral = runtime.Register("docs{{literal}}", provider);
        var literalPrompt = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.Contains("MCP resource servers", literalPrompt, StringComparison.Ordinal);
        Assert.Contains("server argument: [\"docs{{literal}}\"]", literalPrompt, StringComparison.Ordinal);
        removeLiteral();

        var removeGlobal = runtime.Register("docs", provider);
        var owner = new object();
        var other = new object();
        var scoped = Scope.Mint(ctx, owner);
        var removeScopedDocs = runtime.Register("docs", provider, scoped.Ctx);
        var removePrivate = runtime.Register("private", provider, scoped.Ctx);

        var ownerPrompt = PromptRender.RenderPrompt(prompts.Assemble(new AssembleContext { Scope = owner }));
        var otherPrompt = PromptRender.RenderPrompt(prompts.Assemble(new AssembleContext { Scope = other }));
        Assert.Contains("server argument: [\"docs\",\"private\"]", ownerPrompt, StringComparison.Ordinal);
        Assert.Contains("server argument: [\"docs\"]", otherPrompt, StringComparison.Ordinal);

        // 只撤掉作用域里的提供者：可见名回到继承来的全局 docs。
        removeScopedDocs();
        removePrivate();
        var ownerAfter = PromptRender.RenderPrompt(prompts.Assemble(new AssembleContext { Scope = owner }));
        Assert.Contains("server argument: [\"docs\"]", ownerAfter, StringComparison.Ordinal);

        removeGlobal();
        Assert.DoesNotContain("MCP resource servers", PromptRender.RenderPrompt(prompts.Assemble()), StringComparison.Ordinal);
        var missing = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")));
        _ = FailureOf(missing);
    }

    [Fact]
    public async Task RejectsDuplicateRegistrationInSameScopeAndRemovesOnlyDisposedRegistration()
    {
        var (ctx, tools, _, runtime) = Setup();
        var owner = new object();
        var other = new object();
        var global = new RecordingProvider();
        var local = new RecordingProvider();
        _ = runtime.Register("docs", global);
        var scoped = Scope.Mint(ctx, owner);
        var remove = runtime.Register("docs", local, scoped.Ctx);
        var duplicate = Assert.Throws<InvalidOperationException>(
            () => runtime.Register("docs", new RecordingProvider(), scoped.Ctx));
        Assert.Contains("MCP resource server \"docs\" is already registered in this scope", duplicate.Message, StringComparison.Ordinal);

        _ = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")), owner);
        Assert.Single(local.Calls);
        _ = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")), other);
        Assert.Single(global.Calls);

        remove();
        _ = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")), owner);
        Assert.Equal(2, global.Calls.Count);
    }

    [Fact]
    public async Task RoutesAllThreeOperationsWithExplicitServerAndOpaqueParameters()
    {
        var (_, tools, _, runtime) = Setup();
        var requests = new List<(AcpMcpResourceRequest Request, ToolExecution Exec)>();
        var provider = new RecordingProvider((request, exec) =>
        {
            requests.Add((request, exec));
            return Task.FromResult<object?>(Args(("resources", new List<object?>()), ("nextCursor", "next-page")));
        });
        _ = runtime.Register("docs", provider);

        _ = SuccessOf(await CallAsync(
            tools, "list_mcp_resources", Args(("server", "docs"), ("cursor", "page-2"))));
        Assert.Equal(new AcpMcpResourceRequest.ListResources("page-2"), requests[0].Request);
        Assert.False(requests[0].Exec.Signal.IsAborted);

        _ = SuccessOf(await CallAsync(
            tools, "list_mcp_resource_templates", Args(("server", "docs"))));
        Assert.Equal(new AcpMcpResourceRequest.ListResourceTemplates(), requests[1].Request);

        _ = SuccessOf(await CallAsync(
            tools, "read_mcp_resource", Args(("server", "docs"), ("uri", "docs://guide"))));
        Assert.Equal(new AcpMcpResourceRequest.ReadResource("docs://guide"), requests[2].Request);

        _ = SuccessOf(await CallAsync(
            tools, "list_mcp_resource_templates", Args(("server", "docs"), ("cursor", "template-page"))));
        Assert.Equal(new AcpMcpResourceRequest.ListResourceTemplates("template-page"), requests[3].Request);
    }

    [Fact]
    public async Task KeepsBinaryBytesProgrammaticWhileProjectingTextUriAndServerAttribution()
    {
        var (_, tools, _, runtime) = Setup();
        var value = Args(
            ("contents", new List<object?>
            {
                Args(("uri", "docs://text"), ("mimeType", "text/plain"), ("text", "Read this guide.")),
                Args(("uri", "docs://binary"), ("mimeType", "application/octet-stream"), ("blob", "AQIDBA==")),
            }));
        var provider = new RecordingProvider((_, _) => Task.FromResult<object?>(value));
        _ = runtime.Register("docs", provider);

        var result = await CallAsync(
            tools, "read_mcp_resource", Args(("server", "docs"), ("uri", "docs://text")));
        var success = SuccessOf(result);
        Assert.Equal(JsonNodes.Text(JsonNodes.To(value)), JsonNodes.Text(JsonNodes.To(success.Value)));

        Assert.Single(success.Content);
        var text = Assert.IsType<TextBlock>(success.Content[0]);
        Assert.Equal(
            "MCP server: docs\n"
            + "{\"contents\":["
            + "{\"uri\":\"docs://text\",\"mimeType\":\"text/plain\",\"text\":\"Read this guide.\"},"
            + "{\"uri\":\"docs://binary\",\"mimeType\":\"application/octet-stream\","
            + "\"blob\":\"[binary resource: 8 base64 characters; available to programmatic callers]\"}]}",
            text.Text);
        Assert.DoesNotContain("AQIDBA==", text.Text, StringComparison.Ordinal);
        Assert.Contains("AQIDBA==", JsonNodes.Text(JsonNodes.To(success.Value)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsMissingParametersAndUnavailableServersBeforeDispatch()
    {
        var (_, tools, _, runtime) = Setup();
        var provider = new RecordingProvider();
        _ = runtime.Register("docs", provider);

        var failure = FailureOf(await CallAsync(
            tools, "read_mcp_resource", Args(("uri", "docs://text"))));
        Assert.Contains("missing required property", failure.Error.Message, StringComparison.Ordinal);
        var missingUriFailure = FailureOf(await CallAsync(
            tools, "read_mcp_resource", Args(("server", "docs"))));
        Assert.Contains("missing required property", missingUriFailure.Error.Message, StringComparison.Ordinal);

        var missing = await CallAsync(
            tools, "read_mcp_resource", Args(("server", "missing"), ("uri", "docs://text")));
        var missingFailure = FailureOf(missing);
        Assert.Contains("unavailable in this agent", missingFailure.Error.Message, StringComparison.Ordinal);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public async Task RetainsToolsWhileProviderRequestsFail()
    {
        var (_, tools, prompts, runtime) = Setup();
        var provider = new RecordingProvider((_, _) =>
            Task.FromException<object?>(new InvalidOperationException("MCP server disconnected")));
        _ = runtime.Register("docs", provider);

        var result = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")));
        var failure = FailureOf(result);
        Assert.Contains("MCP server disconnected", failure.Error.Message, StringComparison.Ordinal);
        Assert.Equal(SortedResourceToolNames, VisibleResourceTools(tools));
        Assert.Contains("server argument: [\"docs\"]", PromptRender.RenderPrompt(prompts.Assemble()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RollsBackPartialSharedToolRegistration(bool scoped)
    {
        var (ctx, tools, prompts, runtime) = Setup();
        var owner = new object();
        var scopedRegistration = scoped ? Scope.Mint(ctx, owner) : null;
        var registrationCtx = scopedRegistration?.Ctx ?? ctx;
        var removeConflict = tools.Register(NativeTool("list_mcp_resource_templates"), registrationCtx);

        var error = Assert.Throws<InvalidOperationException>(
            () => runtime.Register("docs", new RecordingProvider(), registrationCtx));
        Assert.Contains("already registered", error.Message, StringComparison.Ordinal);
        Assert.Null(tools.Get("list_mcp_resources", scoped ? owner : null));
        var assembled = prompts.Assemble(scoped ? new AssembleContext { Scope = owner } : new AssembleContext());
        Assert.DoesNotContain("MCP resource servers", PromptRender.RenderPrompt(assembled), StringComparison.Ordinal);

        removeConflict();
        _ = runtime.Register("docs", new RecordingProvider(), registrationCtx);
        Assert.Equal(
            SortedResourceToolNames,
            VisibleResourceTools(tools, scoped ? owner : null));
    }

    [Fact]
    public async Task ServerContextRegistersIntoSharedPromptAndResources()
    {
        var (ctx, tools, prompts, _) = Setup();
        var provider = new RecordingProvider();
        var instructions = "MCP server: docs\nKeep {{server.template}} literal.";
        var mcpOrder = PromptOrders.SectionOrder("MCP_SERVERS");
        using var before = prompts.Section(new PromptSection
        {
            Name = "probe:before",
            Order = mcpOrder - 1,
            Text = "BEFORE_PROBE",
        });
        using var after = prompts.Section(new PromptSection
        {
            Name = "probe:after",
            Order = mcpOrder + 1,
            Text = "AFTER_PROBE",
        });
        var handles = AcpMcpServerContext.Register(ctx, "docs", provider, () => instructions);

        var assembly = prompts.Assemble();
        var sectionNames = assembly.Sections.Select(section => section.Name).ToList();
        Assert.Contains(AcpMcpResourceRuntime.SystemPromptSectionName, sectionNames);
        Assert.Contains("mcp:docs", sectionNames);
        var runtimeSection = Assert.Single(assembly.Sections, section => section.Name == AcpMcpResourceRuntime.SystemPromptSectionName);
        Assert.Equal(false, runtimeSection.Interpolate);
        var promptSection = Assert.Single(assembly.Sections, section => section.Name == "mcp:docs");
        Assert.Equal(false, promptSection.Interpolate);
        Assert.True(sectionNames.IndexOf("probe:before") < sectionNames.IndexOf("mcp:docs"));
        Assert.True(sectionNames.IndexOf("mcp:docs") < sectionNames.IndexOf("probe:after"));
        Assert.True(sectionNames.IndexOf("probe:before") < sectionNames.IndexOf(AcpMcpResourceRuntime.SystemPromptSectionName));
        Assert.True(sectionNames.IndexOf(AcpMcpResourceRuntime.SystemPromptSectionName) < sectionNames.IndexOf("probe:after"));

        var prompt = PromptRender.RenderPrompt(assembly);
        Assert.Contains(instructions, prompt, StringComparison.Ordinal);
        instructions = "MCP server: docs\nUpdated instructions.";
        prompt = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.Contains("Updated instructions.", prompt, StringComparison.Ordinal);
        _ = SuccessOf(await CallAsync(tools, "list_mcp_resources", Args(("server", "docs"))));

        await handles.DisposeAsync();
        prompt = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.DoesNotContain("MCP server: docs", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("MCP resource servers", prompt, StringComparison.Ordinal);
        var result = await CallAsync(tools, "list_mcp_resources", Args(("server", "docs")));
        var failure = FailureOf(result);
        Assert.Equal("UNKNOWN_TOOL", failure.Error.Info?.Code);
    }

    [Fact]
    public async Task ScopedServerContextInstructionsAreVisibleOnlyToOwningScope()
    {
        var (ctx, _, prompts, _) = Setup();
        var scopeKey = new object();
        var scope = Scope.Mint(ctx, scopeKey);
        var handles = AcpMcpServerContext.Register(
            scope.Ctx,
            "private",
            new RecordingProvider(),
            () => "Private server instructions.");

        var own = PromptRender.RenderPrompt(prompts.Assemble(new AssembleContext { Scope = scopeKey }));
        var none = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.Contains("Private server instructions.", own, StringComparison.Ordinal);
        Assert.DoesNotContain("Private server instructions.", none, StringComparison.Ordinal);

        await handles.DisposeAsync();
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task SortsAndQuotesVisibleServerNames()
    {
        var (_, _, prompts, runtime) = Setup();
        var removeZeta = runtime.Register("zeta", new RecordingProvider());
        var removeAlpha = runtime.Register("alpha", new RecordingProvider());
        var prompt = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.Contains("as the server argument: [\"alpha\",\"zeta\"].", prompt, StringComparison.Ordinal);
        removeZeta();
        removeAlpha();
    }

    [Fact]
    public async Task ResourceToolsAdvertiseUpstreamDescriptionsAndParameters()
    {
        var (_, tools, _, runtime) = Setup();
        _ = runtime.Register("docs", new RecordingProvider());
        var schemas = tools.Schemas().ToDictionary(schema => schema.Name, StringComparer.Ordinal);

        var list = schemas["list_mcp_resources"];
        Assert.Equal("List resources available from an MCP server.", list.Description);
        Assert.Equal("object", list.Parameters["type"]);
        var listProperties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(list.Parameters["properties"]);
        var listServer = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(listProperties["server"]);
        Assert.Equal("string", listServer["type"]);
        Assert.False(listServer.ContainsKey("required"));
        Assert.Equal("Configured MCP server name.", listServer["description"]);
        var listCursor = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(listProperties["cursor"]);
        Assert.Equal("string", listCursor["type"]);
        Assert.Equal("Continuation cursor returned by this server.", listCursor["description"]);
        Assert.Equal(
            ["server"],
            Assert.IsAssignableFrom<IEnumerable<object?>>(list.Parameters["required"]).Select(item => (string?)item));

        var templates = schemas["list_mcp_resource_templates"];
        Assert.Equal("List parameterized resource URI templates from an MCP server.", templates.Description);
        var templateProperties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(templates.Parameters["properties"]);
        var templateServer = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(templateProperties["server"]);
        Assert.Equal("string", templateServer["type"]);
        var templateCursor = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(templateProperties["cursor"]);
        Assert.Equal("Continuation cursor returned by this server.", templateCursor["description"]);
        Assert.Equal(
            ["server"],
            Assert.IsAssignableFrom<IEnumerable<object?>>(templates.Parameters["required"]).Select(item => (string?)item));

        var read = schemas["read_mcp_resource"];
        Assert.Equal(
            "Read an MCP resource by URI from the named server. Use a listed URI or an expanded resource template.",
            read.Description);
        var readProperties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(read.Parameters["properties"]);
        Assert.Equal("Configured MCP server name.", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(readProperties["server"])["description"]);
        var readUri = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(readProperties["uri"]);
        Assert.Equal("string", readUri["type"]);
        Assert.Equal("Resource URI to read.", readUri["description"]);
        Assert.Equal(
            ["server", "uri"],
            Assert.IsAssignableFrom<IEnumerable<object?>>(read.Parameters["required"]).Select(item => (string?)item));
    }

    [Fact]
    public void ProjectsProtocolResourceContentsWithBase64Blob()
    {
        // 官方 SDK 2.5.0 的多态转换器把 Blob 写成原始字节字符串；监督器的投影必须按协议输出 base64。
        var blob = new BlobResourceContents
        {
            Uri = "memo://binary",
            MimeType = "application/octet-stream",
            Blob = Convert.FromBase64String("AQIDBA=="),
            Meta = new JsonObject { ["origin"] = "blob" },
        };
        var blobJson = AcpMcpConnectionSupervisor.ResourceContentsJson(blob);
        Assert.Equal("memo://binary", blobJson["uri"]);
        Assert.Equal("application/octet-stream", blobJson["mimeType"]);
        Assert.Equal("AQIDBA==", blobJson["blob"]);
        Assert.Equal("blob", Assert.IsType<Dictionary<string, object?>>(blobJson["_meta"])["origin"]);
        Assert.False(blobJson.ContainsKey("text"));

        var text = new TextResourceContents
        {
            Uri = "memo://text",
            MimeType = "text/plain",
            Text = "Read this guide.",
        };
        var textJson = AcpMcpConnectionSupervisor.ResourceContentsJson(text);
        Assert.Equal("memo://text", textJson["uri"]);
        Assert.Equal("text/plain", textJson["mimeType"]);
        Assert.Equal("Read this guide.", textJson["text"]);
        Assert.False(textJson.ContainsKey("blob"));
        Assert.False(textJson.ContainsKey("_meta"));
    }

    [Fact]
    public void RequiresToolsService()
    {
        var ctx = new Context();
        var error = Assert.Throws<InvalidOperationException>(() => new AcpMcpResourceRuntime(ctx));
        Assert.Contains(
            "mcpResources requires the tools service; load ToolRuntime first",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefersResourceRegistrationUntilRuntimeAppearsAndWithdrawsCleanly()
    {
        // 资源服务后出现：注册时挂延迟注入，服务到场后补挂工具；显式撤下必须回到空。
        var ctx = new Context();
        var prompts = new PromptService(ctx, new SystemPromptConfig());
        var tools = new ToolRuntime(ctx, new ToolRuntimeConfig());
        var provider = new RecordingProvider();
        var handles = AcpMcpServerContext.Register(ctx, "docs", provider, () => "Late resource instructions.");
        var deferredPrompt = PromptRender.RenderPrompt(prompts.Assemble());
        Assert.Contains("Late resource instructions.", deferredPrompt, StringComparison.Ordinal);

        var runtime = new AcpMcpResourceRuntime(ctx);
        await WaitUntilAsync(
            () => VisibleResourceTools(tools).Length == 3,
            "deferred mcpResources activation");
        _ = SuccessOf(await CallAsync(tools, "list_mcp_resources", Args(("server", "docs"))));
        await handles.DisposeAsync();
        Assert.Empty(VisibleResourceTools(tools));
        Assert.DoesNotContain(
            "Late resource instructions.",
            PromptRender.RenderPrompt(prompts.Assemble()),
            StringComparison.Ordinal);
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────

    private static async Task WaitUntilAsync(Func<bool> condition, string because, int timeoutMs = 4_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"timed out waiting for {because}");
            }

            await Task.Delay(10);
        }
    }

    private static (Context Ctx, ToolRuntime Tools, PromptService Prompts, AcpMcpResourceRuntime Runtime) Setup()
    {
        var ctx = new Context();
        var prompts = new PromptService(ctx, new SystemPromptConfig());
        var tools = new ToolRuntime(ctx, new ToolRuntimeConfig());
        var runtime = new AcpMcpResourceRuntime(ctx);
        return (ctx, tools, prompts, runtime);
    }

    private static ToolExecutionResult.Success SuccessOf(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Success success)
        {
            return success;
        }

        var detail = result is ToolExecutionResult.Failure failure ? failure.Error.Message : "unknown result";
        Assert.Fail($"expected success, got failure: {detail}");
        throw new InvalidOperationException();
    }

    private static ToolExecutionResult.Failure FailureOf(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Failure failure)
        {
            return failure;
        }

        Assert.Fail("expected failure, got success");
        throw new InvalidOperationException();
    }

    private static string[] VisibleResourceTools(ToolRuntime tools, object? agent = null) =>
        tools.Schemas(agent)
            .Select(schema => schema.Name)
            .Where(name => ResourceToolNames.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] pairs)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            args[key] = value;
        }

        return args;
    }

    private static Task<ToolExecutionResult> CallAsync(
        ToolRuntime tools,
        string name,
        object? args,
        object? agent = null) =>
        tools.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("resource-test"),
            name,
            args,
            new AbortController().Signal,
            Agent: agent));

    private static async Task<Fiber> MountProvider(
        Context ctx,
        AcpMcpResourceRuntime runtime,
        string server,
        AcpMcpResourceProvider provider)
    {
        var fiber = ctx.Inject(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [AcpMcpResourceRuntime.ServiceName] = null,
            },
            (inner, _) =>
            {
                runtime.Register(server, provider, inner);
                return Effect.None.Instance;
            },
            $"test/provider({server})");
        return await fiber.AwaitAsync();
    }

    private static ToolDefinition NativeTool(string name) =>
        new(
            new ToolSchema(
                name,
                "Native",
                new Dictionary<string, object?> { ["type"] = "object" }),
            new ToolOutputDefinition(
                Dsh.Tools.JsonSchemaGuard.AssertSupportedJsonSchema(
                    new Dictionary<string, object?> { ["type"] = "string" }),
                (_, value) => [new TextBlock((string)value!)]),
            (_, _) => Task.FromResult<object?>("native"));

    private sealed class RecordingProvider(
        Func<AcpMcpResourceRequest, ToolExecution, Task<object?>>? respond = null) : AcpMcpResourceProvider
    {
        private readonly Func<AcpMcpResourceRequest, ToolExecution, Task<object?>> _respond =
            respond ?? ((_, _) => Task.FromResult<object?>(Args(("resources", new List<object?>()))));

        public List<(AcpMcpResourceRequest Request, ToolExecution Exec)> Calls { get; } = [];

        public Task<object?> RequestAsync(AcpMcpResourceRequest request, ToolExecution exec)
        {
            Calls.Add((request, exec));
            return _respond(request, exec);
        }
    }
}
