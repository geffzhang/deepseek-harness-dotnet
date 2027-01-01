namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.Tools;

/// <summary>判据用的活代理替身：只实现 <see cref="AgentPresetComposition.SelectAsync"/> 真正读到的那几格。</summary>
/// <remarks>
/// <b>会话由存储创建（投影要经 <c>session/event</c> 驱动），作用域用代理自己当键另挂。</b>
/// 分离会话没有发布接缝（§638）；<c>ScopeGraph.ParentOf(agent)</c> 以代理对象作键读父链，
/// 所以替身的作用域必须以代理本体为键铸造。
/// </remarks>
internal sealed class PresetSelectAgent(SessionId id, Session session) : IAgent
{
    /// <inheritdoc />
    public SessionId Id { get; } = id;

    /// <inheritdoc />
    public AgentOptions Options { get; init; } = new();

    /// <inheritdoc />
    public Session Session { get; } = session;

    /// <inheritdoc />
    public IInbox Inbox => throw new NotSupportedException("the preset select seam never reads the inbox");

    /// <inheritdoc />
    public AgentStatus Status => AgentStatus.Idle;

    /// <inheritdoc />
    public Context Ctx { get; private set; } = null!;

    /// <summary>给替身挂一个以它自己为键的代理作用域。</summary>
    public void AttachScope(Context host) => Ctx = Scope.Scope.Mint(host, this).Ctx;

    /// <inheritdoc />
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
        throw new NotSupportedException("the preset select seam never cancels an agent");

    /// <inheritdoc />
    public Task WhenIdleAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) => task(CancellationToken.None);

    /// <inheritdoc />
    public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
        throw new NotSupportedException("the preset select seam never sends to a queue bound");

    /// <inheritdoc />
    public void Followup(UserMessage message) =>
        throw new NotSupportedException("the preset select seam never queues a followup turn");

    /// <inheritdoc />
    public void Steer(UserMessage message) =>
        throw new NotSupportedException("the preset select seam never steers");

    /// <inheritdoc />
    public void Inject(UserMessage message) =>
        throw new NotSupportedException("the preset select seam never injects");
}

/// <summary>
/// <c>select</c> 切换语义的判据夹具：真会话存储 ＋ 真投影注册表（agentPreset＋turnBoundary 两单元）
/// ＋ 真预设组合服务；代理替身挂在以自身为键的作用域上。
/// </summary>
internal sealed class PresetSelectFixture : IAsyncDisposable
{
    private PresetSelectFixture(
        Context ctx,
        AgentPresetComposition presets,
        Action unregisterStandard,
        Action unregisterMinimal,
        PresetSelectAgent agent)
    {
        Ctx = ctx;
        Presets = presets;
        UnregisterStandard = unregisterStandard;
        UnregisterMinimal = unregisterMinimal;
        Agent = agent;
    }

    internal Context Ctx { get; }

    internal AgentPresetComposition Presets { get; }

    internal PresetSelectAgent Agent { get; }

    internal Session Session => Agent.Session;

    internal Action UnregisterStandard { get; }

    internal Action UnregisterMinimal { get; private set; }

    internal SessionStore Store => Ctx.Get<SessionStore>(SessionStore.ServiceName)!;

    internal static async Task<PresetSelectFixture> StartAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!;
        projections.Register(AgentPresetProjectionUnit.Instance, ctx);
        projections.Register(TurnBoundaryProjectionUnit.Instance, ctx);

        var presets = new AgentPresetComposition(ctx);
        var unregisterStandard = presets.Register("standard", "standard persona", _ => { }, ctx);
        var unregisterMinimal = presets.Register("minimal", "minimal persona", _ => { }, ctx);

        var store = ctx.Get<SessionStore>(SessionStore.ServiceName)!;
        var id = new SessionId("preset-select-test");
        var agent = new PresetSelectAgent(id, store.Create(ctx, id));
        agent.AttachScope(ctx);
        return new PresetSelectFixture(ctx, presets, unregisterStandard, unregisterMinimal, agent);
    }

    /// <summary>读 <c>agentPreset</c> 投影状态（上游 <c>sessionProjections.stateOf(session, 'agentPreset')</c>）。</summary>
    internal string? RecordedPreset()
    {
        var projections = Ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!;
        if (!projections.TryGetState(Session, AgentPresetProjectionUnit.ProjectionKey, out var state)
            || state is not System.Text.Json.Nodes.JsonValue value
            || !value.TryGetValue<string>(out var preset))
        {
            return null;
        }

        return preset;
    }

    /// <summary>日志里 <c>agent-preset/selected</c> 的条数。</summary>
    internal int PresetEventCount() => Session.SnapshotEvents()
        .Count(e => string.Equals(e.Type, AgentPresetProjectionUnit.EventType, StringComparison.Ordinal));

    /// <summary>撤销 minimal 的注册并按同一身份重新登记（上游 <c>replaced.dispose() ＋ declare</c>）。</summary>
    internal void ReplaceMinimal()
    {
        UnregisterMinimal();
        UnregisterMinimal = Presets.Register("minimal", "minimal persona", _ => { }, Ctx);
    }

    public async ValueTask DisposeAsync()
    {
        await Ctx.Fiber.DisposeAsync();
    }
}

