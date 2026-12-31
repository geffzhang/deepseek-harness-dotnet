namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.Tools;

/// <summary>
/// N037 其余组件：`tool-subagent-control` 全局控制工具判据
/// （对齐上游 `packages/subagent/tool-subagent-control`）。
/// </summary>
public sealed class SubagentControlToolsTests
{
    [Fact]
    public async Task T3174RegistersThreeGlobalToolsWithUpstreamSchemas()
    {
        await using var fixture = await Fixture.CreateAsync();
        var schemas = fixture.Tools.Schemas(fixture.Parent.Agent).ToDictionary(schema => schema.Name, StringComparer.Ordinal);

        Assert.Equal(3, schemas.Count);
        Assert.True(schemas.ContainsKey("send_message"));
        Assert.True(schemas.ContainsKey("interrupt_agent"));
        Assert.True(schemas.ContainsKey("list_agents"));

        var send = schemas["send_message"];
        Assert.Contains("Returns delivery confirmation, not the agent's answer.", send.Description, StringComparison.Ordinal);
        var sendProps = AsMap(send.Parameters["properties"]);
        Assert.Equal(["agent_id", "message"], sendProps.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Equal(["agent_id", "message"], AsArray(send.Parameters["required"]));

        var interrupt = schemas["interrupt_agent"];
        Assert.Contains("External executions stop permanently and cannot receive follow-ups.", interrupt.Description, StringComparison.Ordinal);
        Assert.Equal(["agent_id"], AsArray(interrupt.Parameters["required"]));

        var list = schemas["list_agents"];
        Assert.Equal(["children", "descendants"], AsArray(AsMap(AsMap(list.Parameters["properties"])["scope"])["enum"]));
        Assert.False(list.Parameters.ContainsKey("required"));
    }

    [Fact]
    public async Task T3175UninstallRemovesAllThreeToolsWithItsFiber()
    {
        await using var fixture = await Fixture.CreateAsync();
        Assert.Equal(3, fixture.Tools.Schemas(fixture.Parent.Agent).Count(schema =>
            schema.Name is "send_message" or "interrupt_agent" or "list_agents"));

        await fixture.Control.DisposeAsync();

        Assert.DoesNotContain(fixture.Tools.Schemas(fixture.Parent.Agent), schema =>
            schema.Name is "send_message" or "interrupt_agent");
        Assert.Contains(fixture.Tools.Schemas(fixture.Parent.Agent), schema => schema.Name == "list_agents");

        await fixture.List.DisposeAsync();

        Assert.DoesNotContain(fixture.Tools.Schemas(fixture.Parent.Agent), schema =>
            schema.Name is "send_message" or "interrupt_agent" or "list_agents");
    }

    [Theory]
    [InlineData("send_message", """{"agent_id":"other","message":"hi"}""")]
    [InlineData("interrupt_agent", """{"agent_id":"other"}""")]
    [InlineData("list_agents", """{}""")]
    public async Task T3176ControlToolsFailLoudWithoutCallingAgent(string name, string json)
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await fixture.CallAsync(name, json, agent: null);

        Assert.Contains("requires a calling agent", ErrorOf(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3177SendMessageDeliversToDirectContinuableChildAndReportsMessageId()
    {
        await using var fixture = await Fixture.CreateAsync();
        var child = await fixture.CreateChildAsync("child", fixture.Parent.Agent);

        var result = await fixture.CallAsync("send_message",
            """{"agent_id":"child","message":"hello"}""", fixture.Parent.Agent);

        var value = AsMap(AssertSuccess(result).Value);
        Assert.True(value["messageId"] is string id && id.Length > 0);
        Assert.Equal("message delivered to agent child", TextOf(result));
        Assert.Contains(child.Agent.Inbox.NextStep, message =>
            message.Source is AgentMessageSource { SenderSessionId: "parent" }
            && message.Content.OfType<TextBlock>().Any(block => block.Text == "hello"));
    }

    [Fact]
    public async Task T3178SendMessageRejectsUnauthorizedTargetWithoutDelivering()
    {
        await using var fixture = await Fixture.CreateAsync();
        var child = await fixture.CreateChildAsync("child", fixture.Parent.Agent);
        var unrelated = await fixture.CreateChildAsync("unrelated", null);

        var result = await fixture.CallAsync("send_message",
            """{"agent_id":"unrelated","message":"hello"}""", fixture.Parent.Agent);

        Assert.True(result.Value is ToolExecutionResult.Failure);
        Assert.DoesNotContain(unrelated.Agent.Inbox.NextStep, message =>
            message.Content.OfType<TextBlock>().Any(block => block.Text == "hello"));
        Assert.DoesNotContain(unrelated.Agent.Inbox.NextTurn, message =>
            message.Content.OfType<TextBlock>().Any(block => block.Text == "hello"));
        Assert.DoesNotContain(child.Agent.Inbox.NextStep, message =>
            message.Content.OfType<TextBlock>().Any(block => block.Text == "hello"));
    }

    [Fact]
    public async Task T3179InterruptAgentCancelsLocalDirectChildWithAncestorAuthority()
    {
        await using var fixture = await Fixture.CreateAsync();
        var child = await fixture.CreateChildAsync("child", fixture.Parent.Agent);
        ((SubagentWaiterTests.FakeAgent)child.Agent).Status = AgentStatus.Running;

        var result = await fixture.CallAsync("interrupt_agent", """{"agent_id":"child"}""", fixture.Parent.Agent);

        var value = AsMap(AssertSuccess(result).Value);
        Assert.Equal(true, value["accepted"]);
        Assert.Equal("interrupt requested for agent child", TextOf(result));
        Assert.Single(((SubagentWaiterTests.FakeAgent)child.Agent).Cancels, item => item.Cause is ParentAgentCancel);
    }

    [Fact]
    public async Task T3180InterruptAgentRejectsSelfSiblingAndUnrelatedCallers()
    {
        await using var fixture = await Fixture.CreateAsync();
        var child = await fixture.CreateChildAsync("child", fixture.Parent.Agent);
        var sibling = await fixture.CreateChildAsync("sibling", fixture.Parent.Agent);
        var unrelated = await fixture.CreateChildAsync("unrelated", null);

        foreach (var caller in new[] { child.Agent, sibling.Agent, unrelated.Agent })
        {
            var result = await fixture.CallAsync("interrupt_agent", """{"agent_id":"child"}""", caller);
            Assert.True(result.Value is ToolExecutionResult.Failure, ErrorOf(result));
        }
        Assert.Empty(((SubagentWaiterTests.FakeAgent)child.Agent).Cancels);
    }

    [Fact]
    public async Task T3181InterruptAgentAcceptsAbsentTargetAsNoOpAndRejectsSelfTarget()
    {
        await using var fixture = await Fixture.CreateAsync();
        var missing = await fixture.CallAsync("interrupt_agent", """{"agent_id":"missing-child"}""", fixture.Parent.Agent);
        Assert.Equal(true, AsMap(AssertSuccess(missing).Value)["accepted"]);

        var self = await fixture.CallAsync("interrupt_agent", """{"agent_id":"parent"}""", fixture.Parent.Agent);
        Assert.Contains("cannot interrupt itself", ErrorOf(self), StringComparison.Ordinal);
        Assert.Empty(((SubagentWaiterTests.FakeAgent)fixture.Parent.Agent).Cancels);
    }

    [Fact]
    public async Task T3182ListAgentsRendersEmptyResultAsNoSubagents()
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await fixture.CallAsync("list_agents", "{}", fixture.Parent.Agent);

        Assert.Equal("(no subagents)", TextOf(result));
        Assert.Empty((IReadOnlyList<object?>)AssertSuccess(result).Value!);
    }

    [Fact]
    public async Task T3183ListAgentsRejectsUnknownScope()
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await fixture.CallAsync("list_agents", """{"scope":"all"}""", fixture.Parent.Agent);
        Assert.True(result.Value is ToolExecutionResult.Failure);
        Assert.Contains("must be one of", ErrorOf(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3184ListAgentsChildrenListsContinuableChildrenInOrderWithRegistryStatus()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.CreateChildAsync("first", fixture.Parent.Agent);
        var second = await fixture.CreateChildAsync("second", fixture.Parent.Agent);
        ((SubagentWaiterTests.FakeAgent)first.Agent).Status = AgentStatus.Idle;
        ((SubagentWaiterTests.FakeAgent)second.Agent).Status = AgentStatus.Running;
        fixture.Catalog.Children =
        [
            new SubagentCatalogEntry(new SessionId("first"), 1, SubagentCatalogMode.Continuable, "First"),
            new SubagentCatalogEntry(new SessionId("second"), 2, SubagentCatalogMode.Continuable, "Second"),
            new SubagentCatalogEntry(new SessionId("oneshot"), 3, SubagentCatalogMode.OneShot, "One shot"),
            new SubagentCatalogEntry(new SessionId("external"), 4, SubagentCatalogMode.External, "External"),
        ];

        var result = await fixture.CallAsync("list_agents", "{}", fixture.Parent.Agent);
        var rows = Assert.IsAssignableFrom<IReadOnlyList<object?>>(AssertSuccess(result).Value)
            .Select(AsMap).ToArray();

        Assert.Equal(2, rows.Length);
        Assert.Equal("first", rows[0]["id"]);
        Assert.Equal("First", rows[0]["label"]);
        Assert.Equal("inactive", rows[0]["status"]);
        Assert.Equal("second", rows[1]["id"]);
        Assert.Equal("running", rows[1]["status"]);
        Assert.Equal("first [inactive] — First\nsecond [running] — Second", TextOf(result));
        Assert.NotNull(first);
    }

    [Fact]
    public async Task T3185ListAgentsDescendantsWalksTreeWithParentDepthAndDiagnostics()
    {
        await using var fixture = await Fixture.CreateAsync();
        var child = await fixture.CreateChildAsync("child", fixture.Parent.Agent);
        ((SubagentWaiterTests.FakeAgent)child.Agent).Status = AgentStatus.Running;
        fixture.Catalog.Descendants =
        [
            new SubagentDescendantChild(new SessionId("child"), 1, new SessionId("parent"), 1,
                SubagentCatalogMode.Continuable, "Child", SubagentCatalogActivity.Running, true),
            new SubagentDescendantDiagnostic(new SessionId("broken"), new SessionId("child"), 2,
                SubagentCatalogDiagnosticReason.Corrupt),
            new SubagentDescendantChild(new SessionId("oneshot"), 2, new SessionId("child"), 2,
                SubagentCatalogMode.OneShot, "One shot", SubagentCatalogActivity.Inactive, false),
        ];

        var result = await fixture.CallAsync("list_agents", """{"scope":"descendants"}""", fixture.Parent.Agent);
        var rows = Assert.IsAssignableFrom<IReadOnlyList<object?>>(AssertSuccess(result).Value)
            .Select(AsMap).ToArray();

        Assert.Equal(2, rows.Length);
        Assert.Equal("child", rows[0]["id"]);
        Assert.Equal("parent", rows[0]["parent"]);
        Assert.Equal(1, rows[0]["depth"]);
        Assert.Equal("running", rows[0]["status"]);
        Assert.Equal("diagnostic", rows[1]["kind"]);
        Assert.Equal("broken", rows[1]["id"]);
        Assert.Equal("corrupt", rows[1]["reason"]);
        Assert.Equal("child", rows[1]["parent"]);
        Assert.Equal(2, rows[1]["depth"]);
        Assert.Equal("child [running] parent=parent depth=1 — Child\nbroken [diagnostic: corrupt] parent=child depth=2", TextOf(result));
    }

    [Fact]
    public async Task T3186ListAgentsForwardsCancellationSignalToCatalog()
    {
        await using var fixture = await Fixture.CreateAsync();
        var abort = new AbortController();
        fixture.Catalog.BlockDescendants = true;

        var running = fixture.CallAsync("list_agents", """{"scope":"descendants"}""",
            fixture.Parent.Agent, abort.Signal);
        await fixture.Catalog.DescendantsEntered.WaitAsync(TimeSpan.FromSeconds(3));
        abort.Abort(new OperationCanceledException());

        var aborted = await running;
        Assert.True(aborted.Value is ToolExecutionResult.Failure, "cancelled catalog call must fail the tool call");
        Assert.True(fixture.Catalog.LastCancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task T3187ControlToolsReturnRenderedTextFromOutputDefinitions()
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await fixture.CallAsync("interrupt_agent", """{"agent_id":"absent"}""", fixture.Parent.Agent);

        Assert.Equal("interrupt requested for agent absent", TextOf(result));
    }

    private static ToolExecutionResult.Success AssertSuccess(ToolExecutionResult result) =>
        result.Value is ToolExecutionResult.Success success
            ? success
            : throw new Xunit.Sdk.XunitException(ErrorOf(result));

    private static string TextOf(ToolExecutionResult result) =>
        string.Join(string.Empty, AssertSuccess(result).Content.OfType<TextBlock>().Select(block => block.Text));

    private static string ErrorOf(ToolExecutionResult result) =>
        Assert.IsType<ToolExecutionResult.Failure>(result.Value).Error.Message;

    private static object? Parse(System.Text.Json.JsonElement element) => element.ValueKind switch
    {
        System.Text.Json.JsonValueKind.Object => element.EnumerateObject()
            .ToDictionary(property => property.Name, property => Parse(property.Value), StringComparer.Ordinal),
        System.Text.Json.JsonValueKind.Array => element.EnumerateArray().Select(Parse).ToArray(),
        System.Text.Json.JsonValueKind.String => element.GetString(),
        System.Text.Json.JsonValueKind.Number => element.TryGetInt64(out var number) ? number : element.GetDouble(),
        System.Text.Json.JsonValueKind.True => true,
        System.Text.Json.JsonValueKind.False => false,
        _ => null,
    };

    private static IReadOnlyDictionary<string, object?> AsMap(object? value) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(value);

    private static string[] AsArray(object? value) =>
        Assert.IsAssignableFrom<IEnumerable<object?>>(value).Select(item => Assert.IsType<string>(item)).ToArray();

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly List<AgentHandle> _children = [];
        private readonly List<SubagentActivation> _activations = [];

        private Fixture(Context ctx, AgentHandle parent, ToolRuntime tools,
            SubagentRuntime runtime, CatalogStub catalog, IEffectHandle control, IEffectHandle list)
        {
            Ctx = ctx;
            Parent = parent;
            Tools = tools;
            Runtime = runtime;
            Catalog = catalog;
            Control = control;
            List = list;
        }

        internal Context Ctx { get; }
        internal AgentHandle Parent { get; }
        internal ToolRuntime Tools { get; }
        internal SubagentRuntime Runtime { get; }
        internal CatalogStub Catalog { get; }
        internal IEffectHandle Control { get; }
        internal IEffectHandle List { get; }

        internal static async Task<Fixture> CreateAsync()
        {
            var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
            _ = new SessionProjectionRegistry(ctx);
            _ = new SystemPrompt.SystemPrompt(ctx, new());
            var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
            var runtime = new SubagentRuntime(ctx);
            var catalog = new CatalogStub();
            _ = ctx.Provide(SubagentCatalogQuery.ServiceName, catalog);
            var control = SubagentControlTools.Install(ctx);
            var list = SubagentListAgents.Install(ctx);
            var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
            return new Fixture(ctx, parent, tools, runtime, catalog, control, list);
        }

        internal async Task<AgentHandle> CreateChildAsync(string id, IAgent? parent)
        {
            var options = SubagentWaiterTests.NewOptions(id, parent);
            if (parent is null)
            {
                var handle = await Ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(Ctx, options);
                _children.Add(handle);
                return handle;
            }
            var activation = await Runtime.StartLocalAsync(Ctx, parent,
                options with
                {
                    ContinuationDescriptor = new(
                        Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: id),
                },
                SubagentWaiterTests.ParkedMessage("initial-" + id));
            _activations.Add(activation);
            return activation.Handle;
        }

        internal Task<ToolExecutionResult> CallAsync(string name, string json, object? agent, AbortSignal? signal = null)
        {
            var arguments = AsMap(Parse(System.Text.Json.JsonDocument.Parse(json).RootElement));
            return Tools.ExecuteAsync(new(
                new ToolCallId("call-" + Guid.NewGuid().ToString("N")),
                name,
                arguments,
                signal ?? new AbortController().Signal,
                Agent: agent));
        }

        public async ValueTask DisposeAsync()
        {
            await Control.DisposeAsync();
            await List.DisposeAsync();
            foreach (var activation in _activations.AsEnumerable().Reverse()) await activation.DisposeAsync();
            foreach (var child in _children) await child.Dispose();
            await Parent.Dispose();
            await Ctx.Fiber.DisposeAsync();
        }
    }

    private sealed class CatalogStub : ISubagentCatalogQuery
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal IReadOnlyList<SubagentCatalogEntry> Children { get; set; } = [];
        internal IReadOnlyList<SubagentDescendantEntry> Descendants { get; set; } = [];
        internal bool BlockDescendants { get; set; }
        internal Task DescendantsEntered => _entered.Task;
        internal CancellationToken LastCancellationToken { get; private set; }

        public Task<IReadOnlyList<SubagentCatalogEntry>> ListChildrenAsync(
            SessionId parentId, CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Children);
        }

        public async Task<IReadOnlyList<SubagentDescendantEntry>> ListDescendantsAsync(
            SessionId rootId, CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            if (BlockDescendants)
            {
                _entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Descendants;
        }
    }
}
