namespace Dsh.Infra.Tests;

public sealed class ImageEncodingRulesTests
{
    private sealed record Candidate(int ByteLength, string Label) : IEncodedCandidate;

    [Fact]
    public async Task T573FirstFittingCandidateStopsTheLadder()
    {
        var executed = new List<string>();
        var result = await ImageEncodingRules.FirstWithinLimit(
        [
            () => Task.FromResult<Candidate>(Next(executed, 80, "first")),
            () => Task.FromResult<Candidate>(Next(executed, 60, "fallback")),
        ], 100);

        Assert.Equal("first", result.Candidate?.Label);
        Assert.Equal(["first"], executed);
        Assert.False(ImageEncodingRules.IsExhausted(result));

        var exact = await ImageEncodingRules.FirstWithinLimit(
            [() => Task.FromResult(new Candidate(100, "exact"))], 100);
        Assert.Equal("exact", exact.Candidate?.Label);
    }

    [Fact]
    public async Task T574LaterCandidatesRunOnlyAfterEarlierOnesExceed()
    {
        var executed = new List<string>();
        var result = await ImageEncodingRules.FirstWithinLimit(
        [
            () => Task.FromResult<Candidate>(Next(executed, 120, "q85")),
            () => Task.FromResult<Candidate>(Next(executed, 90, "q75")),
            () => Task.FromResult<Candidate>(Next(executed, 60, "q60")),
        ], 85);

        Assert.Equal("q60", result.Candidate?.Label);
        Assert.Equal(["q85", "q75", "q60"], executed);
    }

    [Fact]
    public async Task T575EmptyLadderThrowsAndExhaustionReportsSmallest()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ImageEncodingRules.FirstWithinLimit<Candidate>([], 100));

        var result = await ImageEncodingRules.FirstWithinLimit(
        [
            () => Task.FromResult(new Candidate(120, "q85")),
            () => Task.FromResult(new Candidate(90, "q75")),
            () => Task.FromResult(new Candidate(100, "q60")),
        ], 80);

        Assert.True(ImageEncodingRules.IsExhausted(result));
        Assert.Equal("q75", result.Smallest?.Label);
    }

    [Fact]
    public void T576QualityLadderAndWebpEffortAreFixed()
    {
        Assert.Equal([85, 75, 60], ImageEncodingRules.Qualities);
        Assert.Equal(0, ImageEncodingRules.WebpEffort);
    }

    private static Candidate Next(List<string> executed, int bytes, string label)
    {
        executed.Add(label);
        return new Candidate(bytes, label);
    }
}