/// <summary>
/// 预设选择（<c>select</c>／<c>recompose</c>）判据。上游对应
/// <c>packages/preset/agent-preset-registry/tests/registry.spec.ts</c> 的切换六条与
/// 「换绑保子」一条；声明面清单与默认预设见 <see cref="AgentPresetRosterTests"/>，
/// Loader 行树、挂载审计与 YAML 文档面留作边界。
/// </summary>
public sealed class AgentPresetSelectTests
{
    [Fact]
    public async Task T3306LogsSelectionAndRejectsPresetChangesAfterTheFirstTurn()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();

        Assert.Equal("minimal", await fixture.Presets.SelectAsync(fixture.Agent, "minimal"));
        Assert.Equal("minimal", fixture.RecordedPreset());

        fixture.Session.Append(new TurnStartEvent(1));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Presets.SelectAsync(fixture.Agent, "standard"));
        Assert.Equal("This session has already started", error.Message);
    }

    [Fact]
    public async Task T3307SerializesCompetingSelectionsAndRecoversAfterAFailedSelection()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();

        var rejected = fixture.Presets.SelectAsync(fixture.Agent, "absent");
        var minimal = fixture.Presets.SelectAsync(fixture.Agent, "minimal");
        var standard = fixture.Presets.SelectAsync(fixture.Agent, "standard");

        Exception? failure = null;
        try
        {
            await rejected;
        }
        catch (Exception error)
        {
            failure = error;
        }

        Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains("Unknown agent preset: absent", failure!.Message, StringComparison.Ordinal);
        Assert.Equal("minimal", await minimal);
        Assert.Equal("standard", await standard);

        // 三次按提交顺序结算：absent 拒绝后 minimal、standard 照常落账，最后一份赢。
        Assert.Equal("standard", fixture.RecordedPreset());
        Assert.Equal(2, fixture.PresetEventCount());
    }

    [Fact]
    public async Task T3308KeepsASessionAlreadyRunningTheCurrentRevisionWithoutLogging()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        Assert.Equal("minimal", await fixture.Presets.SelectAsync(fixture.Agent, "minimal"));

        var notified = 0;
        fixture.Ctx.On(ToolEvents.Change, _ => { notified++; return null; });

        Assert.Equal("minimal", await fixture.Presets.SelectAsync(fixture.Agent, "minimal"));

        Assert.Equal(1, fixture.PresetEventCount());
        Assert.Equal(0, notified);
    }

    [Fact]
    public async Task T3309LogsTheDefaultPresetAComposingSessionRunsWithoutARecordedPreset()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        Assert.Null(fixture.RecordedPreset());

        Assert.Equal("standard", await fixture.Presets.SelectAsync(fixture.Agent, "standard"));

        Assert.Equal("standard", fixture.RecordedPreset());
    }

    [Fact]
    public async Task T3310RecomposesAndLogsARepeatedSelectionOnceTheDefinitionWasReplaced()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        Assert.Equal("minimal", await fixture.Presets.SelectAsync(fixture.Agent, "minimal"));
        fixture.ReplaceMinimal();

        var notified = 0;
        fixture.Ctx.On(ToolEvents.Change, _ => { notified++; return null; });

        Assert.Equal("minimal", await fixture.Presets.SelectAsync(fixture.Agent, "minimal"));

        Assert.Equal(2, fixture.PresetEventCount());
        Assert.True(notified > 0);
    }

    [Fact]
    public async Task T3311DoesNotLoseTheDurableSelectionWhenAToolsObserverRejectsNotification()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        fixture.Ctx.On(ToolEvents.Change, _ => throw new Exception("observer refused"));

        Assert.Equal("minimal", await fixture.Presets.SelectAsync(fixture.Agent, "minimal"));

        Assert.Equal("minimal", fixture.RecordedPreset());
        Assert.Equal(1, fixture.PresetEventCount());
    }

    [Fact]
    public async Task T3312RebindsABlankScopeAndPreservesAChildInheritingItsFormerRevision()
    {
        await using var fixture = await PresetSelectFixture.StartAsync();
        await fixture.Presets.ComposeAsync(fixture.Agent.Ctx, "standard");
        await fixture.Presets.ComposeAsync(fixture.Agent.Ctx, "standard");

        var child = new PresetSelectAgent(
            new SessionId("preset-select-child"),
            fixture.Store.Create(fixture.Ctx, new SessionId("preset-select-child")));
        child.AttachScope(fixture.Ctx);
        fixture.Presets.ComposeFrom(child.Ctx, fixture.Agent);

        Assert.Equal("standard", fixture.Presets.ComposedPreset(fixture.Agent));
        Assert.Equal("standard", fixture.Presets.ComposedPreset(child));

        Assert.Equal("minimal", await fixture.Presets.SelectAsync(fixture.Agent, "minimal"));

        Assert.Equal("minimal", fixture.Presets.ComposedPreset(fixture.Agent));
        Assert.Equal("standard", fixture.Presets.ComposedPreset(child));
    }
}
