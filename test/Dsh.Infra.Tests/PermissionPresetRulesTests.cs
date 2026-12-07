namespace Dsh.Infra.Tests;

public sealed class PermissionPresetRulesTests
{
    private static readonly Dictionary<string, PermissionPresetSpec> Presets = new()
    {
        ["write"] = new("workspace-write", "ask"),
        ["full"] = new("danger-full-access", "never"),
        ["also-write"] = new("workspace-write", "ask"),
    };

    private static string Derive(PermissionKnobState state) =>
        PermissionPresetRules.Derive(state, "workspace-write", "ask", Presets);

    [Fact]
    public void T585StillMatchingLastSelectionWinsSharedBundleTies()
    {
        Assert.Equal("also-write", Derive(new PermissionKnobState(Preset: "also-write", Sandbox: "workspace-write")));
        Assert.Equal("write", Derive(new PermissionKnobState(Sandbox: "workspace-write")));
    }

    [Fact]
    public void T586AutoMatchesNeverButStaleSelectionFallsThrough()
    {
        Assert.Equal(PermissionPresetRules.Auto,
            PermissionPresetRules.Derive(
                new PermissionKnobState(Preset: PermissionPresetRules.Auto, Sandbox: "danger-full-access", Approval: "never"),
                "workspace-write", "ask", Presets));
        Assert.Equal("write", Derive(new PermissionKnobState(Preset: "missing", Sandbox: "workspace-write")));
        Assert.Equal(PermissionPresetRules.Custom, Derive(new PermissionKnobState(Preset: "missing", Sandbox: "read-only")));
    }

    [Fact]
    public void T587DefaultsAndCustomAreDerivedNotErrors()
    {
        Assert.Equal("write", Derive(new PermissionKnobState()));
        Assert.Equal(PermissionPresetRules.Custom,
            PermissionPresetRules.Derive(new PermissionKnobState(Sandbox: "read-only"), "workspace-write", "ask", Presets));
        Assert.Equal("full", Derive(new PermissionKnobState(Approval: "never", Sandbox: "danger-full-access")));
    }

    [Fact]
    public void T588KnobFoldReturnsSameReferenceForUnrelatedEvents()
    {
        var state = new PermissionKnobState();
        Assert.Same(state, PermissionPresetRules.Apply(state, new PermissionKnobEvent("turn/start")));

        var preset = PermissionPresetRules.Apply(state, new PermissionKnobEvent("permission/preset", Preset: "write"));
        var sandbox = PermissionPresetRules.Apply(preset, new PermissionKnobEvent("sandbox/mode", Mode: "read-only"));
        var approval = PermissionPresetRules.Apply(sandbox, new PermissionKnobEvent("approval/policy", Policy: "never"));
        var seeded = PermissionPresetRules.Apply(approval, new PermissionKnobEvent("session/end-seed"));

        Assert.Equal("write", seeded.Preset);
        Assert.Equal("read-only", seeded.Sandbox);
        Assert.Equal("never", seeded.Approval);
        Assert.True(seeded.Seeded);
    }
}
