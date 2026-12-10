namespace Dsh.Infra.Tests;

public class TerminalBlockRulesTests
{
    [Fact]
    public void T959PromptLabelCollapsesHomeAndKeepsOnlyTheLeadingSegmentContext()
    {
        Assert.Equal("~", TerminalBlockRules.PromptLabel("/home/geff/", "/home/geff"));
        Assert.Equal("~", TerminalBlockRules.PromptLabel("/home/geff", "/home/geff/"));
        Assert.Equal("work", TerminalBlockRules.PromptLabel("C:\\src\\work\\", "/home/geff"));
        Assert.Equal("work", TerminalBlockRules.PromptLabel("src/work", null));
        Assert.Equal("/", TerminalBlockRules.PromptLabel("/", null));
    }

    [Fact]
    public void T960StatusKindKeepsSignalPriorityAndDistinguishesMissingExitCode()
    {
        Assert.Equal(TerminalStatusKind.Signal, TerminalBlockRules.ClassifyStatus(0, "TERM"));
        Assert.Equal(TerminalStatusKind.Signal, TerminalBlockRules.ClassifyStatus(3, string.Empty));
        Assert.Equal(TerminalStatusKind.NoExitCode, TerminalBlockRules.ClassifyStatus(null, null));
        Assert.Equal(TerminalStatusKind.ExitCode, TerminalBlockRules.ClassifyStatus(3, null));
        Assert.Equal(TerminalStatusKind.None, TerminalBlockRules.ClassifyStatus(0, null));
    }

    [Fact]
    public void T961RunStatePrefersRunningThenAnyStatusPillMeansError()
    {
        Assert.Equal(TerminalRunState.Ongoing, TerminalBlockRules.ClassifyRunState(true, 3, "TERM"));
        Assert.Equal(TerminalRunState.Error, TerminalBlockRules.ClassifyRunState(false, 3, null));
        Assert.Equal(TerminalRunState.Error, TerminalBlockRules.ClassifyRunState(false, null, null));
        Assert.Equal(TerminalRunState.Done, TerminalBlockRules.ClassifyRunState(false, 0, null));
    }

    [Fact]
    public void T962BackgroundCallShowsRunStateOnlyWhileRunning()
    {
        Assert.True(TerminalBlockRules.ShowRunState(runStateDot: true, background: false, running: false));
        Assert.False(TerminalBlockRules.ShowRunState(runStateDot: true, background: true, running: false));
        Assert.True(TerminalBlockRules.ShowRunState(runStateDot: true, background: true, running: true));
        Assert.False(TerminalBlockRules.ShowRunState(runStateDot: false, background: false, running: true));
    }

    [Fact]
    public void T963CommandLinesTreatOnlyOneTrailingNewlineAsTerminator()
    {
        Assert.Equal(["echo ok"], TerminalBlockRules.CommandLines("echo ok\n"));
        Assert.Equal(["echo one", "echo two"], TerminalBlockRules.CommandLines("echo one\necho two"));
        Assert.Equal(["echo one", "echo two"], TerminalBlockRules.CommandLines("echo one\necho two\n"));
        Assert.Equal([""], TerminalBlockRules.CommandLines(string.Empty));
        Assert.Equal(["a", ""], TerminalBlockRules.CommandLines("a\n\n"));
    }

    [Fact]
    public void T964BodyWaitsForOutputWhileRunningAndIsHiddenForBackground()
    {
        Assert.False(TerminalBlockRules.ShowBody(background: false, running: true, empty: true));
        Assert.True(TerminalBlockRules.ShowBody(background: false, running: true, empty: false));
        Assert.True(TerminalBlockRules.ShowBody(background: false, running: false, empty: true));
        Assert.False(TerminalBlockRules.ShowBody(background: true, running: false, empty: false));
    }

    [Fact]
    public void T965CopyButtonNeedsOverrideOrSettledVisibleOutput()
    {
        Assert.True(TerminalBlockRules.ShowCopy(hasCopyText: true, background: true, running: true, empty: true));
        Assert.True(TerminalBlockRules.ShowCopy(hasCopyText: false, background: false, running: false, empty: false));
        Assert.False(TerminalBlockRules.ShowCopy(hasCopyText: false, background: false, running: false, empty: true));
        Assert.False(TerminalBlockRules.ShowCopy(hasCopyText: false, background: false, running: true, empty: false));
        Assert.False(TerminalBlockRules.ShowCopy(hasCopyText: false, background: true, running: false, empty: false));
    }
}
