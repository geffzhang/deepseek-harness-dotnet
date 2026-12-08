namespace Dsh.Infra.Tests;

public sealed class PersistentBashTextRulesTests
{
    private static readonly CommandMarkers Markers = new("__DSH_START__", "__DSH_END__:");

    [Fact]
    public void T697QuotesAndWrapsCommandOnOnePhysicalLine()
    {
        Assert.Equal("$'a\\\\b\\'c\\r\\nd'", PersistentBashTextRules.QuoteForBash("a\\b'c\r\nd"));

        var wrapped = PersistentBashTextRules.WrapCommand("echo hi", Markers);
        Assert.StartsWith("printf '%s\\n' $'__DSH_START__'; eval -- $'echo hi';", wrapped, StringComparison.Ordinal);
        Assert.EndsWith("printf '%s%s\\n' $'__DSH_END__:' \"$__dsh_persistent_bash_status\"", wrapped, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', wrapped);

        var nested = PersistentBashTextRules.WrapCommand("printf 'a\nb'", Markers);
        Assert.DoesNotContain('\n', nested);
        Assert.Contains("$'printf \\'a\\nb\\''", nested, StringComparison.Ordinal);
    }

    [Fact]
    public void T698ExtractsLatestCommandBodyAndExitStatus()
    {
        var captured = PersistentBashTextRules.CommandOutput(
            new RetainedBashOutput("noise\n__DSH_START__\nhello\n__DSH_END__:7\nmotd\n", false),
            Markers);
        Assert.NotNull(captured);
        Assert.Equal("hello", captured.Text);
        Assert.False(captured.Incomplete);
        Assert.Equal(7, captured.ExitCode);

        var withoutStart = PersistentBashTextRules.CommandOutput(
            new RetainedBashOutput("\nhello\n__DSH_END__:3\n", false), Markers);
        Assert.NotNull(withoutStart);
        Assert.Equal("hello", withoutStart.Text);
        Assert.True(withoutStart.Incomplete);
        Assert.Equal(3, withoutStart.ExitCode);

        var nested = PersistentBashTextRules.CommandOutput(
            new RetainedBashOutput("__DSH_START__\nold\n__DSH_START__\nnew\n__DSH_END__:9\n", false), Markers);
        Assert.NotNull(nested);
        Assert.Equal("new", nested.Text);
        Assert.Equal(9, nested.ExitCode);

        Assert.Null(PersistentBashTextRules.CommandOutput(
            new RetainedBashOutput("__DSH_START__\nhello\n__DSH_END__:\n", false), Markers));
    }

    [Fact]
    public void T699PartialOutputUsesSnapshotThenFallback()
    {
        var fromSnapshot = PersistentBashTextRules.PartialOutput(
            new RetainedBashOutput("__DSH_START__\nlive body\n", false), Markers, "fallback");
        Assert.Equal("live body", fromSnapshot.Text);
        Assert.False(fromSnapshot.Incomplete);

        var fromFallback = PersistentBashTextRules.PartialOutput(
            new RetainedBashOutput("prompt noise", false),
            Markers,
            "old\n__DSH_START__\nold body\n__DSH_END__:1\nmotd");
        Assert.Equal("old body", fromFallback.Text);
        Assert.False(fromFallback.Incomplete);

        var lost = PersistentBashTextRules.PartialOutput(
            new RetainedBashOutput("prompt noise", false), Markers, "tail", fallbackTruncated: true);
        Assert.Equal("tail", lost.Text);
        Assert.True(lost.Incomplete);
    }

    [Fact]
    public void T700RendersTruncationLostPrefixAndExitStatus()
    {
        var complete = PersistentBashTextRules.RenderCaptured(
            new CapturedBashOutput("done", false, 7), 16000);
        Assert.Equal("done\n[Command finished with exit code 7]", complete);
        Assert.Equal("[Command finished with exit code 0]",
            PersistentBashTextRules.RenderCaptured(new CapturedBashOutput("", false, 0), 16000));

        var lost = PersistentBashTextRules.RenderCaptured(
            new CapturedBashOutput("partial", true, null), 16000);
        Assert.StartsWith("<response clipped><NOTE>The beginning", lost, StringComparison.Ordinal);
        Assert.DoesNotContain("[Command finished", lost, StringComparison.Ordinal);

        var truncated = PersistentBashTextRules.RenderCaptured(
            new CapturedBashOutput(new string('x', 100), false, 2), 20);
        Assert.Contains("<response clipped>", truncated, StringComparison.Ordinal);
        Assert.EndsWith("\n[Command finished with exit code 2]", truncated, StringComparison.Ordinal);

        Assert.Equal("out\n[shell killed by signal: SIGTERM]",
            PersistentBashTextRules.RenderShellExitStatus("out", 3, "SIGTERM"));
        Assert.Equal("out\n[shell exited: code 3]",
            PersistentBashTextRules.RenderShellExitStatus("out", 3, null));
        Assert.Equal("out\n[shell exited]",
            PersistentBashTextRules.RenderShellExitStatus("out", null, null));
    }
}
