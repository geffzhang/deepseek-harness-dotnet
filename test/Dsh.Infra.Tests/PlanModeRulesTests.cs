namespace Dsh.Infra.Tests;

public sealed class PlanModeRulesTests
{
    [Fact]
    public void T549GuidanceSectionMustBeNonEmptyAndClosed()
    {
        Assert.Equal("plan guidance", PlanModeRules.ResolveSection("plan guidance", ["section"]));
        Assert.Throws<ArgumentException>(() => PlanModeRules.ResolveSection(null));
        Assert.Throws<ArgumentException>(() => PlanModeRules.ResolveSection("   "));
        Assert.Throws<ArgumentException>(() => PlanModeRules.ResolveSection("ok", ["section", "extra"]));
    }

    [Fact]
    public void T550FirstHeadingAcceptsAnyMarkdownLevel()
    {
        Assert.Null(PlanModeRules.FirstHeading("no heading here"));
        Assert.Equal("Ship it", PlanModeRules.FirstHeading("intro\n###   Ship it   \nbody"));
        Assert.Equal("Six", PlanModeRules.FirstHeading("###### Six"));

        PlanModeRules.ValidateReviewPlan("# Plan\n\nsteps");
        Assert.Throws<ArgumentException>(() => PlanModeRules.ValidateReviewPlan("Plan without heading"));
        Assert.Throws<ArgumentException>(() => PlanModeRules.ValidateReviewPlan("   "));
    }

    [Fact]
    public void T551ProjectionFoldsCommandsModeAndHeader()
    {
        var initial = PlanModeRules.Initial;
        Assert.False(initial.Active);

        var running = PlanModeRules.CommandRun(initial, "plan", "on", "cmd-1");
        Assert.Equal(new PlanRunningCommand("cmd-1", true), running.Running);
        Assert.Same(initial, PlanModeRules.CommandRun(initial, "other", "on", "cmd-x"));
        Assert.Same(initial, PlanModeRules.CommandRun(initial, "plan", null, "cmd-x"));

        var done = PlanModeRules.CommandDone(running, "cmd-1", "success");
        Assert.Equal(true, done.Wanted);
        Assert.Null(done.Running);
        Assert.Same(done, PlanModeRules.CommandDone(done, "cmd-1", "success"));

        var header = PlanModeRules.Header(done);
        Assert.False(header.ActiveAtLastHeader);
        var committed = PlanModeRules.Mode(header, true);
        Assert.True(committed.Active);
        Assert.Null(committed.Wanted);
    }

    [Fact]
    public void T552ClientViewUsesRunningIntentAndIgnoresNoOp()
    {
        var runningOff = PlanModeRules.CommandRun(PlanModeRules.Mode(PlanModeRules.Initial, true), "plan", "off", "cmd-2");
        Assert.Equal(new PlanModeView(true, true), PlanModeRules.View(runningOff));

        var done = PlanModeRules.CommandDone(runningOff, "cmd-2", "success");
        Assert.Equal(new PlanModeView(true, true), PlanModeRules.View(done));

        var failed = PlanModeRules.CommandDone(runningOff, "cmd-2", "error");
        Assert.Equal(new PlanModeView(true, false), PlanModeRules.View(failed));

        var same = PlanModeRules.CommandRun(PlanModeRules.Initial, "plan", "off", "cmd-3");
        Assert.Equal(new PlanModeView(false, false), PlanModeRules.View(same));
    }
}
