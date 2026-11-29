namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

using SessionEntity = Dsh.Session.Session;

/// <summary>
/// `N016` 最后一条通知桥：`subagent/end` → `subagent.finished`。
/// </summary>
public sealed class SdkSubagentFinishedBridgeTests
{
    [Fact]
    public void T2424OnlyLocalChildrenWithAKnownParentEmitTheFinishedNotification()
    {
        var ctx = new Context();
        var registry = new AgentRegistry(ctx);
        var parentCtx = ctx.Extend();
        var parent = new ParentAgent("main", parentCtx);
        registry.Register(parent, parentCtx);
        var sink = new RecordingSink();

        using var handle = SdkServer.MountSubagentFinishedBridge(ctx, sink);
        var child = new SessionId("child-1");

        // Dispatching 只在 Waterfall 期间有值（C388）：父代理由这次分发的上下文带进来。
        ctx.Events.Waterfall(parentCtx, SdkSubagentFinishedBridge.EventName,
            [new SubagentEndInfo(
                "inproc", child, Local: true, StopReason: "completed",
                LastAssistantMessage: [new TextBlock("done")])],
            () => null);

        var notice = Assert.Single(sink.Notifications);
        Assert.Equal("subagent.finished", notice.Method);
        var payload = notice.Parameters;
        Assert.Equal("inproc", (string?)payload["provider"]);
        Assert.Equal("child-1", (string?)payload["agentId"]);
        Assert.Equal("main", (string?)payload["parentSessionId"]);
        Assert.Equal("child-1", (string?)payload["childSessionId"]);
        Assert.Equal("ok", (string?)payload["status"]);
        Assert.Equal("completed", (string?)payload["stopReason"]);
        Assert.Contains("done", payload["lastAssistantMessage"]!.ToJsonString(), StringComparison.Ordinal);

        // 非进程内孩子与没有分发父上下文的结束事件都不发通知。
        ctx.Events.Waterfall(parentCtx, SdkSubagentFinishedBridge.EventName,
            [new SubagentEndInfo("remote", child, Local: false, StopReason: "completed")], () => null);
        ctx.Events.Waterfall(null, SdkSubagentFinishedBridge.EventName,
            [new SubagentEndInfo("inproc", child, Local: true, StopReason: "completed")], () => null);
        Assert.Single(sink.Notifications);
    }

    [Fact]
    public void T2425MaxTokensStatusFollowsTheDeploymentOption()
    {
        var ctx = new Context();
        var parentCtx = ctx.Extend();
        new AgentRegistry(ctx).Register(new ParentAgent("main", parentCtx), parentCtx);
        var sink = new RecordingSink();
        using var handle = SdkServer.MountSubagentFinishedBridge(ctx, sink, maxTokensAsSuccess: true);

        ctx.Events.Waterfall(parentCtx, SdkSubagentFinishedBridge.EventName,
            [new SubagentEndInfo("inproc", new SessionId("c"), Local: true, StopReason: "max-tokens")],
            () => null);

        Assert.Equal("ok", (string?)Assert.Single(sink.Notifications).Parameters["status"]);
    }

    private sealed class RecordingSink : ISdkNotificationSink
    {
        public List<(string Method, JsonObject Parameters)> Notifications { get; } = [];

        public void Notify(string method, JsonObject parameters) => Notifications.Add((method, parameters));
    }

    private sealed class ParentAgent(string id, Context context) : IAgent
    {
        public SessionId Id { get; } = new(id);
        public AgentOptions Options => throw new NotSupportedException();
        public SessionEntity Session { get; } = SessionEntity.Create(new SessionId(id));
        public IInbox Inbox => throw new NotSupportedException();
        public AgentStatus Status => AgentStatus.Idle;
        public Context Ctx { get; } = context;
        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) => throw new NotSupportedException();
        public Task WhenIdleAsync() => Task.CompletedTask;
        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) => throw new NotSupportedException();
        public void Send(UserMessage message, InboxTarget target, bool wakeup) => throw new NotSupportedException();
        public void Followup(UserMessage message) => throw new NotSupportedException();
        public void Steer(UserMessage message) => throw new NotSupportedException();
        public void Inject(UserMessage message) => throw new NotSupportedException();
    }
}
