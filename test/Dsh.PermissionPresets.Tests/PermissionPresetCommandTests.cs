namespace Dsh.PermissionPresets.Tests;

using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Approval;
using Dsh.Commands;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;

/// <summary>判据用的活代理替身（同 <c>/goal</c> 判据的 <c>CommandTestAgent</c>，多记下注入消息）。</summary>
/// <remarks>
/// <b>会话必须由存储创建并交给它。</b> 权限预设服务要经会话投影读旋钮、经 <c>session/event</c>
/// 驱动折叠；分离会话没有发布接缝（§638），投影根本不会跟着事件走。
/// <see cref="Inject"/> 是**记下来的**：<c>/permission</c> 切换审批策略时要给代理排一条
/// 「策略已变更」的通知，那是本片唯一能观察它的地方。没实现的成员一律抛。
/// </remarks>
internal sealed class PermissionCommandAgent(SessionId id, Session session, Context ctx) : IAgent
{
    private readonly List<UserMessage> _injected = [];

    /// <inheritdoc />
    public SessionId Id { get; } = id;

    /// <inheritdoc />
    public AgentOptions Options { get; init; } = new();

    /// <inheritdoc />
    public Session Session { get; } = session;

    /// <inheritdoc />
    public IInbox Inbox => throw new NotSupportedException("the permission command never reads the inbox");

    /// <inheritdoc />
    public AgentStatus Status => AgentStatus.Idle;

    /// <inheritdoc />
    public Context Ctx { get; } = ctx;

    /// <summary>被 <see cref="Inject"/> 排进下一步的消息，按调用顺序。</summary>
    public IReadOnlyList<UserMessage> Injected => _injected;

    /// <inheritdoc />
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
        throw new NotSupportedException("the permission command never cancels an agent");

    /// <inheritdoc />
    public Task WhenIdleAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) => task(CancellationToken.None);

    /// <inheritdoc />
    public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
        throw new NotSupportedException("the permission command injects, it never sends to a queue bound");

    /// <inheritdoc />
    public void Followup(UserMessage message) =>
        throw new NotSupportedException("the permission command injects, it never queues a followup turn");

    /// <inheritdoc />
    public void Steer(UserMessage message) =>
        throw new NotSupportedException("the permission command injects, it never steers");

    /// <inheritdoc />
    public void Inject(UserMessage message) => _injected.Add(message);
}

/// <summary>
/// <c>/permission</c> 的判据夹具：真命令注册表 ＋ 真权限预设服务 ＋ 真会话存储 ＋ 活代理注册表。
/// </summary>
/// <remarks>
/// <b>命令走注册表边界，不是直接调 <see cref="PermissionPresetService.Set(Session, string, IAgent)"/>。</b>
/// 上游 <c>ctx.commands.execute(...)</c> 验的就是"注册 → 解析 → <c>command/run</c> → 处理器 → <c>command/done</c>"
/// 这一条链；直接调服务会绕过它。作用域键传代理（上游 <c>commands.execute(agent, …)</c>）。
/// </remarks>
internal sealed class PermissionCommandHarness
{
    private PermissionCommandHarness(
        Context ctx,
        PermissionPresetService service,
        AgentRegistry agents,
        CommandRegistry registry,
        PermissionCommandAgent agent,
        IEffectHandle registration)
    {
        Ctx = ctx;
        Service = service;
        Agents = agents;
        Registry = registry;
        Agent = agent;
        Registration = registration;
    }

    public Context Ctx { get; }

    public PermissionPresetService Service { get; }

    public AgentRegistry Agents { get; }

    public CommandRegistry Registry { get; }

    public PermissionCommandAgent Agent { get; }

    /// <summary>这次 <c>/permission</c> 注册的撤销句柄（上游 <c>plugin.dispose()</c> 的对应物）。</summary>
    public IEffectHandle Registration { get; }

    public Session Session => Agent.Session;

    public SessionStore Store => Harness.Store(Ctx);

    /// <summary>装载会话/投影/沙箱/审批/权限预设，再挂代理注册表、注册 <c>/permission</c> 并挂活代理。</summary>
    public static async Task<PermissionCommandHarness> StartAsync()
    {
        var ctx = await Harness.MountedAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var service = Harness.Service(ctx);
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("agent registry is not registered");

        var registry = new CommandRegistry();
        var registration = PermissionPresetCommand.Register(registry, ctx, service, agents);

        var id = new SessionId("permission-command-test");
        var session = Harness.Store(ctx).Create(ctx, id);
        var agent = new PermissionCommandAgent(id, session, ctx);
        await agents.Register(agent).Settled;

        return new PermissionCommandHarness(ctx, service, agents, registry, agent, registration);
    }

    /// <summary>像一个 UI 适配器那样通过注册表执行 <c>/permission</c>。</summary>
    /// <param name="suffix">命令名之后的原文（含分隔空白）。</param>
    /// <returns>注册表执行结果。</returns>
    /// <exception cref="InvalidOperationException">命令没注册（解析不到处理器）。</exception>
    public async Task<CommandExecution> ExecuteAsync(string suffix = "")
    {
        var execution = await Registry
            .ExecuteAsync(Agent, Session, $"/permission{suffix}")
            .ConfigureAwait(false);

        return execution ?? throw new InvalidOperationException("permission command was not registered");
    }
}

