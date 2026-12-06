namespace Dsh.Desktop.Host.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.SystemPrompt;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

public sealed class DesktopPresetResumeTests
{
    [Theory]
    [InlineData("independent", "reviewing")]
    [InlineData("same", "coding")]
    [InlineData("late", "parent")]
    [InlineData("header", "parent")]
    [InlineData("inherited", "parent")]
    [InlineData("unknown", null)]
    [InlineData("throwing", null)]
    public async Task ColdHistoryDeterminesModelVisiblePreset(string history, string? expected)
    {
        using var fixture = FileSystemFixture.Create("preset-host");
        var adapter = new CaptureAdapter();
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"), new()
        {
            PersistenceRoot = fixture.PathOf("sessions"),
            LlmAdapters = [new("mock", adapter)],
        });
        var ctx = boot.Context;
        try
        {
            var presets = Assert.IsType<AgentPresetComposition>(ctx.Get<object>("agentPresets"));
            var parentMounts = 0;
            var retireParent = presets.Register("parent", scope =>
            {
                parentMounts++;
                Configure(scope, "parent");
            }, ctx);
            foreach (var name in new[] { "coding", "reviewing", "throwing" })
                presets.Register(name, scope => Configure(scope, name), ctx);
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var parentId = new SessionId("owner");
            AgentSetup mountParent = async (scope, _) => { await presets.ComposeAsync(scope, "parent"); return null; };
            var parent = await agents.CreateAsync(ctx, new()
            {
                SessionId = parentId,
                Setup = history == "same"
                    ? async (scope, _) => { await presets.ComposeAsync(scope, "coding"); return null; }
                    : mountParent,
            });
            var child = new SessionId("child");
            var persistence = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            var inherited = history == "inherited";
            var handle = await persistence.CreateAsync(new SessionHeader
            {
                Id = child, CreatedAt = 1, ParentSession = parent.Agent.Id, IsSeeded = inherited,
                AgentPreset = "coding", Cwd = fixture.Root,
            }, new(inherited ? 2 : 0));
            var events = new List<SessionEvent>();
            void Append(string type, Dictionary<string, object?> data) =>
                events.Add(new UnknownSessionEvent(type, data) { Seq = new(events.Count), Time = 1 });
            void Select(string id) => Append("agent-preset/selected", new() { ["agentPreset"] = id });
            if (history is not ("late" or "header")) Select("coding");
            if (inherited) events.Add(new SessionEndSeedEvent(Inherited: true) { Seq = new(events.Count), Time = 1 });
            Append(SubagentDescriptors.EventType, new()
            {
                ["version"] = 3, ["mode"] = "continuable", ["label"] = "work", ["provider"] = "unloaded",
                ["agentProvider"] = "mock", ["agentModel"] = "mock", ["persona"] = "descriptor-persona",
                ["toolFilter"] = new Dictionary<string, object?> { ["deny"] = new[] { "read" } },
            });
            if (history is "independent" or "late") Select("reviewing");
            if (history is "unknown" or "throwing") Select(history);
            await handle.AppendAsync(events);
            await handle.CloseAsync();
            if (history == "same")
            {
                parent.Agent.Session.Append(new UnknownSessionEvent(AgentPresetProjectionUnit.EventType,
                    new Dictionary<string, object?> { ["agentPreset"] = "parent" }));
                await parent.Dispose();
                parent = await agents.ResumeAsync(ctx, new() { ResumeSessionId = parentId, Setup = mountParent });
            }
            retireParent();

            var runtime = ctx.Get<ISubagentMessagingRuntime>(SubagentRuntime.MessagingServiceName)!;
            ctx.On(AgentEventNames.Error, args =>
            {
                if (args[0] is AgentErrorPayload error) adapter.Request.TrySetException(error.Error);
                return null;
            });
            var sending = runtime.SendMessageAsync(parent.Agent, child, [new TextBlock("continue")]);
            if (expected is null)
            {
                var error = await Assert.ThrowsAsync<SubagentError>(() => sending);
                Assert.Equal("NOT_RESUMABLE", error.Code);
                Assert.Contains(history, error.InnerException!.ToString(), StringComparison.Ordinal);
                Assert.False(adapter.Request.Task.IsCompleted);
                Assert.Null(agents.Get(child));
            }
            else
            {
                await sending;
                var request = await adapter.Request.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal([expected + "_only"], request.Tools!.Select(t => t.Name).ToArray());
                var system = string.Join("\n", request.Messages.OfType<SystemMessage>()
                    .SelectMany(m => m.Content).OfType<TextBlock>().Select(t => t.Text));
                Assert.Contains("preset:" + expected, system, StringComparison.Ordinal);
                Assert.Contains("descriptor-persona", system, StringComparison.Ordinal);
                if (expected != "parent") Assert.DoesNotContain("preset:parent", system, StringComparison.Ordinal);
            }
            Assert.Equal(["parent_only", "read"], ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!
                .Schemas(parent.Agent).Select(t => t.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(1, parentMounts);
            await ctx.Get<ISubagentWaiter>(SubagentWaiter.ServiceName)!.WaitForChildrenAsync(parent.Agent)
                .WaitAsync(TimeSpan.FromSeconds(10));
            await parent.Dispose();
            var stored = await persistence.OpenAsync(child, SessionAccess.Read);
            try
            {
                var actual = (await stored.ReadAsync()).Events;
                Assert.Equal(events.Count(e => e.Type == "agent-preset/selected"), actual.Count(e => e.Type == "agent-preset/selected"));
                Assert.Single(actual, e => e.Type == SubagentDescriptors.EventType);
                if (expected is null) Assert.All(actual.Skip(events.Count), e => Assert.IsType<SessionEndSeedEvent>(e));
            }
            finally { await stored.CloseAsync(); }
        }
        finally
        {
            await boot.Context.Fiber.DisposeAsync();
        }
    }

    private static void Configure(Context scope, string name)
    {
    var tools = scope.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
    var tool = name + "_only";
    tools.Register(DefineTool.Create(new DefineToolOptions
    {
        Name = tool, Description = tool, Parameters = new Dictionary<string, object?>(),
        Output = new(new Dictionary<string, object?> { ["type"] = "string" }, (_, _) => []),
        Execute = (_, _) => Task.FromResult<object?>(null),
    }), scope);
    tools.Restrict(new(Deny: ["edit", "working_directory", "write"]), scope);
    scope.Get<SystemPrompt>(SystemPrompt.ServiceName)!.Section(new() { Name = "marker", Order = 0, Text = "preset:" + name }, scope);
    if (name == "throwing") throw new InvalidOperationException("throwing fixture failed after mounting a tool");
    }

    private sealed class CaptureAdapter : LlmAdapter
    {
    internal TaskCompletionSource<GenerateOptions> Request { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
    {
        Request.TrySetResult(options);
        await Task.Yield();
        yield return new TextDeltaChunk(0, "ok");
        yield return new FinishChunk(StopFinish.Instance);
    }
    }
}
