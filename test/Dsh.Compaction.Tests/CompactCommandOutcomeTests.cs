namespace Dsh.Compaction.Tests;

/// <summary>
/// <c>/compact</c> 命令的判定与措辞判据（上游 <c>command-compact</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据的重点不是"分支有没有走到"，而是"六条措辞各自能不能指导用户"。</b>
/// 把 <c>commit</c> 失败说成"重试即可"，会让用户在一段**已经部分改写过**的历史上重试。
/// </para>
/// </remarks>
public sealed class CompactCommandOutcomeTests
{
    private static CompactOutcome Cancelled() => new() { Cancelled = true };

    private static CompactOutcome Empty() => new() { NothingToCompact = true };

    private static CompactOutcome Succeeded(int items, long tokens) =>
        new() { Result = new CompactAttemptResult(items, tokens) };

    private static CompactOutcome Failed(CompactionFailureKind kind) =>
        new() { Failure = new CompactionFailure(kind) };

    [Fact]
    public void AcceptsAnArgumentFreeInvocation()
    {
        Assert.Null(CompactCommandOutcome.RejectArguments(null));
        Assert.Null(CompactCommandOutcome.RejectArguments(string.Empty));
        // ⚠️ 纯空格算不带参数：用户只是多按了空格，不该被报成用法错误。
        Assert.Null(CompactCommandOutcome.RejectArguments("   "));
        Assert.Null(CompactCommandOutcome.RejectArguments("\t\n"));
    }

    [Fact]
    public void RejectsAnyRealArgumentWithUsage()
    {
        Assert.Equal(CompactCommandOutcome.Usage, CompactCommandOutcome.RejectArguments("now"));
        // 有内容就是有参数——哪怕只有一个字符。
        Assert.Equal(CompactCommandOutcome.Usage, CompactCommandOutcome.RejectArguments("  x  "));
    }

    [Fact]
    public void ReportsNothingToCompactAsSuccess()
    {
        // ⚠️ "没有可压的历史"是**成功**，不是失败：命令做对了，只是没什么可做。
        var result = CompactCommandOutcome.Classify(Empty());

        Assert.True(result.IsSuccess);
        Assert.Equal(CompactCommandOutcome.NothingToCompact, result.Text);
    }

    [Fact]
    public void ReportsTheTwoCountsOnSuccess()
    {
        var result = CompactCommandOutcome.Classify(Succeeded(12, 3456));

        Assert.True(result.IsSuccess);
        Assert.Contains("12", result.Text, StringComparison.Ordinal);
        Assert.Contains("3456", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LetsCancellationWinOverEveryFailureClass()
    {
        // ⚠️ 本片最要紧的一条：取消**优先于**失败分类。
        //    取消时底层可能抛出任意被包装过的异常；若先按类型分类，
        //    一次取消会被报成"摘要不有用"或"提交没干净"——那会让用户以为出了故障。
        var outcome = new CompactOutcome
        {
            Cancelled = true,
            Failure = new CompactionFailure(CompactionFailureKind.Commit),
        };

        var result = CompactCommandOutcome.Classify(outcome);

        Assert.False(result.IsSuccess);
        Assert.Equal(CompactCommandOutcome.Explain(CompactionFailureKind.Cancelled), result.Text);
    }

    [Fact]
    public void ExplainsEveryFailureKindDistinctly()
    {
        // ⚠️ 六条措辞必须两两不同——否则用户分不出自己遇到的是哪种。
        var texts = Enum.GetValues<CompactionFailureKind>()
            .Select(CompactCommandOutcome.Explain)
            .ToArray();

        Assert.Equal(texts.Length, texts.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TellsTheUserToInspectStateAfterACommitFailure()
    {
        // ⚠️ 这一条是本组最有价值的：commit 失败意味着**历史可能已经被部分改写**。
        //    措辞必须让他"先检查"，而不是"重试即可"。
        var text = CompactCommandOutcome.Explain(CompactionFailureKind.Commit);

        Assert.Contains("may have changed", text, StringComparison.Ordinal);
        Assert.Contains("Inspect", text, StringComparison.Ordinal);
        Assert.Contains("before retrying", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SaysPersistenceFailedAfterASuccessfulCompaction()
    {
        // ⚠️ persistence 失败时**压缩本身是成功的**，只是存不下来。
        //    措辞必须让用户知道"事已经做了"，否则他会以为白做。
        var text = CompactCommandOutcome.Explain(CompactionFailureKind.Persistence);

        Assert.Contains("finished", text, StringComparison.Ordinal);
        Assert.Contains("could not be saved", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplainsBusyAsUnavailabilityNotBreakage()
    {
        // "忙"要说成不可用，而不是坏了——并说清哪两种忙。
        var text = CompactCommandOutcome.Explain(CompactionFailureKind.Busy);

        Assert.Contains("unavailable", text, StringComparison.Ordinal);
        Assert.Contains("active compaction", text, StringComparison.Ordinal);
        Assert.Contains("not idle", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MentionsTheSessionLogForRecoverableFailures()
    {
        // changed / summary 都要指出尝试已记进日志——那是用户唯一的追查入口。
        Assert.Contains(
            "recorded in the session log",
            CompactCommandOutcome.Explain(CompactionFailureKind.Changed),
            StringComparison.Ordinal);
        Assert.Contains(
            "recorded in the session log",
            CompactCommandOutcome.Explain(CompactionFailureKind.Summary),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ClassifiesEveryFailureKindAsAnError()
    {
        foreach (var kind in Enum.GetValues<CompactionFailureKind>())
        {
            var result = CompactCommandOutcome.Classify(Failed(kind));

            Assert.False(result.IsSuccess);
            Assert.Equal(CompactCommandOutcome.Explain(kind), result.Text);
        }
    }

    [Fact]
    public void ThrowsOnAnEmptyOutcomeInsteadOfInventingAnAnswer()
    {
        // ⚠️ 一个什么都不报的结局是 bug。给它编一个"压缩失败"的答复，
        //    会把真正的 bug 变成一句礼貌的提示（上游最后一句是 `throw error`）。
        Assert.Throws<InvalidOperationException>(
            () => CompactCommandOutcome.Classify(new CompactOutcome()));
    }
}
