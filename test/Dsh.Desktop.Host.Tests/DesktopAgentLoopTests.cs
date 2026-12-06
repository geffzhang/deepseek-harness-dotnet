namespace Dsh.Desktop.Host.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Llm;
using Dsh.Rpc.Host;
using Dsh.Sdk;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SessionQuery;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 桌面宿主装上"能跑一轮"的六件套（`C399` / P2.2）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只钉"装配齐了"，不钉"回合跑通了"。</b> 六件套的每一件都有独立判据，
/// 而 `AgentLoop.Plugin` 的 inject 闸门是**静默**的（缺一件就停在 PENDING，`AwaitAsync()` 照常返回），
/// 所以这里必须**逐件读回**——只读"启动没抛异常"等于什么都没判。
/// </para>
/// <para>
/// <b>模型适配器是可注入的唯一一格</b>（`DesktopHostOptions`）。判据用假适配器：
/// 真机要 API key 与网络，那两样都不该出现在装配判据里。
/// </para>
/// </remarks>
public sealed class DesktopAgentLoopTests
{
    [Fact]
    public async Task T2379AllSixInjectedServicesArePresentAfterBoot()
    {
        using var fixture = FileSystemFixture.Create("dsh-loop");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var ctx = result.Context;
        Assert.NotNull(ctx.Get<PromptService>(PromptService.ServiceName));
        Assert.NotNull(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));
        Assert.NotNull(ctx.Get<SessionStore>(SessionStore.ServiceName));
        Assert.NotNull(ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        Assert.NotNull(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));
        Assert.NotNull(ctx.Get<ILlmCallSource>(LlmRuntime.ServiceName));

