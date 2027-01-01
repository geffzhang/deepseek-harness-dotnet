namespace Dsh.PermissionPresets.Tests;

using System.Text.Json.Nodes;

using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Sandbox.Policy;
using Dsh.Session;

/// <summary>
/// 权限预设服务本体与新建会话默认值。上游对应 <c>permission-presets.spec.ts</c>
/// （460 行 / 32 个 <c>it</c>：折 1、服务 21、新会话默认 10）。
/// </summary>
public sealed class PermissionPresetServiceTests
{
    [Fact]
    public async Task T3262FoldsTheLatestPresetSelectionAndStepsOverUnrelatedEvents()
    {
        var ctx = await Harness.MountedAsync();
        var session = Harness.FreshSession("sess-fold");

        string? PresetOf()
        {
            JsonNode? node = Harness.State(ctx, session)["preset"];
            return node is JsonValue value && value.TryGetValue<string>(out var preset) ? preset : null;
        }

        Assert.Null(PresetOf());
        session.Append(Preset("danger-full-access"));
        session.Append(Preset("workspace-write"));
        Assert.Equal("workspace-write", PresetOf());

        // 折叠跳过无关事件，停在最后一次选择上。
        session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));
        Assert.Equal("workspace-write", PresetOf());

        var seeded = Session.Create(new SessionId("sess-fold-seeded"), []);
        Assert.True(Harness.State(ctx, seeded)["seeded"]!.GetValue<bool>());
    }

    [Fact]
    public async Task T3263DoesNotActivateWithoutTheRequiredProjectionRegistry()
    {
        var ctx = await Harness.MountedAsync(new MountOptions { Projection = false });
        Assert.Null(ctx.Get<PermissionPresetService>(PermissionPresetService.ServiceName, strict: false));
    }

    [Fact]
    public async Task T3264FailsWhenThePermissionsProjectionKeyIsAbsent()
    {
        var ctx = await Harness.MountedAsync(new MountOptions { Permission = false });
        var fiber = await ctx.Plugin(
            PermissionPresetService.Plugin,
            Harness.RawConfig(PermissionPresetConfig.Empty)).AwaitAsync();
        var service = Harness.Service(ctx);

        await fiber.DisposeAsync();

        var error = Assert.Throws<InvalidOperationException>(
            () => service.Current(Harness.FreshSession("missing-permission-projection-key")));
        Assert.Equal("permission: permissions session projection is not registered", error.Message);
    }

    [Fact]
    public async Task T3265AdvertisesThePresetTableInDeclarationOrderAndResolvesBundles()
    {
        var service = Harness.Service(await Harness.MountedAsync());

        Assert.Equal(["workspace-write", "danger-full-access"], service.Names.ToArray());

        var danger = service.Resolve("danger-full-access");
        Assert.Equal(SandboxMode.DangerFullAccess, danger.Sandbox);
        Assert.Equal(ApprovalPolicy.Never, danger.Approval);

        var error = Assert.Throws<InvalidOperationException>(() => service.Resolve("plan"));
        Assert.Contains("unknown preset \"plan\"", error.Message);
    }

    [Fact]
    public async Task T3266PublishesAnEffectScopedCurrentSessionPresetAndRemovesItOnUnload()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var handle = service.RegisterAuto(static () => { });

        Assert.Equal(["workspace-write", "danger-full-access", "auto"], service.Names.ToArray());
        var auto = service.Resolve("auto");
        Assert.Equal(SandboxMode.DangerFullAccess, auto.Sandbox);
        Assert.Equal(ApprovalPolicy.Ask, auto.Approval);
        var option = service.OptionOf("auto");
        Assert.Equal("auto", option.Value);
        Assert.Equal("auto", option.Name);
        Assert.Null(option.Description);

        handle.Dispose();

        Assert.Equal(["workspace-write", "danger-full-access"], service.Names.ToArray());
        var error = Assert.Throws<InvalidOperationException>(() => service.Resolve("auto"));
        Assert.Contains("unknown preset \"auto\"", error.Message);
    }

    [Fact]
    public async Task T3267RejectsADuplicateAutoIntegration()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var handle = service.RegisterAuto(static () => { });

        var error = Assert.Throws<InvalidOperationException>(() => service.RegisterAuto(static () => { }));
        Assert.Contains("already registered", error.Message);

        handle.Dispose();
    }

    [Fact]
    public async Task T3268RunsAutoAdmissionBeforeAnyWriteIncludingANoOpSelection()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var admissions = 0;
        var handle = service.RegisterAuto(() => admissions += 1);
        var session = Harness.FreshSession("sess-auto-admit");

        service.Set(session, "auto");
        Assert.Equal(1, admissions);
        Assert.Equal(
            [Harness.PresetEvent("auto"), Harness.ModeEvent(SandboxMode.DangerFullAccess)],
            Harness.Summaries(session));
        Assert.Equal("auto", service.Current(session));

        service.Set(session, "auto");
        Assert.Equal(2, admissions);
        Assert.Equal(2, session.SnapshotEvents().Count);
        handle.Dispose();
    }

    [Fact]
    public async Task T3269LeavesTheSessionUntouchedWhenDynamicAdmissionRejectsASelection()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var handle = service.RegisterAuto(
            static () => throw new InvalidOperationException("auto review is closing"));
        var session = Harness.FreshSession("sess-auto-closed");

        var error = Assert.Throws<InvalidOperationException>(() => service.Set(session, "auto"));
        Assert.Contains("closing", error.Message);
        Assert.Empty(session.SnapshotEvents());
        handle.Dispose();
    }

    [Fact]
    public async Task T3270SwitchesBetweenAutoAndFullAccessThroughIdentityAndApprovalPolicy()
    {
        var config = new PermissionPresetConfig(new Dictionary<string, PermissionPresetSpec>(StringComparer.Ordinal)
        {
            ["read-only"] = new(SandboxMode.ReadOnly, ApprovalPolicy.Ask),
            ["workspace-write"] = new(SandboxMode.WorkspaceWrite, ApprovalPolicy.Ask),
            ["danger-full-access"] = new(SandboxMode.DangerFullAccess, ApprovalPolicy.Never),
        });
        var ctx = await Harness.MountedAsync(new MountOptions { Config = config });
        var service = Harness.Service(ctx);
        var handle = service.RegisterAuto(static () => { });
        var session = Harness.FreshSession("shared-bundle-switch");

        service.Set(session, "auto");
        var baseline = session.SnapshotEvents().Count;

        service.Set(session, "danger-full-access");
        Assert.Equal(
            [Harness.PresetEvent("danger-full-access"), Harness.PolicyEvent(ApprovalPolicy.Never)],
            session.SnapshotEvents().Skip(baseline).Select(Harness.Summarize).ToArray());
        Assert.Equal("danger-full-access", service.Current(session));

        service.Set(session, "auto");
        Assert.Equal(
            [Harness.PresetEvent("auto"), Harness.PolicyEvent(ApprovalPolicy.Ask)],
            session.SnapshotEvents().Skip(baseline + 2).Select(Harness.Summarize).ToArray());
        Assert.Equal("auto", service.Current(session));

        // 写过 Auto 身份的会话也匹配 never（委派子代理钉成 never 时保持 Auto）。
        session.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never));
        Assert.Equal("auto", service.Current(session));
        handle.Dispose();
    }

    [Fact]
    public async Task T3271CurrentDerivesFromTheEffectiveKnobsCompositionDefaultsHitWorkspaceWriteASwitchHitsItsPreset()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var session = Harness.FreshSession("sess-current");

        Assert.Equal("workspace-write", service.Current(session));
        service.Set(session, "danger-full-access");
        Assert.Equal("danger-full-access", service.Current(session));
    }

    [Fact]
    public async Task T3272AKnobStateMatchingNoTableEntryDerivesCustomAsAStateNotAnError()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var session = Harness.FreshSession("sess-custom");

        session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));
        Assert.Equal(PermissionPresetService.CustomPreset, service.Current(session));
        service.Set(session, "danger-full-access");
        Assert.Equal("danger-full-access", service.Current(session));

        var error = Assert.Throws<InvalidOperationException>(() => service.Resolve(PermissionPresetService.CustomPreset));
        Assert.Contains("unknown preset", error.Message);
    }

    [Fact]
    public async Task T3273CompositionDefaultsOutsideTheTableStillDeriveCustomWhenAnExplicitNewSessionDefaultIsConfigured()
    {
        var ctx = await Harness.MountedAsync(new MountOptions
        {
            ApprovalDefault = ApprovalPolicy.Never,
            Config = new PermissionPresetConfig(PermissionPresetConfig.DefaultPresets, () => "workspace-write"),
        });
        var session = Harness.FreshSession("sess-defaults-custom");
        Assert.Equal(PermissionPresetService.CustomPreset, Harness.Service(ctx).Current(session));
    }

    [Fact]
    public async Task T3274TheFoldBreaksBundleTiesAStaleFoldNoLongerMatchingFallsBackToTableOrder()
    {
        var config = new PermissionPresetConfig(new Dictionary<string, PermissionPresetSpec>(StringComparer.Ordinal)
        {
            ["workspace-write"] = new(SandboxMode.WorkspaceWrite, ApprovalPolicy.Ask),
            ["agentish"] = new(SandboxMode.WorkspaceWrite, ApprovalPolicy.Ask),
            ["danger-full-access"] = new(SandboxMode.DangerFullAccess, ApprovalPolicy.Never),
        });
        var ctx = await Harness.MountedAsync(new MountOptions { Config = config });
        var service = Harness.Service(ctx);
        var session = Harness.FreshSession("sess-tie");

        service.Set(session, "agentish");
        Assert.Equal("agentish", service.Current(session));

        session.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never));
        session.Append(new SandboxModeEvent(SandboxMode.DangerFullAccess));
        Assert.Equal("danger-full-access", service.Current(session));
    }

    [Fact]
    public async Task T3275SetWritesThroughOnePresetEventPlusBothKnobEvents()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var session = Harness.FreshSession("sess-set");

        service.Set(session, "danger-full-access");
        Assert.Equal(
            [
                Harness.PresetEvent("danger-full-access"),
                Harness.ModeEvent(SandboxMode.DangerFullAccess),
                Harness.PolicyEvent(ApprovalPolicy.Never),
            ],
            Harness.Summaries(session));
    }

    [Fact]
    public async Task T3276SetToTheCurrentPresetIsANoOpWhenTheKnobsAlreadyMatch()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var session = Harness.FreshSession("sess-noop");

        service.Set(session, "workspace-write");
        Assert.Empty(session.SnapshotEvents());
    }

    [Fact]
    public async Task T3277ReAssertingAPresetFromADriftedCustomStateReRecordsTheChoiceAndRepairsTheKnob()
    {
        var service = Harness.Service(await Harness.MountedAsync());
        var session = Harness.FreshSession("sess-drift");

        service.Set(session, "danger-full-access");
        session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));
        service.Set(session, "danger-full-access");

        Assert.Equal(
            [Harness.PresetEvent("danger-full-access"), Harness.ModeEvent(SandboxMode.DangerFullAccess)],
            session.SnapshotEvents().Skip(4).Select(Harness.Summarize).ToArray());
    }

    [Fact]
    public async Task T3278RejectsCompositionOverANonConfiningExecutorAtLoad()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(Dsh.Session.Projection.SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(
            Dsh.Approval.ApprovalService.Plugin,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["policy"] = "ask" }).AwaitAsync();

        var error = Assert.Throws<InvalidOperationException>(
            () => new PermissionPresetService(ctx, PermissionPresetConfig.Empty));
        Assert.Contains("does not confine", error.Message);
    }

    [Fact]
    public async Task T3279OptionOfPresentsShippedLabelsDescriptionsFallsBackToTheRawKeyAndFixesCustom()
    {
        var ctx = await Harness.MountedAsync();
        var service = Harness.Service(ctx);

        var danger = service.OptionOf("danger-full-access");
        Assert.Equal("danger-full-access", danger.Value);
        Assert.Equal("danger-full-access", danger.Name);
        Assert.Equal("Full file access without approval prompts.", danger.Description);

        var custom = service.OptionOf(PermissionPresetService.CustomPreset);
        Assert.Equal("custom", custom.Value);
        Assert.Equal("Custom", custom.Name);
        Assert.Equal("Current sandbox and approval settings do not match a preset.", custom.Description);

        var bareCtx = await Harness.MountedAsync(new MountOptions
        {
            Config = new PermissionPresetConfig(new Dictionary<string, PermissionPresetSpec>(StringComparer.Ordinal)
            {
                ["plain"] = new(SandboxMode.WorkspaceWrite, ApprovalPolicy.Ask),
            }),
        });
        var plain = Harness.Service(bareCtx).OptionOf("plain");
        Assert.Equal("plain", plain.Value);
        Assert.Equal("plain", plain.Name);
        Assert.Null(plain.Description);

        var error = Assert.Throws<InvalidOperationException>(() => service.OptionOf("plan"));
        Assert.Contains("unknown preset", error.Message);
    }

    [Fact]
    public async Task T3280RejectsATableEntryNamedCustomReservedForTheDerivedState()
    {
        var config = new PermissionPresetConfig(new Dictionary<string, PermissionPresetSpec>(StringComparer.Ordinal)
        {
            ["custom"] = new(SandboxMode.ReadOnly, ApprovalPolicy.Ask),
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Harness.MountedAsync(new MountOptions { Config = config }));
        Assert.Contains("reserved for the derived not-a-preset state", error.Message);
    }

    [Fact]
    public async Task T3281ReservesAutoForAnIntegrationContributionInsteadOfConfiguredDefaults()
    {
        var config = new PermissionPresetConfig(new Dictionary<string, PermissionPresetSpec>(StringComparer.Ordinal)
        {
            ["auto"] = new(SandboxMode.DangerFullAccess, ApprovalPolicy.Never),
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Harness.MountedAsync(new MountOptions { Config = config }));
        Assert.Contains("\"auto\" is reserved", error.Message);
    }

    [Fact]
    public async Task T3282RequiresAnExplicitDefaultWhenCompositionDefaultsMatchNoPreset()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Harness.MountedAsync(new MountOptions { ApprovalDefault = ApprovalPolicy.Never }));
        Assert.Contains("configure defaultPreset explicitly", error.Message);
    }

    [Fact]
    public async Task T3283ReadsASchemaLessApprovalStandInAsTheAskDefault()
    {
        // 本仓的 ApprovalService 没有“无 schema 替身”形态：缺省策略就是 ask（见 §1207 边界）。
        var ctx = await Harness.MountedAsync(new MountOptions { ApprovalDefault = ApprovalPolicy.Ask });
        var service = Harness.Service(ctx);
        var session = Harness.FreshSession("sess-standin");

        service.Set(session, "workspace-write");
        Assert.Empty(session.SnapshotEvents());
        Assert.Equal("workspace-write", service.Current(session));
    }

    [Fact]
    public async Task T3284RejectsPersistedAutoBeforePublicationWhenItsIntegrationIsAbsent()
    {
        var ctx = await Harness.MountedAsync();
        var store = Harness.Store(ctx);
        var source = Harness.FreshSession("auto-source");
        source.Append(Preset("auto"));
        source.Append(new SandboxModeEvent(SandboxMode.DangerFullAccess));
        source.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never));

        var id = new SessionId("auto-without-integration");
        var error = Assert.Throws<InvalidOperationException>(
            () => store.Create(null, id, new CreateSessionOptions { Seed = source.SnapshotEvents() }));

        Assert.Contains("cannot restore preset \"auto\"", error.Message);
        Assert.Null(store.Get(id));
        Assert.Equal("approval/policy", source.SnapshotEvents().Last().Type);
    }

    [Fact]
    public async Task T3285AdmitsPersistedAutoThroughTheLiveIntegrationWithoutRewritingIt()
    {
        var ctx = await Harness.MountedAsync();
        var service = Harness.Service(ctx);
        var admissions = 0;
        var handle = service.RegisterAuto(() => admissions += 1);
        var source = Harness.FreshSession("auto-source-present");
        source.Append(Preset("auto"));
        source.Append(new SandboxModeEvent(SandboxMode.DangerFullAccess));
        source.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never));

        var resumed = Harness.Store(ctx).Create(
            null,
            new SessionId("auto-with-integration"),
            new CreateSessionOptions { Seed = source.SnapshotEvents() });

        Assert.Equal(1, admissions);
        Assert.Equal("auto", service.Current(resumed));
        Assert.Single(resumed.SnapshotEvents(), e => e.Type == PermissionPresetPayloads.PresetEventType);
        handle.Dispose();
    }

    [Fact]
    public async Task T3286PinsTheCurrentSettingIntoEachNewSessionWithoutChangingEarlierSessions()
    {
        var fixture = await Harness.MountedStoreAsync();
        var store = Harness.Store(fixture.Ctx);
        var first = store.Create(null, new SessionId("first"));
        Assert.Equal(
            [
                Harness.PresetEvent("workspace-write"),
                Harness.ModeEvent(SandboxMode.WorkspaceWrite),
                Harness.PolicyEvent(ApprovalPolicy.Ask),
            ],
            Harness.Summaries(first));

        fixture.UpdateDefaultPreset("danger-full-access");
        Assert.Equal("danger-full-access", fixture.Service.DefaultPreset);
        var second = store.Create(null, new SessionId("second"));

        Assert.Equal("workspace-write", fixture.Service.Current(first));
        Assert.Equal("danger-full-access", fixture.Service.Current(second));
        Assert.Equal(
            ["permission/preset", "sandbox/mode", "approval/policy"],
            second.SnapshotEvents().Select(e => e.Type).ToArray());
    }

    [Fact]
    public async Task T3287PreservesASeededLegacySessionInsteadOfApplyingTheLatestUserDefault()
    {
        var fixture = await Harness.MountedStoreAsync();
        fixture.UpdateDefaultPreset("danger-full-access");
        var legacy = Harness.FreshSession("legacy-source");
        legacy.Append(new TurnStartEvent(1));
        legacy.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        var resumed = Harness.Store(fixture.Ctx).Create(
            null,
            new SessionId("legacy-resumed"),
            new CreateSessionOptions { Seed = legacy.SnapshotEvents() });

        Assert.Equal("workspace-write", fixture.Service.Current(resumed));
        var types = resumed.SnapshotEvents().Select(e => e.Type).ToArray();
        Assert.Equal(
            ["permission/preset", "sandbox/mode", "approval/policy"],
            types.Skip(types.Length - 3).ToArray());
    }

    [Fact]
    public async Task T3288PreservesCompositionDefaultsWhenAnEmptyStoredSessionResumes()
    {
        var fixture = await Harness.MountedStoreAsync();
        fixture.UpdateDefaultPreset("danger-full-access");

        var resumed = Harness.Store(fixture.Ctx).Create(
            null,
            new SessionId("empty-resumed"),
            new CreateSessionOptions { Seed = [] });

        Assert.Equal("workspace-write", fixture.Service.Current(resumed));
        Assert.Equal(
            ["session/end-seed", "permission/preset", "sandbox/mode", "approval/policy"],
            resumed.SnapshotEvents().Select(e => e.Type).ToArray());
    }

    [Fact]
    public async Task T3289PinsSessionsThatAlreadyExistWhenTheServiceRemounts()
    {
        var ctx = await Harness.MountedAsync(new MountOptions { Permission = false });
        var existing = Harness.Store(ctx).Create(null, new SessionId("existing-before-permission"));
        Assert.Empty(existing.SnapshotEvents());

        await ctx.Plugin(PermissionPresetService.Plugin, Harness.RawConfig(PermissionPresetConfig.Empty)).AwaitAsync();

        Assert.Equal(
            ["permission/preset", "sandbox/mode", "approval/policy"],
            existing.SnapshotEvents().Select(e => e.Type).ToArray());
        Assert.Equal("workspace-write", Harness.Service(ctx).Current(existing));
    }

    [Fact]
    public async Task T3290PreservesExistingKnobOverridesWhenTheServiceRemountsOverAKnobBearingSession()
    {
        var ctx = await Harness.MountedAsync(new MountOptions { Permission = false });
        var existing = Harness.Store(ctx).Create(null, new SessionId("existing-knobs"));
        existing.Append(new SandboxModeEvent(SandboxMode.ReadOnly));
        existing.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never));

        await ctx.Plugin(PermissionPresetService.Plugin, Harness.RawConfig(PermissionPresetConfig.Empty)).AwaitAsync();

        Assert.Equal(
            ["sandbox/mode", "approval/policy"],
            existing.SnapshotEvents().Select(e => e.Type).ToArray());
        Assert.Equal("custom", Harness.Service(ctx).Current(existing));
    }

    [Fact]
    public async Task T3291FillsOnlyMissingLegacyFactsAndPreservesAnUnmatchedSeededCombination()
    {
        var fixture = await Harness.MountedStoreAsync();
        var store = Harness.Store(fixture.Ctx);

        var partial = Harness.FreshSession("partial-source");
        partial.Append(new SandboxModeEvent(SandboxMode.WorkspaceWrite));
        partial.Append(new ApprovalPolicyEvent(ApprovalPolicy.Ask));
        var resumed = store.Create(
            null,
            new SessionId("partial-resumed"),
            new CreateSessionOptions { Seed = partial.SnapshotEvents() });
        Assert.Equal(Harness.PresetEvent("workspace-write"), Harness.Summarize(resumed.SnapshotEvents().Last()));

        var custom = Harness.FreshSession("custom-source");
        custom.Append(new SandboxModeEvent(SandboxMode.ReadOnly));
        custom.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never));
        var unmatched = store.Create(
            null,
            new SessionId("custom-resumed"),
            new CreateSessionOptions { Seed = custom.SnapshotEvents() });
        Assert.Equal("custom", fixture.Service.Current(unmatched));
        Assert.Equal("session/end-seed", unmatched.SnapshotEvents().Last().Type);
    }

    [Fact]
    public async Task T3292MaterializesAskWhenALegacySeedAndApprovalStandInOmitThePolicy()
    {
        var fixture = await Harness.MountedStoreAsync(ApprovalPolicy.Ask);
        var partial = Harness.FreshSession("approval-fallback-source");
        partial.Append(new SandboxModeEvent(SandboxMode.WorkspaceWrite));

        var resumed = Harness.Store(fixture.Ctx).Create(
            null,
            new SessionId("approval-fallback-resumed"),
            new CreateSessionOptions { Seed = partial.SnapshotEvents() });

        Assert.Equal(Harness.PolicyEvent(ApprovalPolicy.Ask), Harness.Summarize(resumed.SnapshotEvents().Last()));
    }

    [Fact]
    public async Task T3293FailsToReadAStoredDefaultOutsideTheConfiguredPresetTableUntilItIsRepaired()
    {
        var fixture = await Harness.MountedStoreAsync();
        var handle = fixture.Service.RegisterAuto(static () => { });
        fixture.UpdateDefaultPreset("auto");

        var error = Assert.Throws<InvalidOperationException>(() => { _ = fixture.Service.DefaultPreset; });
        Assert.Contains("unknown default preset", error.Message);

        fixture.UpdateDefaultPreset("workspace-write");
        Assert.Equal("workspace-write", fixture.Service.DefaultPreset);
        handle.Dispose();
    }

    private static UnknownSessionEvent Preset(string name) =>
        new(
            PermissionPresetPayloads.PresetEventType,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["preset"] = name });
}
