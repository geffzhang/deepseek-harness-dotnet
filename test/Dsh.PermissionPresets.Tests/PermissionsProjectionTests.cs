namespace Dsh.PermissionPresets.Tests;

using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// `permissions` 投影单元与进程级目录。上游对应 <c>projection.spec.ts</c> 的
/// <c>describe('permissions projection unit')</c>（6 个 <c>it</c>；<c>describe('/permission command')</c>
/// 的五条与设置页一条不在本刀范围，见 §1207 边界）。
/// </summary>
public sealed class PermissionsProjectionTests
{
    [Fact]
    public async Task T3294ServesOnlyThePinnedNewSessionCurrentValue()
    {
        var ctx = await Harness.MountedAsync();
        var session = Harness.Store(ctx).Create(null, new SessionId("perm-projected"));

        var view = Harness.View(ctx, session);
        Assert.Equal("{\"currentValue\":\"workspace-write\"}", view.ToJsonString());
        Assert.Single(view);
        Assert.False(view.ContainsKey("options"));
    }

    [Fact]
    public async Task T3295FoldsTheKnobEventsAndNotifiesTheChangeFeedPerKnobAppend()
    {
        var ctx = await Harness.MountedAsync();
        var session = Harness.Store(ctx).Create(null, new SessionId("perm-projected"));
        var changes = new List<(string Key, string Value, long Seq)>();
        Harness.Projections(ctx).OnChanged((changedSession, key, value, seq) =>
        {
            Assert.Same(session, changedSession);
            changes.Add((key, value!.ToJsonString(), seq.Value));
        });

        Harness.Service(ctx).Set(session, "danger-full-access");

        var permissionChanges = changes.Where(change => change.Key == "permissions").ToList();
        Assert.Equal(3, permissionChanges.Count);
        var last = permissionChanges[^1];
        Assert.Equal("permissions", last.Key);
        Assert.Equal("{\"currentValue\":\"danger-full-access\"}", last.Value);

        session.Append(new TurnStartEvent(1));
        Assert.Equal(3, changes.Count);
    }

    [Fact]
    public async Task T3296ProjectsCustomAsACurrentValueWhenTheKnobsMatchNoPreset()
    {
        var ctx = await Harness.MountedAsync();
        var session = Harness.Store(ctx).Create(null, new SessionId("perm-projected"));

        session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));

        var view = Harness.View(ctx, session);
        Assert.Equal("{\"currentValue\":\"custom\"}", view.ToJsonString());
    }

    [Fact]
    public async Task T3297PublishesAutoOnlyThroughTheProcessCatalogAndNeverChangesSessionSeqOrProjection()
    {
        var ctx = await Harness.MountedAsync();
        var session = Harness.Store(ctx).Create(null, new SessionId("perm-projected"));
        var service = Harness.Service(ctx);
        var beforeSeq = session.Seq.Value;
        var beforeProjection = Harness.View(ctx, session).ToJsonString();
        var notifications = new List<int>();
        ctx.On(PermissionPresetService.CatalogChangedEvent, _ =>
        {
            notifications.Add(notifications.Count + 1);
            return null;
        });

        Assert.Equal(
            ["workspace-write", "danger-full-access"],
            service.Catalog().Options.Select(option => option.Value).ToArray());

        var handle = service.RegisterAuto(static () => { });
        Assert.Equal(
            ["workspace-write", "danger-full-access", "auto"],
            service.Catalog().Options.Select(option => option.Value).ToArray());
        Assert.Equal(beforeSeq, session.Seq.Value);
        Assert.Equal(beforeProjection, Harness.View(ctx, session).ToJsonString());

        handle.Dispose();
        Assert.Equal(
            ["workspace-write", "danger-full-access"],
            service.Catalog().Options.Select(option => option.Value).ToArray());
        Assert.Equal(beforeSeq, session.Seq.Value);
        Assert.Equal(beforeProjection, Harness.View(ctx, session).ToJsonString());

        var reinstalled = service.RegisterAuto(static () => { });
        Assert.Equal(
            ["workspace-write", "danger-full-access", "auto"],
            service.Catalog().Options.Select(option => option.Value).ToArray());
        Assert.Equal([1, 2, 3], notifications.ToArray());

        reinstalled.Dispose();
        Assert.Equal([1, 2, 3, 4], notifications.ToArray());
    }

    [Fact]
    public async Task T3298ContainsSynchronousAndAsynchronousCatalogNotificationFailures()
    {
        var ctx = await Harness.MountedAsync();
        ctx.On(PermissionPresetService.CatalogChangedEvent, _ => throw new InvalidOperationException("sync observer failed"));
        ctx.On(PermissionPresetService.CatalogChangedEvent, _ => throw new InvalidOperationException("sync non-error failed"));
        ctx.On(PermissionPresetService.CatalogChangedEvent, _ => Task.FromException(new Exception("async observer failed")));
        ctx.On(PermissionPresetService.CatalogChangedEvent, _ => Task.FromException(new Exception("async non-error failed")));

        var handle = Harness.Service(ctx).RegisterAuto(static () => { });
        var warnings = await WaitForWarningsAsync(ctx, 4);

        Assert.Equal(4, warnings.Count);
        foreach (var message in new[]
                 {
                     "sync observer failed", "sync non-error failed",
                     "async observer failed", "async non-error failed",
                 })
        {
            Assert.Contains($"permission: catalog-changed listener failed: {message}", warnings);
        }

        Assert.Contains("auto", Harness.Service(ctx).Names);
        handle.Dispose();
    }

    [Fact]
    public async Task T3299HasNoPermissionsKeyWithoutTheServiceAndDropsItOnUnload()
    {
        var ctx = await Harness.MountedAsync(new MountOptions { Permission = false });
        var session = Harness.Store(ctx).Create(null, new SessionId("perm-projected"));
        Assert.False(Harness.Projections(ctx).Snapshot(session).Values.ContainsKey("permissions"));

        var fiber = await ctx.Plugin(
            PermissionPresetService.Plugin,
            Harness.RawConfig(PermissionPresetConfig.Empty)).AwaitAsync();
        Assert.Equal("{\"currentValue\":\"workspace-write\"}", Harness.View(ctx, session).ToJsonString());

        await fiber.DisposeAsync();
        Assert.False(Harness.Projections(ctx).Snapshot(session).Values.ContainsKey("permissions"));
    }

    private static async Task<IReadOnlyList<string>> WaitForWarningsAsync(Context ctx, int count)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var warnings = ctx.Logger.Errors
                .Where(entry => entry.Level == LogLevel.Warning)
                .Select(entry => entry.Message)
                .ToList();
            if (warnings.Count >= count)
            {
                return warnings;
            }

            await Task.Delay(10);
        }

        return ctx.Logger.Errors
            .Where(entry => entry.Level == LogLevel.Warning)
            .Select(entry => entry.Message)
            .ToList();
    }
}
