using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="SpillFailureMessages"/> 的判据（上游 <c>spawn.spec.ts</c> 的
/// <c>logSpillFailure names the removed directory only for ENOENT and appends the error for every code</c>
/// ＋ <c>spill failure reporting without an owner logger</c> 里属于文案那一半）。
/// </summary>
public sealed class SpillFailureMessagesTests
{
    /// <summary>上游判据里那整句模板的固定部分（去掉 owner／label 之后的骨架）。</summary>
    private const string Tail =
        " could not write the complete {0} stream to its spill file; " +
        "the result keeps only the in-memory tail and reports no full-output path.";

    // ── logSpillFailure ────────────────────────────────────────────────

    [Fact]
    public void TheOwnerAndStreamAreNamedInTheLogLine()
    {
        var message = SpillFailureMessages.LogMessage("test owner", "stdout", "ENOENT");

        Assert.Contains("test owner could not write the complete stdout stream", message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRemovedDirectoryHintIsAppendedOnlyForEnoent()
    {
        var enoent = SpillFailureMessages.LogMessage("owner", "stdout", "ENOENT");
        var enospc = SpillFailureMessages.LogMessage("owner", "stderr", "ENOSPC");

        Assert.Contains("temporary-file cleaner", enoent, StringComparison.Ordinal);
        Assert.DoesNotContain("temporary-file cleaner", enospc, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ENOSPC")]
    [InlineData("EACCES")]
    [InlineData("")]
    [InlineData("enoent")] // 大小写不同不算 ENOENT——Node 的 errno code 是全大写
    public void EveryOtherCodeReportsThePlainSkeleton(string? code)
    {
        var message = SpillFailureMessages.LogMessage("owner", "stderr", code);

        Assert.Equal("owner" + string.Format(Tail, "stderr"), message);
    }

    [Fact]
    public void TheEnoentMessageIsTheSkeletonPlusTheHint()
    {
        var message = SpillFailureMessages.LogMessage("owner", "stdout", "ENOENT");

        Assert.Equal(
            "owner" + string.Format(Tail, "stdout") + SpillFailureMessages.RemovedDirectoryHint,
            message);
        Assert.EndsWith(SpillFailureMessages.RemovedDirectoryHint, message, StringComparison.Ordinal);

        // ⚠️ 上面的 EndsWith 用的是符号常量，改常量会让它自洽；这里钉字面值尾部。
        Assert.EndsWith("is the usual cause.", message, StringComparison.Ordinal);
        Assert.Contains("a temporary-file cleaner removing it while empty", message, StringComparison.Ordinal);
    }

    // ── reportSpillFailureToStderr ─────────────────────────────────────

    [Fact]
    public void TheBareReporterLineCarriesTheStderrPrefixAndTheTailPhrase()
    {
        var line = SpillFailureMessages.StderrLine("stdout", "Error: ENOENT: no such file or directory");

        Assert.StartsWith("dsh-subprocess-local: ", line, StringComparison.Ordinal);
        Assert.Contains("stdout spill failed; only the in-memory tail is retained", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBareReporterLineAppendsTheErrorText()
    {
        var line = SpillFailureMessages.StderrLine("stderr", "Error: ENOSPC");

        Assert.EndsWith(": Error: ENOSPC", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBareReporterLineDoesNotCarryALineFeed()
    {
        var line = SpillFailureMessages.StderrLine("stdout", "boom");

        Assert.DoesNotContain("\n", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// 两条文案是<strong>不同的模板</strong>：不能把一条实现成另一条的变形。
    /// </summary>
    [Fact]
    public void TheTwoTemplatesAreDistinct()
    {
        var logged = SpillFailureMessages.LogMessage("owner", "stdout", "ENOENT");
        var bare = SpillFailureMessages.StderrLine("stdout", "ENOENT");

        Assert.NotEqual(logged, bare);
        Assert.DoesNotContain(SpillFailureMessages.StderrPrefix, logged, StringComparison.Ordinal);
        Assert.DoesNotContain("could not write the complete", bare, StringComparison.Ordinal);
    }
}