/// <summary>
/// <c>/permission</c> 命令。上游对应 <c>projection.spec.ts</c> 的 <c>describe('/permission command')</c>
/// （4 个 <c>it</c>）与设置页一条之外的形态差判据（无活代理时切换的入口校验）。
/// </summary>
public sealed class PermissionPresetCommandTests
{
    [Fact]
    public async Task T3300ListsAndSwitchesAContributedCurrentSessionPreset()
    {
        var harness = await PermissionCommandHarness.StartAsync();
        var admitted = 0;
        var auto = harness.Service.RegisterAuto(() => admitted++);
        try
        {
            var listed = await harness.ExecuteAsync();
            Assert.True(listed.Result.IsSuccess);
            Assert.Equal(
                "current preset workspace-write (available: workspace-write, danger-full-access, auto)",
                listed.Result.Text);

            var switched = await harness.ExecuteAsync(" auto");
            Assert.True(switched.Result.IsSuccess);
            Assert.Equal("preset auto", switched.Result.Text);
            Assert.Equal("auto", harness.Service.Current(harness.Session));
            Assert.Equal(1, admitted);
        }
        finally
        {
            auto.Dispose();
        }
    }

    [Fact]
    public async Task T3301SwitchesThroughPermissionSetAndLogsTheLifecyclePair()
    {
        var harness = await PermissionCommandHarness.StartAsync();

        var execution = await harness.ExecuteAsync(" danger-full-access");

        Assert.True(execution.Result.IsSuccess);
        Assert.Equal("preset danger-full-access", execution.Result.Text);
        Assert.Equal("danger-full-access", harness.Service.Current(harness.Session));

        var message = Assert.Single(harness.Agent.Injected);
        Assert.Equal(
            "The approval policy changed from \"ask\" to \"never\" (changed by the user).",
            Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text);

        var run = Assert.Single(
            harness.Session.SnapshotEvents(),
            e => string.Equals(e.Type, CommandRun.EventType, StringComparison.Ordinal));
        var data = Assert.IsType<JsonObject>(JsonNodes.To(Assert.IsType<UnknownSessionEvent>(run).Data));
        Assert.Equal("permission", data["name"]!.GetValue<string>());
        Assert.Equal(" danger-full-access", data["args"]!.GetValue<string>());
    }

    [Fact]
    public async Task T3302ReportsTheCurrentPresetAndTheTableOnBareInvocation()
    {
        var harness = await PermissionCommandHarness.StartAsync();

        var execution = await harness.ExecuteAsync();

        Assert.True(execution.Result.IsSuccess);
        Assert.Equal(
            "current preset workspace-write (available: workspace-write, danger-full-access)",
            execution.Result.Text);
        Assert.Single(
            harness.Session.SnapshotEvents(),
            e => string.Equals(e.Type, PermissionPresetPayloads.PresetEventType, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T3303RejectsAnUnknownPresetWithoutTouchingTheLog()
    {
        var harness = await PermissionCommandHarness.StartAsync();
        var before = NonCommandEvents(harness.Session);

        var execution = await harness.ExecuteAsync(" yolo");

        Assert.False(execution.Result.IsSuccess);
        Assert.Equal(
            "unknown preset \"yolo\" (available: workspace-write, danger-full-access)",
            execution.Result.Text);
        Assert.Equal(before, NonCommandEvents(harness.Session));
    }

    [Fact]
    public async Task T3304SwitchNeedsALiveAgentWhileReportAndRejectDoNot()
    {
        var harness = await PermissionCommandHarness.StartAsync();
        var orphanId = new SessionId("permission-no-live-agent");
        var orphan = harness.Store.Create(harness.Ctx, orphanId);

        var reported = await harness.Registry.ExecuteAsync(harness.Agent, orphan, "/permission");
        Assert.NotNull(reported);
        Assert.True(reported.Result.IsSuccess);
        Assert.Equal(
            "current preset workspace-write (available: workspace-write, danger-full-access)",
            reported.Result.Text);

        var rejected = await harness.Registry.ExecuteAsync(harness.Agent, orphan, "/permission yolo");
        Assert.NotNull(rejected);
        Assert.False(rejected.Result.IsSuccess);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Registry.ExecuteAsync(harness.Agent, orphan, "/permission danger-full-access"));
        Assert.Equal(
            "no live agent for session \"permission-no-live-agent\"; "
            + "the /permission command must be invoked for a live agent's session",
            error.Message);
    }

    [Fact]
    public async Task T3305RegistersOneGlobalCommandWithItsDeclaredMetadataAndDisposesIt()
    {
        var harness = await PermissionCommandHarness.StartAsync();

        var defined = harness.Registry.Find(harness.Agent, PermissionPresetCommand.Name);

        Assert.NotNull(defined);
        Assert.Equal("permission", defined.Name);
        Assert.Equal("Switch the permission preset (sandbox mode + approval policy)", defined.Description);
        Assert.True(defined.RecordInput);
        Assert.False(defined.AcceptsAttachments);

        harness.Registration.Dispose();

        Assert.Null(harness.Registry.Find(harness.Agent, "permission"));
    }

    /// <summary>去掉注册表自己写的 <c>command/run</c>／<c>command/done</c> 之后的日志快照。</summary>
    private static (string Type, long Seq)[] NonCommandEvents(Session session) =>
        [.. session.SnapshotEvents()
            .Where(e => !string.Equals(e.Type, CommandRun.EventType, StringComparison.Ordinal)
                && !string.Equals(e.Type, CommandDone.EventType, StringComparison.Ordinal))
            .Select(e => (e.Type, e.Seq.Value))];
}
