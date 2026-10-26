namespace Dsh.Semver.Tests;

/// <summary>
/// 范围的对照表：上游 `semver.satisfies(version, range, { includePrerelease })` 的结论当期望值。
/// 表里既有 dsh 用例真正用到的那些范围（`plugin-compatibility.spec.ts` 的 23 次执行），
/// 也有脱糖的边界（部分版本、`~` / `^` 的三档、连字符区间、`||`、非法串）。
/// </summary>
public sealed class RangeSatisfactionTests
{
    /// <summary>一行 = 一个 (范围, 模式)，行内把该组合下的每个版本都判一遍。</summary>
    public static TheoryData<string> RangeModes
    {
        get
        {
            var data = new TheoryData<string>();
            var keys = Golden.Ranges
                .Select(row => Key(row.Range, row.IncludePrerelease))
                .Distinct(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                data.Add(key);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(RangeModes))]
    public void SatisfiesExactlyLikeUpstream(string rangeMode)
    {
        var sample = Golden.Ranges.First(row => Key(row.Range, row.IncludePrerelease) == rangeMode);
        var rows = Golden.Ranges.Where(row => row.Range == sample.Range && row.IncludePrerelease == sample.IncludePrerelease);
        var mismatches = new List<string>();
        foreach (var row in rows)
        {
            var actual = SemVer.Satisfies(row.Version, row.Range, row.IncludePrerelease);
            if (actual != row.Satisfies)
            {
                mismatches.Add($"{row.Version} → upstream {row.Satisfies} / port {actual}");
            }
        }

        Assert.True(
            mismatches.Count == 0,
            $"range '{sample.Range}' (includePrerelease={sample.IncludePrerelease}): {string.Join("; ", mismatches)}");
    }

    private static string Key(string range, bool includePrerelease) => $"{range} @ {(includePrerelease ? "pre" : "stable")}";
}
