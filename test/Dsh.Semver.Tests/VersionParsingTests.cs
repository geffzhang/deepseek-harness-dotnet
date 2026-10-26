namespace Dsh.Semver.Tests;

/// <summary>
/// 版本解析的对照表：每一条都拿上游 `semver@7.8.5` 的结论当期望值（见 <see cref="Golden"/>）。
/// </summary>
public sealed class VersionParsingTests
{
    public static TheoryData<string> VersionInputs
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var row in Golden.Versions)
            {
                data.Add(row.Input);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(VersionInputs))]
    public void ParsesExactlyLikeUpstream(string input)
    {
        var row = Golden.Versions.Single(candidate => candidate.Input == input);
        var parsed = SemVer.TryParse(input);

        Assert.True(
            row.Valid == (parsed is not null),
            $"{Describe(input)}: upstream valid={row.Valid} / port valid={parsed is not null}");
        Assert.Equal(row.Valid, SemVer.Valid(input));
        Assert.Equal(row.Version, parsed?.Version);
        List<string> build = parsed is null ? [] : [.. parsed.Build];
        Assert.Equal(row.Build, build);
    }

    /// <summary>
    /// `isExactPluginVersion` 的判据（`profile-compatibility.ts`）：**解析成功并不够**，
    /// 原串还必须逐字等于「规范写法（含构建元数据）」。`v1.2.3` 与 `" 1.2.3 "` 都能解析，
    /// 但都不精确——上游用例把这两条列在「rejects noncanonical identity」里。
    /// </summary>
    [Theory]
    [MemberData(nameof(VersionInputs))]
    public void JudgesExactnessLikeUpstream(string input)
    {
        var row = Golden.Versions.Single(candidate => candidate.Input == input);
        var parsed = SemVer.TryParse(input);
        var exact = parsed is not null
            && input == parsed.Version + (parsed.Build.Count == 0 ? string.Empty : $"+{string.Join('.', parsed.Build)}");

        Assert.True(row.Exact == exact, $"{Describe(input)}: upstream exact={row.Exact} / port exact={exact}");
    }

    private static string Describe(string input) => input.Length == 0 ? "<empty>" : $"'{input}'";
}