        // ⚠️ 工厂要**显式读回**：缺依赖时 fiber 停在 PENDING，启动一声不响地成功，
        // 症状要到用户输入第一句话时才出现——那时已经过了五道 UI。
        var loop = ctx.Get<AgentLoop>(AgentLoop.ServiceName);
        Assert.NotNull(loop);
    }

    [Fact]
    public async Task T2380TheHostBootsWithoutAModelButTheFactoryIsStillThere()
    {
        using var fixture = FileSystemFixture.Create("dsh-loop");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        // **没配模型不是启动失败**：桌面要先能起来、让用户看见工具与工作区，
        // 否则第一次启动就卡在"请配置 API key"，连界面长什么样都看不到。
        Assert.NotNull(result.Context.Get<AgentLoop>(AgentLoop.ServiceName));
        Assert.Empty(result.Context.Get<LlmRuntime>(LlmRuntime.ServiceName)!.ListProviders());
    }

    [Fact]
    public async Task T2494TheDesktopMountsTheForwardedEventBroker()
    {
        using var fixture = FileSystemFixture.Create("dsh-remote-events");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var broker = result.Context.Get<RemoteEventBroker>(RemoteEventBridge.ServiceName, strict: false);
        Assert.NotNull(broker);
        Assert.NotNull(broker.Home);
    }

    [Fact]
    public async Task T2545TheDesktopMountsTheSdkImageStore()
    {
        using var fixture = FileSystemFixture.Create("dsh-sdk-image-store");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var store = result.Context.Get<ISdkImageStore>(SdkDirectoryImageStore.ServiceName, strict: false);
        Assert.IsType<SdkDirectoryImageStore>(store);
        Assert.True(Directory.Exists(Path.Combine(fixture.Root, ".sdk", "images")));
    }

    [Fact]
    public async Task T2546TheDesktopRegistersTheRealAgentFactory()
    {
        using var fixture = FileSystemFixture.Create("dsh-real-agent-factory");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        var agents = result.Context.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: true)
            ?? throw new InvalidOperationException("the desktop booted without the agent registry");
        var options = AgentRegistrySessionOpener.ToAgentOptions(
            new SdkInitializeRoute(fixture.Root, "mock", "mock", null, null));

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => agents.ResumeAsync(
            result.Context,
            new ResumeAgentOptions
            {
                ResumeSessionId = new SessionId("missing-session"),
                AgentOptions = options,
            }));

        // 真工厂在场时，缺会话的错来自恢复路径，而不是注册表"还没装 factory"。
        Assert.DoesNotContain(AgentRegistry.NoFactoryMessage, failure?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task T2551TheDesktopMountsTheSubagentWaiter()
    {
        using var fixture = FileSystemFixture.Create("dsh-subagents");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var waiter = result.Context.Get<ISubagentWaiter>(SubagentWaiter.ServiceName, strict: false);
        Assert.IsType<SubagentWaiter>(waiter);
    }

    [Fact]
    public async Task CatalogQueryIsRegisteredAndListsParentCatalog()
    {
        using var fixture = FileSystemFixture.Create("dsh-subagent-catalog");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        var store = result.Context.Get<SessionStore>(SessionStore.ServiceName)!;
        var parent = store.Create(id: new SessionId("catalog-host-parent"));
        SubagentCatalog.EstablishExternal(
            parent,
            new SessionId("external-child"),
            "External child",
            20);

        var query = result.Context.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName);
        Assert.NotNull(query);
        var children = await query!.ListChildrenAsync(parent.Id);

        var child = Assert.Single(children);
        Assert.Equal(new SessionId("external-child"), child.Id);
        Assert.Equal(SubagentCatalogMode.External, child.Mode);
        Assert.Equal("External child", child.Label);
    }

    [Fact]
    public async Task T2579TheDesktopMountsTheLocalSubagentRuntime()
    {
        using var fixture = FileSystemFixture.Create("dsh-subagent-runtime");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var runtime = result.Context.Get<ISubagentRuntime>(SubagentRuntime.ServiceName, strict: false);
        Assert.IsType<SubagentRuntime>(runtime);
        Assert.Same(runtime, result.Context.Get<ISubagentMessagingRuntime>(SubagentRuntime.MessagingServiceName));
        Assert.NotNull(result.Context.Get<SessionHistoryReader>(SessionHistoryReader.ServiceName, strict: false));
    }

    [Fact]
    public async Task T2461TheDesktopMountsTheLlmRemoteAdapterUnderItsOwnName()
    {
        using var fixture = FileSystemFixture.Create("dsh-llm-remote");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var adapter = Assert.IsType<LlmRemoteServiceAdapter>(
            result.Context.Get<object>(LlmRemoteServiceAdapter.ServiceName, strict: false));
        Assert.Equal("llm", adapter.RemoteBinding.ServiceKey);
        Assert.NotNull(result.Context.Get<ILlmCallSource>(LlmRuntime.ServiceName));
    }

    [Fact]
    public async Task T2445TheDesktopMountsTheSessionLookupProvider()
    {
        using var fixture = FileSystemFixture.Create("dsh-session-lookup");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var registry = Assert.IsType<LookupRegistry>(
            result.Context.Get<LookupRegistry>(LookupRegistry.ServiceName, strict: false));
        var lookup = registry.Get(SessionLookupProvider.LookupKey);
        Assert.NotNull(lookup);
        Assert.Equal("sessionId", lookup.Wire);
    }

    [Fact]
    public async Task T2439TheDesktopMountsTheWorkingDirectoryTool()
    {
        using var fixture = FileSystemFixture.Create("dsh-wd-tool");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        // ⚠️ 服务与接缝在場不等于模型看得见工具；上游 tool-working-directory 是独立插件，
        //    桌面少挂一次，用户与模型都看不到 working_directory。
        Assert.Contains("working_directory", result.Tools);
    }

    [Fact]
    public async Task T2427TheWorkingDirectorySeamIsMountedUnderItsOwnNameAfterBoot()
    {
        using var fixture = FileSystemFixture.Create("dsh-wd-seam-mount");
        var result = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        // ⚠️ 只 `new` 不 `Provide` 时，T2426 照样绿，真工具层却仍报
        //    "run_code with an Agent requires workingDirectory"。按工具层用的名字读回才算数。
        var seam = result.Context.Get<IWorkingDirectorySeam>(
            ToolRuntime.WorkingDirectorySeamName, strict: false);
        Assert.IsType<AgentWorkingDirectorySeam>(seam);
    }

    [Fact]
    public async Task T2381AnInjectedAdapterIsRegisteredOnTheRealLlmRuntime()
    {
        using var fixture = FileSystemFixture.Create("dsh-loop");
        var adapter = new TextAdapter();

        var result = await DesktopHost.StartAsync(
            fixture.Root,
            fixture.PathOf("config.json"),
            new DesktopHostOptions
            {
                LlmAdapters = [new DesktopLlmAdapter("mock", adapter)],
            });

        // 注册进 `LlmRuntime` 而不是塞给代理——后者会绕过 `llm/stream` 瀑布。
        var llm = result.Context.Get<LlmRuntime>(LlmRuntime.ServiceName)!;
        Assert.Contains(llm.ListProviders(), provider => provider.Id == "mock");
    }

    /// <summary>只吐一段文本就正常收尾的假模型。</summary>
    private sealed class TextAdapter : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            await Task.Yield();
            yield return new TextDeltaChunk(0, "hi");
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
