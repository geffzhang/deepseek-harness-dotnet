namespace Dsh.Desktop.Host.Tests;

using Dsh.AgentLoop;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

public sealed class DesktopDelegationTests
{
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HostConfigComposesDelegationOnlyInsideSession(bool configured, bool? enabled)
    {
        using var files = FileSystemFixture.Create("desktop-delegation");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, configured ? Config(enabled, "old") : "[]");
        var boot = await DesktopHost.StartAsync(files.Root, path);
        var ctx = boot.Context;
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var handle = await agents.CreateAsync(ctx, new() { SessionId = new("owner") });
            var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
            Assert.DoesNotContain(tools.Schemas(handle.Agent), s => s.Name == "subagent");
            Assert.Equal(enabled == true, tools.Schemas(handle.Agent).Any(s => s.Name == "list_subagent_models"));
            var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;
            await using (runtime.RegisterProvider(new Backend()))
            {
                Assert.Equal(configured, tools.Schemas(handle.Agent).Any(s => s.Name == "subagent"));
                Assert.DoesNotContain(tools.Schemas(), s => s.Name is "subagent" or "list_subagent_models");
            }
            Assert.DoesNotContain(tools.Schemas(handle.Agent), s => s.Name == "subagent");
            await handle.Dispose();
        }
        finally { await ctx.Fiber.DisposeAsync(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("old")]
    public async Task RestartUsesRecordedAuthorityInsteadOfNewHostRoutes(string? original)
    {
        using var files = FileSystemFixture.Create("desktop-delegation-resume");
        var path = files.PathOf("config.json");
        var options = new DesktopHostOptions { PersistenceRoot = files.PathOf("sessions") };
        var id = new SessionId("resume-me");
        await File.WriteAllTextAsync(path, Config(original != null, "old"));
        var first = await DesktopHost.StartAsync(files.Root, path, options);
        try
        {
            var handle = await first.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(first.Context, new() { SessionId = id });
            handle.Agent.Session.Append(new UnknownSessionEvent(AgentPresetProjectionUnit.EventType,
                new Dictionary<string, object?> { ["agentPreset"] = "coding" }));
            await handle.Dispose();
        }
        finally { await first.Context.Fiber.DisposeAsync(); }

        await File.WriteAllTextAsync(path, Config(true, "new", "old"));
        var next = await DesktopHost.StartAsync(files.Root, path, options);
        try
        {
            var ctx = next.Context;
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var restored = await agents.ResumeAsync(ctx, new() { ResumeSessionId = id });
            var fresh = await agents.CreateAsync(ctx, new() { SessionId = new("fresh") });
            var projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!;
            Assert.True(projections.TryGetState(restored.Agent.Session, "subagentModelSelectionPolicy", out var prior));
            Assert.Equal(original, prior?[0]?["model"]?.GetValue<string>());
            Assert.Equal(original == null ? 0 : 1, prior?.AsArray().Count ?? 0);
            Assert.True(projections.TryGetState(fresh.Agent.Session, "subagentModelSelectionPolicy", out var current));
            Assert.Equal("new", current?[0]?["model"]?.GetValue<string>());
            Assert.Equal(original != null, ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!.Schemas(restored.Agent)
                .Any(s => s.Name == "list_subagent_models"));
            await fresh.Dispose();
            await restored.Dispose();
        }
        finally { await next.Context.Fiber.DisposeAsync(); }
    }

    private static string Config(bool? enabled, params string[] models)
    {
        var config = new Dictionary<string, object> { ["provider"] = "backend" };
        if (enabled.HasValue)
            config["modelSelection"] = new { enabled, allowedModels = models.Select(model => new { provider = "p", model }) };
        return System.Text.Json.JsonSerializer.Serialize(new[] { new { id = "delegation", name = "desktop-subagent", config } });
    }

    private sealed class Backend : ISubagentProvider
    {
        public string Name => "backend";
        public bool InheritsParentContext => false;
        public SubagentCapabilities Capabilities => new(SupportsAgentOptions: true);
        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request) => throw new NotSupportedException();
    }
}
