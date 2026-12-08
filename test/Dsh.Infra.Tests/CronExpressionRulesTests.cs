namespace Dsh.Infra.Tests;

public sealed class CronExpressionRulesTests
{
    [Fact]
    public void T745FullRangeAndStarFlagAreDistinct()
    {
        Assert.Equal("* * * * *", CronExpressionRules.Canonicalize("* * * * *"));
        Assert.Equal("0-59 0-23 1-31 1-12 0-6",
            CronExpressionRules.Canonicalize("0-59 0-23 1-31 1-12 0-7"));
        Assert.Equal("* 0 * * *", CronExpressionRules.Canonicalize("*,5 0 * * *"));
        Assert.Equal("0-59 0 * * *", CronExpressionRules.Canonicalize("5,* 0 * * *"));
    }

    [Fact]
    public void T746StepsAndListsStayCanonical()
    {
        Assert.Equal("*/15 9-17 * * 1-5", CronExpressionRules.Canonicalize("*/15 9-17 * * 1-5"));
        Assert.Equal("0 9 */2,4 * *", CronExpressionRules.Canonicalize("0 9 */2,4 * *"));
        Assert.Equal("0 9 */30 * *", CronExpressionRules.Canonicalize("0 9 */30 * *"));
        Assert.Equal("0 9 1-31/2 * 1", CronExpressionRules.Canonicalize("0 9 1-31/2 * 1"));
    }

    [Fact]
    public void T747RejectsMalformedExpressionsWithStableDiagnostics()
    {
        var step = Assert.Throws<InvalidDataException>(() => CronExpressionRules.Canonicalize("*/0 * * * *"));
        Assert.Equal("cron.expression minute field step must be a positive integer.", step.Message);

        var inverted = Assert.Throws<InvalidDataException>(() => CronExpressionRules.Canonicalize("0 0 20-10 * *"));
        Assert.Equal("cron.expression day-of-month field range 20-10 is inverted.", inverted.Message);

        var empty = Assert.Throws<InvalidDataException>(() => CronExpressionRules.Canonicalize("0,,1 * * * *"));
        Assert.Equal("cron.expression minute field must not contain an empty list element.", empty.Message);

        var trimmed = Assert.Throws<InvalidDataException>(() => CronExpressionRules.Canonicalize(" 0 0 * * *"));
        Assert.Equal("cron.expression must be a non-empty trimmed string.", trimmed.Message);

        foreach (var expression in new[] { "0 0 * *", "0 0 * * * *" })
        {
            var fields = Assert.Throws<InvalidDataException>(() => CronExpressionRules.Canonicalize(expression));
            Assert.Equal(
                "cron.expression must contain exactly five whitespace-separated fields: "
                + "minute hour day-of-month month day-of-week.",
                fields.Message);
        }
    }

    [Fact]
    public void T748CanonicalFormsAreIdempotentAndKeepStarFlags()
    {
        foreach (var expression in new[]
        {
            "0 9 1-31 * */7", "0 9 */31 * 1", "0 9 */2,4 * *", "0 9 1-31/2 * 1",
            "0 9 * * */2", "*/1 * * * *",
        })
        {
            var canonical = CronExpressionRules.Canonicalize(expression);
            Assert.Equal(canonical, CronExpressionRules.Canonicalize(canonical));
            var before = expression.Split(' ');
            var after = canonical.Split(' ');
            Assert.Equal(before.Length, after.Length);
            for (var i = 0; i < before.Length; i++)
                Assert.Equal(before[i].StartsWith('*'), after[i].StartsWith('*'));
        }
    }
}
