namespace Dsh.Tools.Tests;

/// <summary>
/// 终端配置解析判据（上游 <c>controller.spec.ts</c> 的 <c>shell resolution</c> 段第 1 条 it）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 三个时长字段的「允许 0」不一致是本组的核心。</b>
/// <c>unattendedTimeoutMs</c> 允许 0（禁用回收），另外两个必须 ≥ 1（0 间隔等于忙等）。
/// 判据把这一档单独钉住，避免以后"统一成同一个下限"。
/// </para>
/// <para>
/// <b>⚠️ 上界是 <c>MAX_SAFE_INTEGER</c>。</b> 上游用 <c>Number.MAX_SAFE_INTEGER</c>，
/// 判据用 <c>MAX_SAFE_INTEGER + 1</c> 打红——比它大的整数在 JS 里已不能精确表示。
/// </para>
/// </remarks>
public sealed class TerminalConfigSchemaTests
{
    [Fact]
    public void AcceptsAnOmittedShellProfileAndDefaultsConfiguredArgumentsToAnEmptyList()
    {
        var config = TerminalConfigSchema.Parse(new Dictionary<string, object?>());

        Assert.Null(config.Shell);
        // 时长缺省值照抄上游。
        Assert.Equal(7_200_000, config.UnattendedTimeoutMs);
        Assert.Equal(30_000, config.ActivityPollIntervalMs);
        Assert.Equal(60_000, config.CleanupRetryMs);

        var withShell = TerminalConfigSchema.Parse(new Dictionary<string, object?>
        {
            ["shell"] = new Dictionary<string, object?>
            {
                ["path"] = "custom",
                ["name"] = "Project shell",
            },
        });

        Assert.NotNull(withShell.Shell);
        Assert.Equal("custom", withShell.Shell!.Path);
        Assert.Equal("Project shell", withShell.Shell.Name);
        // 缺席的 `args` 落成空列表（上游 `.default([])`）。
        Assert.Empty(withShell.Shell.Args);
    }

    [Fact]
    public void AllowsZeroUnattendedTimeoutToDisableReclamation()
    {
        var config = TerminalConfigSchema.Parse(new Dictionary<string, object?>
        {
            ["unattendedTimeoutMs"] = 0,
        });

        // 0 是合法值：它表示"禁用自动回收"，不是"配置错误"。
        Assert.Equal(0, config.UnattendedTimeoutMs);
    }

    [Theory]
    [InlineData("unattendedTimeoutMs")]
    [InlineData("activityPollIntervalMs")]
    [InlineData("cleanupRetryMs")]
    public void RejectsNonPositiveAndUnsafeDurations(string key)
    {
        foreach (var value in new object[] { -1, 0.5, double.PositiveInfinity, TerminalConfig.MaxSafeInteger + 1 })
        {
            var input = new Dictionary<string, object?> { [key] = value };
            var error = Assert.ThrowsAny<Exception>(() => TerminalConfigSchema.Parse(input));
            Assert.Contains("invalid config", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("activityPollIntervalMs")]
    [InlineData("cleanupRetryMs")]
    public void RejectsZeroForPollAndRetryIntervals(string key)
    {
        // 这两个字段的 `min` 是 1：0 间隔会让观察／重试变成忙等。
        var input = new Dictionary<string, object?> { [key] = 0 };
        var error = Assert.ThrowsAny<Exception>(() => TerminalConfigSchema.Parse(input));
        Assert.Contains("invalid config", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAShellProfileWithoutAPath()
    {
        var input = new Dictionary<string, object?>
        {
            ["shell"] = new Dictionary<string, object?>
            {
                ["name"] = "Project shell",
            },
        };

        var error = Assert.ThrowsAny<Exception>(() => TerminalConfigSchema.Parse(input));
        Assert.Contains("invalid config", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultsTheRemainingLimitsToTheUpstreamValues()
    {
        var config = TerminalConfigSchema.Parse(new Dictionary<string, object?>());

        Assert.Equal(["zsh", "bash", "fish", "pwsh", "powershell", "cmd"], config.ShellCandidates);
        Assert.Equal(8, config.MaxTerminals);
        Assert.Equal(500, config.MaxCols);
        Assert.Equal(200, config.MaxRows);
        Assert.Equal(1000, config.Scrollback);
        Assert.Equal(2 * 1024 * 1024, config.MaxBufferedBytes);
        Assert.Equal(64 * 1024, config.MaxInputBytes);
        Assert.Equal(1000, config.DisposeGraceMs);
    }
}
