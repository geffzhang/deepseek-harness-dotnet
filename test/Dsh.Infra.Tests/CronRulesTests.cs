namespace Dsh.Infra.Tests;

public sealed class CronRulesTests
{
    [Fact]
    public void T557StarAndExplicitFullRangeStayDistinct()
    {
        var star = CronRules.Parse("* * * * *");
        var fullRange = CronRules.Parse("0-59 0-23 1-31 1-12 0-6");

        Assert.Equal("* * * * *", star.Expression);
        Assert.Equal("0-59 0-23 1-31 1-12 0-6", fullRange.Expression);
        Assert.True(star.DayOfMonthStar);
        Assert.True(star.DayOfWeekStar);
        Assert.False(fullRange.DayOfMonthStar);
        Assert.False(fullRange.DayOfWeekStar);
        Assert.Equal(60, star.Minutes.Length);
        Assert.Equal(60, fullRange.Minutes.Length);
    }

    [Fact]
    public void T558CanonicalFormsAreIdempotent()
    {
        foreach (var expression in new[]
        {
            "*/15 0-23/6 1-31/5 */3 0-6/2",
            "5,10,15-20,25 2 1 1 0",
            "0-45/15 0 * * *",
        })
        {
            var parsed = CronRules.Parse(expression);
            Assert.Equal(parsed.Expression, CronRules.Parse(parsed.Expression).Expression);
        }

        Assert.Equal("*/15 * * * *", CronRules.Parse("*/15 * * * *").Expression);
        Assert.Equal("0-45/15 * * * *", CronRules.Parse("0-59/15 * * * *").Expression);
    }

    [Fact]
    public void T559SundaySevenFoldsAndStarPrefixIsPreserved()
    {
        var sunday = CronRules.Parse("0 0 * * 7");
        Assert.Equal("0 0 * * 0", sunday.Expression);
        Assert.Equal([0], sunday.DaysOfWeek);

        var both = CronRules.Parse("0 0 * * 0,7");
        Assert.Equal("0 0 * * 0", both.Expression);

        var steppedStar = CronRules.Parse("0 0 */2 * *");
        Assert.Equal("0 0 */2 * *", steppedStar.Expression);
        Assert.True(steppedStar.DayOfMonthStar);
        Assert.Equal(16, steppedStar.DaysOfMonth.Length);
    }

    [Fact]
    public void T560MalformedFieldsFailLoud()
    {
        Assert.Throws<ArgumentException>(() => CronRules.Parse("61 * * * *"));
        Assert.Throws<ArgumentException>(() => CronRules.Parse("0 5-4 * * *"));
        Assert.Throws<ArgumentException>(() => CronRules.Parse("*/0 * * * *"));
        Assert.Throws<ArgumentException>(() => CronRules.Parse("1,,2 * * * *"));
        Assert.Throws<ArgumentException>(() => CronRules.Parse("0 0 * *"));
        Assert.Throws<ArgumentException>(() => CronRules.Parse(" 0 0 * * *"));
    }
}
