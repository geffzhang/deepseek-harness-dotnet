namespace Dsh.Infra.Tests;

public sealed class OfficeToPdfConfigRulesTests
{
    [Fact]
    public void T617ResolvesDeploymentDefaults()
    {
        var config = OfficeToPdfConfigRules.Resolve(null);
        Assert.Equal(2, config.MaxConcurrentConversions);
        Assert.Equal(8, config.MaxQueuedJobs);
        Assert.Equal(32, config.MaxReaders);
        Assert.Equal(60_000, config.TimeoutMs);
        Assert.Equal(50 * 1024 * 1024, config.MaxInputBytes);
        Assert.Equal(192, config.MaxImageResolution);
        Assert.Equal(20_000, config.MaxFontFiles);
    }

    [Fact]
    public void T618RejectsRelativeFontDirectories()
    {
        Assert.Throws<ArgumentException>(() => OfficeToPdfConfigRules.Resolve(
            new OfficeToPdfConfigInput { FontDirectories = ["relative/fonts"] }));
    }

    [Fact]
    public void T619RequiresSourceCapacityAtLeastOneInput()
    {
        Assert.Throws<ArgumentException>(() => OfficeToPdfConfigRules.Resolve(
            new OfficeToPdfConfigInput { MaxInputBytes = 4, MaxSourceBytes = 3 }));
    }

    [Fact]
    public void T620FallbackGroupsNeedTwoNonBlankFamilies()
    {
        Assert.Throws<ArgumentException>(() => OfficeToPdfConfigRules.Resolve(
            new OfficeToPdfConfigInput { FontFallbacks = [["Only"]] }));
        Assert.Throws<ArgumentException>(() => OfficeToPdfConfigRules.Resolve(
            new OfficeToPdfConfigInput { FontFallbacks = [["A", "  "]] }));

        var valid = OfficeToPdfConfigRules.Resolve(
            new OfficeToPdfConfigInput { FontFallbacks = [["A", "B"]] });
        Assert.Equal(["A", "B"], Assert.Single(valid.FontFallbacks!));
    }
}
