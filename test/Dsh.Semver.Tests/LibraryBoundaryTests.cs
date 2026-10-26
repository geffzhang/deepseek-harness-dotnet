namespace Dsh.Semver.Tests;

/// <summary>
/// 对照表管不到的三类判据：上游那条「调用方闸门」的边界、数字段的 `MAX_SAFE_INTEGER` 上限、
/// 以及 `Raw` 与 `Version` 必须是两个东西。
/// </summary>
public sealed class LibraryBoundaryTests
{
    /// <summary>
    /// **空范围在 semver 里是 `*`**。上游 `plugin-compatibility.ts` 的 `satisfies()` 有一句
    /// `range.trim() !== ''`，那是**调用方**加的闸门（空串要算「不满足」）；这一层若跟着判，
    /// 就是把调用方的策略焊死在库语义里——而 `''` 在上游 `new Range('')` 是合法的 `*`。
    /// </summary>
    [Fact]
    public void TreatsAnEmptyRangeAsAnyBecauseTheCallersGuardIsNotThisLibrarysJob()
    {
        Assert.True(Golden.Observation("emptyRangeSatisfies"));
        Assert.True(SemVer.Satisfies("1.2.3", string.Empty));
        Assert.True(SemVer.Satisfies("1.2.3", " "));
        Assert.True(SemVerRange.Parse(string.Empty).Test(SemVer.TryParse("0.0.1")!));
        Assert.Equal("*", SemVerRange.Parse(" ").ToString());
    }

    /// <summary>
    /// 上游对数字段的真边界不是「Int64 溢出」，而是 `MAX_SAFE_INTEGER`（2^53-1）：
    /// `9007199254740991.0.0` 合法，`...992.0.0` 不合法（两个结论都来自 golden 里的实测）。
    /// </summary>
    [Fact]
    public void StopsAtTheUpstreamMaxSafeIntegerBoundary()
    {
        Assert.True(Golden.Observation("maxSafeIntegerAccepted"));
        Assert.False(Golden.Observation("maxSafeIntegerPlusOneAccepted"));
        Assert.True(SemVer.Valid("9007199254740991.0.0"));
        Assert.False(SemVer.Valid("9007199254740992.0.0"));
        Assert.False(SemVer.Valid("9223372036854775808.0.0"));
        Assert.Equal(SemVer.MaxSafeInteger, 9007199254740991L);
    }

    /// <summary>
    /// 长度上限判在**原始串**上、阈值 256：256 个字符能过，257 个不能（实测）。
    /// </summary>
    [Fact]
    public void RejectsAVersionLongerThanTheUpstreamLimit()
    {
        var longest = "1.2.3-" + new string('a', 250);
        Assert.Equal(256, longest.Length);
        Assert.True(SemVer.Valid(longest));
        Assert.False(SemVer.Valid(longest + "a"));
    }

    /// <summary>
    /// `v1.2.3` 能解析、`Version` 是 `1.2.3`，但 `Raw` 保留原样——`isExactPluginVersion` 靠这个差
    /// 把 `plugin@v1.2.3` 判成「不规范」。两个属性缺一个，那条判据就写不出来。
    /// </summary>
    [Fact]
    public void KeepsTheRawSpellingBesideTheNormalizedVersion()
    {
        var parsed = SemVer.TryParse("  v1.2.3+build.7 ");
        Assert.NotNull(parsed);
        Assert.Equal("  v1.2.3+build.7 ", parsed.Raw);
        Assert.Equal("1.2.3", parsed.Version);
        string[] build = [.. parsed.Build];
        Assert.Equal(["build", "7"], build);
        Assert.False(parsed.IsPrerelease);
        Assert.Equal("1.2.3", parsed.ToString());
    }

    /// <summary>非法输入一律给 `false`，不抛：上游 `satisfies` 与 `Range.test` 各自把异常吞掉。</summary>
    [Fact]
    public void ReturnsFalseInsteadOfThrowingForUnparsableInput()
    {
        Assert.False(SemVer.Valid(null));
        Assert.False(SemVer.Satisfies(null, "*"));
        Assert.False(SemVer.Satisfies("1.0.0", null));
        Assert.False(SemVer.Satisfies("not-a-version", "*"));
        Assert.False(SemVer.Satisfies("1.0.0", "workspace:>=0.2.0"));
        Assert.False(SemVer.Satisfies("1.0.0", "file:../dsh"));
        Assert.False(SemVer.Satisfies("1.0.0", "npm:dsh@*"));
        Assert.Null(SemVer.TryParse("1.2"));
        Assert.Throws<FormatException>(() => SemVerRange.Parse("broken"));
        Assert.Throws<ArgumentNullException>(() => SemVerRange.Parse(null));
    }
}
